using System.Globalization;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static Expenses.Services.Insights.MonthlySpendingCalculator;

namespace Expenses.Services.Insights;

public class InsightsService(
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

        var rangeStart = FirstDayOf(selectedKey - (LoadedMonths - 1));
        var rangeEnd = FirstDayOf(selectedKey + 1).AddDays(-1);

        try
        {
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

            var window = new Window(
                SelectedKey: selectedKey,
                CurrentKey: currentKey,
                FirstDataKey: firstDate.HasValue ? MonthKey(firstDate.Value) : int.MaxValue,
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
