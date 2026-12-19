using System.Globalization;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Services.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static Expenses.Services.Insights.MonthlySpendingCalculator;

namespace Expenses.Services.Insights;

public partial class InsightsService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    TimeProvider timeProvider,
    ILogger<InsightsService> logger) : IInsightsService
{
    public static readonly IReadOnlyList<int> AllowedMonthCounts = [6, 12, 24];

    /// <summary>"Normal spending" is the median of this many completed months before the selected month.</summary>
    public const int BaselineMonths = 6;

    /// <summary>A baseline needs at least this many of those months with spending in the category.</summary>
    public const int MinBaselineMonthsWithData = 3;

    // The selected month and the 23 before it: covers the 24-month table, last year and "12 vs. the 12 before".
    private const int LoadedMonths = 24;

    private const string GeneralSubcategoryName = "General";
    private const string UnknownCategoryName = "Unknown category";

    private readonly record struct MonthValue(decimal Net, int EntryCount);

    private sealed record Window(int SelectedKey, int CurrentKey, int FirstDataKey, int TableStartKey);

    public async Task<Result<CategoryTrendsDto>> GetCategoryTrendsAsync(
        string userId,
        DateOnly? selectedMonth = null,
        int monthCount = 12,
        DashboardViewMode viewMode = DashboardViewMode.TransactionGroups,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryTrendsDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (!Enum.IsDefined(viewMode))
        {
            return Result<CategoryTrendsDto>.Failure("Unknown view mode.", "INVALID_VIEW_MODE");
        }

        if (!AllowedMonthCounts.Contains(monthCount))
        {
            return Result<CategoryTrendsDto>.Failure("The period must be 6, 12 or 24 months.", "INVALID_MONTH_COUNT");
        }

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var currentKey = MonthKey(today);
        // Default: the last completed month.
        var selectedKey = selectedMonth.HasValue ? MonthKey(selectedMonth.Value) : currentKey - 1;

        if (selectedKey > currentKey)
        {
            return Result<CategoryTrendsDto>.Failure("The selected month cannot be in the future.", "INVALID_MONTH");
        }

        try
        {
            var period = await LoadPeriodAsync(userId, selectedKey, viewMode, loadPayees: false, cancellationToken);

            var window = new Window(
                SelectedKey: selectedKey,
                CurrentKey: currentKey,
                FirstDataKey: period.FirstDataKey,
                TableStartKey: selectedKey - monthCount + 1);

            var trends = BuildTrends(period.Entries, window, viewMode);
            return Result<CategoryTrendsDto>.Success(trends);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while building category trends for user {UserId}", userId);
            return Result<CategoryTrendsDto>.Failure(
                "A database error occurred while loading category trends.",
                "DATABASE_ERROR");
        }
    }

    public async Task<Result<InsightSignalsDto>> GetSignalsAsync(
        string userId,
        DateOnly? month = null,
        DashboardViewMode viewMode = DashboardViewMode.TransactionGroups,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<InsightSignalsDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (!Enum.IsDefined(viewMode))
        {
            return Result<InsightSignalsDto>.Failure("Unknown view mode.", "INVALID_VIEW_MODE");
        }

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var currentKey = MonthKey(today);
        // Default: the current month, evaluated "so far".
        var selectedKey = month.HasValue ? MonthKey(month.Value) : currentKey;

        if (selectedKey > currentKey)
        {
            return Result<InsightSignalsDto>.Failure("The selected month cannot be in the future.", "INVALID_MONTH");
        }

        try
        {
            var period = await LoadPeriodAsync(userId, selectedKey, viewMode, loadPayees: true, cancellationToken);

            // Only the selected month's comparison with its baseline matters: a one-month table is enough.
            var window = new Window(selectedKey, currentKey, period.FirstDataKey, TableStartKey: selectedKey);
            var trends = BuildTrends(period.Entries, window, viewMode);
            var inProgress = selectedKey == currentKey;

            var categorySignals = FindCategorySignals(trends.Rows, allowDrops: !inProgress);
            var unusual = FindUnusualTransactions(period.Transactions, selectedKey);
            var asOf = inProgress ? today : FirstDayOf(selectedKey + 1).AddDays(-1);
            var payeeSignals = FindPayeeSignals(period, selectedKey, asOf);

            return Result<InsightSignalsDto>.Success(new InsightSignalsDto(
                Month: FirstDayOf(selectedKey),
                CurrentMonth: FirstDayOf(currentKey),
                MonthInProgress: inProgress,
                ViewMode: viewMode,
                Spikes: categorySignals.Where(s => s.Kind == InsightSignalKind.CategorySpike).OrderByDescending(s => s.Impact).ToList(),
                Drops: categorySignals.Where(s => s.Kind == InsightSignalKind.CategoryDrop).OrderByDescending(s => s.Impact).ToList(),
                UnusualTransactions: unusual,
                PriceIncreases: payeeSignals.PriceIncreases,
                NewMerchants: payeeSignals.NewMerchants));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while building insight signals for user {UserId}", userId);
            return Result<InsightSignalsDto>.Failure(
                "A database error occurred while loading the outliers.",
                "DATABASE_ERROR");
        }
    }

    /// <param name="Transactions">The real transactions of the loaded months (with their categories).</param>
    /// <param name="Entries">What spending analytics count, with the view mode applied.</param>
    /// <param name="FirstDataKey">Month key of the user's first transaction; int.MaxValue without any.</param>
    /// <param name="Rules">The user's enabled rules (the payees); empty unless payees were asked for.</param>
    /// <param name="IgnoredRuleIds">Rules whose recurring payment the user ignored; empty unless payees were asked for.</param>
    private sealed record LoadedPeriod(
        List<Transaction> Transactions,
        IReadOnlyList<Transaction> Entries,
        int FirstDataKey,
        IReadOnlyList<CategoryRuleDto> Rules,
        IReadOnlySet<Guid> IgnoredRuleIds);

    /// <summary>One load of the selected month and the 23 before it, shared by trends and signals.</summary>
    /// <param name="loadPayees">Also load the rules and recurring-payment verdicts (for the payee signals).</param>
    private async Task<LoadedPeriod> LoadPeriodAsync(
        string userId,
        int selectedKey,
        DashboardViewMode viewMode,
        bool loadPayees,
        CancellationToken cancellationToken)
    {
        var rangeStart = FirstDayOf(selectedKey - (LoadedMonths - 1));
        var rangeEnd = FirstDayOf(selectedKey + 1).AddDays(-1);

        await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        // Months before the user's first transaction have no history: they are "no data", not €0.
        var firstDate = await context.Transactions
            .AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderBy(t => t.Date)
            .Select(t => (DateOnly?)t.Date)
            .FirstOrDefaultAsync(cancellationToken);

        var inRange = await context.Transactions
            .AsNoTracking()
            .Include(t => t.Category)
            .Include(t => t.Subcategory)
            .Where(t => t.UserId == userId && t.Date >= rangeStart && t.Date <= rangeEnd)
            .ToListAsync(cancellationToken);

        var period = await SpendingEntryBuilder.BuildAsync(
            context, userId, inRange, rangeStart, rangeEnd, viewMode, loadCategories: true, cancellationToken);

        IReadOnlyList<CategoryRuleDto> rules = [];
        IReadOnlySet<Guid> ignored = new HashSet<Guid>();
        if (loadPayees)
        {
            rules = await CategoryRuleQueries.LoadEnabledAsync(context, userId, cancellationToken);
            ignored = (await context.RecurringPaymentPreferences
                    .AsNoTracking()
                    .Where(p => p.UserId == userId && p.Status == RecurringPaymentStatus.Ignored)
                    .Select(p => p.CategoryRuleId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();
        }

        return new LoadedPeriod(
            inRange,
            period.Entries,
            firstDate.HasValue ? MonthKey(firstDate.Value) : int.MaxValue,
            rules,
            ignored);
    }

    /// <summary>
    /// Spikes and drops of main categories and Uncategorized; a subcategory only when its main category has no signal
    /// itself. The "General" row (no subcategory) is never a signal of its own.
    /// </summary>
    private static List<CategorySignalDto> FindCategorySignals(IEnumerable<CategoryTrendRowDto> rows, bool allowDrops)
    {
        var signals = new List<CategorySignalDto>();
        foreach (var row in rows)
        {
            if (EvaluateCategory(row, row.Name, null, allowDrops) is { } mainSignal)
            {
                signals.Add(mainSignal);
                continue;
            }

            foreach (var sub in row.Subcategories.Where(s => s.SubcategoryId.HasValue))
            {
                if (EvaluateCategory(sub, row.Name, sub.Name, allowDrops) is { } subSignal)
                {
                    signals.Add(subSignal);
                }
            }
        }

        return signals;
    }

    private static CategorySignalDto? EvaluateCategory(
        CategoryTrendRowDto row,
        string categoryName,
        string? subcategoryName,
        bool allowDrops)
    {
        if (row.Baseline is not { } baseline)
        {
            return null;
        }

        var amount = row.SelectedAmount;
        var delta = amount - baseline;

        InsightSignalKind? kind =
            amount > baseline * InsightThresholds.SpikeRatio && delta >= InsightThresholds.MinCategoryDelta
                ? InsightSignalKind.CategorySpike
                : allowDrops && amount < baseline * InsightThresholds.DropRatio && -delta >= InsightThresholds.MinCategoryDelta
                    ? InsightSignalKind.CategoryDrop
                    : null;

        return kind is { } k
            ? new CategorySignalDto(
                k,
                row.CategoryId,
                row.SubcategoryId,
                categoryName,
                subcategoryName,
                row.ColorCode,
                amount,
                baseline,
                delta,
                row.DeltaPercent)
            : null;
    }

    /// <summary>
    /// Expenses of the selected month above 1.5 × the 90th percentile (and at least €50) of their comparison set: the
    /// expenses of the same subcategory in the 12 months before, else of the main category, else none. Uncategorized
    /// expenses are compared with the other uncategorized ones. Individual expenses in their own category, whatever
    /// the view mode.
    /// </summary>
    private static List<UnusualTransactionSignalDto> FindUnusualTransactions(IEnumerable<Transaction> transactions, int selectedKey)
    {
        var expenses = transactions.Where(t => t.Type == TransactionType.Expense).ToList();
        var historyStart = selectedKey - InsightThresholds.UnusualHistoryMonths;
        var history = expenses
            .Where(t => MonthKey(t.Date) >= historyStart && MonthKey(t.Date) < selectedKey)
            .ToList();

        var bySubcategory = history
            .Where(t => t.CategoryId.HasValue && t.SubcategoryId.HasValue)
            .GroupBy(t => t.SubcategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Amount).ToList());
        var byCategory = history
            .Where(t => t.CategoryId.HasValue)
            .GroupBy(t => t.CategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Amount).ToList());
        var uncategorized = history.Where(t => !t.CategoryId.HasValue).Select(t => t.Amount).ToList();

        static bool Enough(List<decimal>? set) => set is { Count: >= InsightThresholds.MinUnusualHistoryCount };

        var signals = new List<UnusualTransactionSignalDto>();
        foreach (var expense in expenses.Where(t => MonthKey(t.Date) == selectedKey && t.Amount >= InsightThresholds.MinUnusualAmount))
        {
            List<decimal>? set;
            var withSubcategory = false;
            if (expense.CategoryId is not { } categoryId)
            {
                set = uncategorized;
            }
            else if (expense.SubcategoryId is { } subcategoryId && Enough(bySubcategory.GetValueOrDefault(subcategoryId)))
            {
                set = bySubcategory[subcategoryId];
                withSubcategory = true;
            }
            else
            {
                set = byCategory.GetValueOrDefault(categoryId);
            }

            if (!Enough(set))
            {
                continue;
            }

            var threshold = decimal.Round(
                Percentile(set!, InsightThresholds.UnusualPercentile) * InsightThresholds.UnusualPercentileMultiplier,
                2,
                MidpointRounding.AwayFromZero);
            if (expense.Amount <= threshold)
            {
                continue;
            }

            var categoryName = expense.CategoryId.HasValue ? expense.Category?.Name ?? UnknownCategoryName : "Uncategorized";
            var color = expense.CategoryId.HasValue
                ? CategoryColorResolver.Resolve(expense.Category?.ColorCode, categoryName)
                : CategoryColorResolver.UncategorizedColor;

            signals.Add(new UnusualTransactionSignalDto(
                TransactionId: expense.Id,
                Date: expense.Date,
                Description: expense.Description,
                Amount: expense.Amount,
                CategoryId: expense.CategoryId,
                SubcategoryId: expense.CategoryId.HasValue ? expense.SubcategoryId : null,
                CategoryName: categoryName,
                SubcategoryName: expense.CategoryId.HasValue && expense.SubcategoryId.HasValue
                    ? expense.Subcategory?.Name ?? UnknownCategoryName
                    : null,
                ColorCode: color,
                UsualAmount: Median(set!),
                ThresholdAmount: threshold,
                ComparedCount: set!.Count,
                ComparedWithSubcategory: withSubcategory));
        }

        return signals.OrderByDescending(s => s.Impact).ThenByDescending(s => s.Date).ToList();
    }

    /// <summary>Nearest-rank percentile (0 &lt; <paramref name="fraction"/> ≤ 1); 0 for an empty set.</summary>
    public static decimal Percentile(IEnumerable<decimal> values, decimal fraction)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
        {
            return 0m;
        }

        var rank = (int)Math.Ceiling(fraction * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }

    private static CategoryTrendsDto BuildTrends(IReadOnlyList<Transaction> entries, Window window, DashboardViewMode viewMode)
    {
        var cells = Calculate(entries);
        var categoriesById = CollectCategories(entries);

        var rows = new List<CategoryTrendRowDto>();
        foreach (var categoryCells in cells.GroupBy(c => c.CategoryId))
        {
            if (categoryCells.Key is not { } categoryId)
            {
                rows.Add(BuildRow(
                    TrendRowKind.Uncategorized,
                    null,
                    null,
                    "Uncategorized",
                    CategoryColorResolver.UncategorizedColor,
                    ToSeries(categoryCells),
                    clamp: true,
                    window,
                    []));
                continue;
            }

            var category = categoriesById.GetValueOrDefault(categoryId);
            var name = category?.Name ?? UnknownCategoryName;
            var color = CategoryColorResolver.Resolve(category?.ColorCode, name);

            var subcategories = categoryCells
                .GroupBy(c => c.SubcategoryId)
                .Select(sub =>
                {
                    var subcategory = sub.Key is { } subId ? categoriesById.GetValueOrDefault(subId) : null;
                    return BuildRow(
                        TrendRowKind.Subcategory,
                        categoryId,
                        sub.Key,
                        sub.Key.HasValue ? subcategory?.Name ?? UnknownCategoryName : GeneralSubcategoryName,
                        string.IsNullOrWhiteSpace(subcategory?.ColorCode) ? color : subcategory.ColorCode.Trim(),
                        ToSeries(sub),
                        clamp: true,
                        window,
                        []);
                })
                .ToList();

            rows.Add(BuildRow(
                TrendRowKind.Category,
                categoryId,
                null,
                name,
                color,
                ToSeries(categoryCells),
                clamp: true,
                window,
                subcategories));
        }

        var months = Enumerable.Range(window.TableStartKey, window.SelectedKey - window.TableStartKey + 1)
            .Select(key =>
            {
                var first = FirstDayOf(key);
                return new TrendMonthDto(
                    first.Year,
                    first.Month,
                    first.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    InProgress: key == window.CurrentKey,
                    HasHistory: key >= window.FirstDataKey);
            })
            .ToList();

        // Subtotals are net (not clamped), like the dashboard's total, essential and discretionary expenses.
        var total = BuildRow(TrendRowKind.Total, null, null, "Total", "#212529", ToSeries(cells), clamp: false, window, []);
        var essential = BuildRow(
            TrendRowKind.Essential, null, null, "Essential", "#0dcaf0",
            ToSeries(cells.Where(c => c.Necessity == SpendingNecessity.Essential)), clamp: false, window, []);
        var discretionary = BuildRow(
            TrendRowKind.Discretionary, null, null, "Discretionary", "#adb5bd",
            ToSeries(cells.Where(c => c.Necessity != SpendingNecessity.Essential)), clamp: false, window, []);

        return new CategoryTrendsDto(
            SelectedMonth: FirstDayOf(window.SelectedKey),
            CurrentMonth: FirstDayOf(window.CurrentKey),
            SelectedMonthInProgress: window.SelectedKey == window.CurrentKey,
            ViewMode: viewMode,
            Months: months,
            Rows: CategoryTrendSorter.Sort(rows, CategoryTrendSort.IncreaseVsBaseline),
            Total: total,
            Essential: essential,
            Discretionary: discretionary);
    }

    /// <summary>The categories and subcategories the entries refer to, by id.</summary>
    private static Dictionary<Guid, Category> CollectCategories(IEnumerable<Transaction> entries)
    {
        var categories = new Dictionary<Guid, Category>();
        foreach (var entry in entries)
        {
            if (entry.Category is { } category)
            {
                categories.TryAdd(category.Id, category);
            }

            if (entry.Subcategory is { } subcategory)
            {
                categories.TryAdd(subcategory.Id, subcategory);
            }
        }

        return categories;
    }

    private static Dictionary<int, MonthValue> ToSeries(IEnumerable<Cell> cells) =>
        cells
            .GroupBy(c => MonthKey(c.Year, c.Month))
            .ToDictionary(g => g.Key, g => new MonthValue(g.Sum(c => c.Net), g.Sum(c => c.EntryCount)));

    /// <param name="clamp">Category rows show amounts clamped at €0 per month and per period; subtotal rows show net amounts.</param>
    private static CategoryTrendRowDto BuildRow(
        TrendRowKind kind,
        Guid? categoryId,
        Guid? subcategoryId,
        string name,
        string colorCode,
        IReadOnlyDictionary<int, MonthValue> series,
        bool clamp,
        Window window,
        IReadOnlyList<CategoryTrendRowDto> subcategories)
    {
        decimal Net(int key) => series.GetValueOrDefault(key).Net;
        decimal Shown(int key) => clamp ? Math.Max(0m, Net(key)) : Net(key);
        decimal Surplus(int key) => clamp ? Math.Max(0m, -Net(key)) : 0m;
        bool HasData(int key) => series.GetValueOrDefault(key).EntryCount > 0;
        bool Covered(int key) => key >= window.FirstDataKey;

        decimal PeriodAmount(int fromKey, int toKey)
        {
            var net = 0m;
            for (var key = fromKey; key <= toKey; key++)
            {
                net += Net(key);
            }

            return clamp ? Math.Max(0m, net) : net;
        }

        var selected = window.SelectedKey;

        // Completed months before the selected one, from the user's first month with data on; months without
        // spending in this category count as €0, but the category needs spending in enough of them.
        var baselineMonths = Enumerable.Range(selected - BaselineMonths, BaselineMonths).Where(Covered).ToList();
        decimal? baseline = baselineMonths.Count(HasData) >= MinBaselineMonthsWithData
            ? Median(baselineMonths.Select(Shown))
            : null;

        var selectedAmount = Shown(selected);
        var yearStart = MonthKey(FirstDayOf(selected).Year, 1);
        var yearToDate = PeriodAmount(yearStart, selected);
        decimal? previousYearToDate = Covered(yearStart - 12) ? PeriodAmount(yearStart - 12, selected - 12) : null;
        var last12 = PeriodAmount(selected - 11, selected);
        decimal? previous12 = Covered(selected - 23) ? PeriodAmount(selected - 23, selected - 12) : null;

        var cells = Enumerable.Range(window.TableStartKey, selected - window.TableStartKey + 1)
            .Select(key =>
            {
                var first = FirstDayOf(key);
                var amount = Shown(key);
                // An unfinished month would look low against a full month's baseline: no shading.
                var shade = Covered(key) && key != window.CurrentKey ? ShadeLevel(amount, baseline) : null;
                return new TrendCellDto(first.Year, first.Month, amount, Surplus(key), shade);
            })
            .ToList();

        return new CategoryTrendRowDto(
            Kind: kind,
            CategoryId: categoryId,
            SubcategoryId: subcategoryId,
            Name: name,
            ColorCode: colorCode,
            Cells: cells,
            SelectedAmount: selectedAmount,
            Baseline: baseline,
            DeltaAmount: selectedAmount - baseline,
            DeltaPercent: DeltaPercent(selectedAmount, baseline),
            SameMonthLastYear: Covered(selected - 12) ? Shown(selected - 12) : null,
            YearToDate: yearToDate,
            PreviousYearToDate: previousYearToDate,
            YearToDateDeltaPercent: DeltaPercent(yearToDate, previousYearToDate),
            Last12Months: last12,
            Previous12Months: previous12,
            Last12MonthsDeltaPercent: DeltaPercent(last12, previous12),
            Subcategories: subcategories);
    }

    /// <summary>The median; the mean of the two middle values (rounded to cents) for an even count.</summary>
    public static decimal Median(IEnumerable<decimal> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
        {
            return 0m;
        }

        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1
            ? sorted[middle]
            : decimal.Round((sorted[middle - 1] + sorted[middle]) / 2m, 2, MidpointRounding.AwayFromZero);
    }

    private static decimal? DeltaPercent(decimal current, decimal? previous) =>
        previous is { } p && p != 0m
            ? decimal.Round(((current - p) / Math.Abs(p)) * 100m, 1, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>
    /// 0 within ±15% of the baseline; 1 up to +35%, 2 up to +75%, 3 beyond (negative for below the baseline).
    /// Null without a baseline.
    /// </summary>
    public static int? ShadeLevel(decimal amount, decimal? baseline)
    {
        if (baseline is not { } b)
        {
            return null;
        }

        if (b == 0m)
        {
            return Math.Sign(amount) * 3;
        }

        var ratio = (amount - b) / Math.Abs(b);
        var level = Math.Abs(ratio) switch
        {
            <= 0.15m => 0,
            <= 0.35m => 1,
            <= 0.75m => 2,
            _ => 3
        };

        return ratio < 0m ? -level : level;
    }
}
