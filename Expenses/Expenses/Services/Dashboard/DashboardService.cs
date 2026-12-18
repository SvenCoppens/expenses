using System.Globalization;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Services.TransactionGroups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Dashboard;

public class DashboardService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<DashboardService> logger) : IDashboardService
{
    private static readonly string[] FallbackPalette =
    [
        "#0d6efd",
        "#198754",
        "#fd7e14",
        "#6f42c1",
        "#20c997",
        "#0dcaf0",
        "#d63384",
        "#dc3545",
        "#ffc107",
        "#6610f2"
    ];

    private const string UncategorizedColor = "#6c757d";

    public async Task<Result<DashboardSummaryDto>> GetDashboardSummaryAsync(
        string userId,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        DashboardViewMode viewMode = DashboardViewMode.TransactionGroups,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<DashboardSummaryDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (!Enum.IsDefined(viewMode))
        {
            return Result<DashboardSummaryDto>.Failure("Unknown view mode.", "INVALID_VIEW_MODE");
        }

        if (startDate.HasValue && endDate.HasValue && startDate.Value > endDate.Value)
        {
            return Result<DashboardSummaryDto>.Failure("Start date must be on or before end date.", "INVALID_DATE_RANGE");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var query = context.Transactions
                .AsNoTracking()
                .Include(t => t.Category)
                .Include(t => t.Subcategory)
                .Include(t => t.TransactionGroup)
                .Where(t => t.UserId == userId);

            if (startDate.HasValue)
            {
                query = query.Where(t => t.Date >= startDate.Value);
            }

            if (endDate.HasValue)
            {
                query = query.Where(t => t.Date <= endDate.Value);
            }

            var inPeriod = await query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            // "entries" are what the dashboard counts: transactions, or in the Transaction groups view one
            // synthesized row per group. "counted" are the real transactions behind those entries.
            var period = await ApplyTransactionGroupsAsync(
                context, userId, inPeriod, startDate, endDate, viewMode, loadCategories: true, cancellationToken);
            var transactions = period.Entries;
            var counted = period.Counted;

            var totalIncome = transactions
                .Where(t => t.Type == TransactionType.Income)
                .Sum(t => t.Amount);

            var expenses = transactions
                .Where(t => t.Type == TransactionType.Expense && t.Amount > 0m)
                .ToList();

            // Expenses and refunds together: refunds reduce the spending of their category.
            var spending = transactions
                .Where(t => t.Type.AffectsSpending())
                .ToList();

            var grossExpenses = expenses.Sum(t => t.Amount);
            var refundTransactions = counted.Where(t => t.Type == TransactionType.Refund).ToList();
            var totalRefunds = refundTransactions.Sum(t => t.Amount);

            // Not clamped: a period with more refunds than expenses has negative net spending.
            var totalExpenses = spending.Sum(t => t.Type.SpendAmount(t.Amount));
            var essentialExpenses = EssentialSpend(spending);
            var discretionaryExpenses = totalExpenses - essentialExpenses;

            var totalTransfers = transactions
                .Where(t => t.Type == TransactionType.Transfer)
                .Sum(t => t.Amount);

            var netSaved = totalIncome - totalExpenses;
            var incomeCount = counted.Count(t => t.Type == TransactionType.Income);
            var expenseCount = counted.Count(t => t.Type == TransactionType.Expense);

            var savingsRatePercent = totalIncome > 0m
                ? decimal.Round((netSaved / totalIncome) * 100m, 1, MidpointRounding.AwayFromZero)
                : 0m;

            var monthCount = CalculateMonthCount(startDate, endDate, transactions);

            var avgIncome = monthCount > 0
                ? decimal.Round(totalIncome / monthCount, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var avgExpenses = monthCount > 0
                ? decimal.Round(totalExpenses / monthCount, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var avgSaved = monthCount > 0
                ? decimal.Round(netSaved / monthCount, 2, MidpointRounding.AwayFromZero)
                : 0m;

            var (dailyAvgExpenses, projectedMonthlyExpenses) = CalculateBurnRate(
                startDate,
                endDate,
                totalExpenses,
                transactions);

            // Uncategorized refunds are rows to review too, and reduce the uncategorized amount.
            var uncategorized = spending.Where(t => !t.CategoryId.HasValue).ToList();
            var uncategorizedCount = uncategorized.Count;
            var uncategorizedAmount = Math.Max(0m, uncategorized.Sum(t => t.Type.SpendAmount(t.Amount)));

            var comparison = await BuildPeriodComparisonAsync(
                context,
                userId,
                startDate,
                endDate,
                viewMode,
                totalIncome,
                totalExpenses,
                netSaved,
                cancellationToken);

            var categoryBreakdown = BuildCategoryBreakdown(spending, monthCount);
            var monthlyTrends = BuildMonthlyTrends(transactions);
            // Merchants stay Expense-only, so their share is taken of gross expenses.
            var topMerchants = BuildTopMerchants(expenses, grossExpenses);
            var largestExpenses = expenses
                .OrderByDescending(t => t.Amount)
                .ThenByDescending(t => t.Date)
                .Take(5)
                .Select(t => MapToDto(t, period.GroupItemCounts))
                .ToList();
            var recentTransactions = transactions
                .Take(5)
                .Select(t => MapToDto(t, period.GroupItemCounts))
                .ToList();

            var summary = new DashboardSummaryDto(
                StartDate: startDate,
                EndDate: endDate,
                MonthCount: monthCount,
                TotalIncome: totalIncome,
                TotalExpenses: totalExpenses,
                NetSaved: netSaved,
                TotalTransfers: totalTransfers,
                SavingsRatePercent: savingsRatePercent,
                DailyAverageExpenses: dailyAvgExpenses,
                ProjectedMonthlyExpenses: projectedMonthlyExpenses,
                UncategorizedCount: uncategorizedCount,
                UncategorizedAmount: uncategorizedAmount,
                TransactionCount: counted.Count,
                IncomeCount: incomeCount,
                ExpenseCount: expenseCount,
                AverageMonthlyIncome: avgIncome,
                AverageMonthlyExpenses: avgExpenses,
                AverageMonthlySaved: avgSaved,
                Comparison: comparison,
                CategoryBreakdown: categoryBreakdown,
                MonthlyTrends: monthlyTrends,
                TopMerchants: topMerchants,
                LargestExpenses: largestExpenses,
                RecentTransactions: recentTransactions,
                TotalRefunds: totalRefunds,
                RefundCount: refundTransactions.Count,
                ViewMode: viewMode,
                TransactionGroupsBeyondPeriodCount: period.GroupsBeyondPeriodCount,
                EssentialExpenses: essentialExpenses,
                DiscretionaryExpenses: discretionaryExpenses
            );

            return Result<DashboardSummaryDto>.Success(summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while building dashboard summary for user {UserId}", userId);
            return Result<DashboardSummaryDto>.Failure(
                "A database error occurred while loading dashboard analytics.",
                "DATABASE_ERROR");
        }
    }

    private static (decimal DailyAverage, decimal? ProjectedMonthly) CalculateBurnRate(
        DateOnly? startDate,
        DateOnly? endDate,
        decimal totalExpenses,
        IReadOnlyList<Transaction> transactions)
    {
        if (totalExpenses <= 0m)
        {
            return (0m, null);
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        if (startDate.HasValue && endDate.HasValue)
        {
            var isCurrentFullMonth =
                startDate.Value.Day == 1 &&
                endDate.Value == startDate.Value.AddMonths(1).AddDays(-1) &&
                today.Year == startDate.Value.Year &&
                today.Month == startDate.Value.Month;

            if (isCurrentFullMonth)
            {
                var elapsedDays = Math.Max(1, today.Day);
                var daysInMonth = DateTime.DaysInMonth(startDate.Value.Year, startDate.Value.Month);
                var daily = decimal.Round(totalExpenses / elapsedDays, 2, MidpointRounding.AwayFromZero);
                var projected = decimal.Round(daily * daysInMonth, 2, MidpointRounding.AwayFromZero);
                return (daily, projected);
            }

            var totalDays = Math.Max(1, endDate.Value.DayNumber - startDate.Value.DayNumber + 1);
            return (decimal.Round(totalExpenses / totalDays, 2, MidpointRounding.AwayFromZero), null);
        }

        if (transactions.Count == 0)
        {
            return (0m, null);
        }

        var minDate = startDate ?? transactions.Min(t => t.Date);
        var maxDate = endDate ?? transactions.Max(t => t.Date);
        var spanDays = Math.Max(1, maxDate.DayNumber - minDate.DayNumber + 1);
        return (decimal.Round(totalExpenses / spanDays, 2, MidpointRounding.AwayFromZero), null);
    }

    private static async Task<PeriodComparisonDto?> BuildPeriodComparisonAsync(
        ApplicationDbContext context,
        string userId,
        DateOnly? startDate,
        DateOnly? endDate,
        DashboardViewMode viewMode,
        decimal currentIncome,
        decimal currentExpenses,
        decimal currentNetSaved,
        CancellationToken cancellationToken)
    {
        if (!startDate.HasValue || !endDate.HasValue)
        {
            return null;
        }

        DateOnly prevStart;
        DateOnly prevEnd;

        var isFullCalendarMonth =
            startDate.Value.Day == 1 &&
            endDate.Value == startDate.Value.AddMonths(1).AddDays(-1);

        if (isFullCalendarMonth)
        {
            prevStart = startDate.Value.AddMonths(-1);
            prevEnd = startDate.Value.AddDays(-1);
        }
        else
        {
            var periodDays = endDate.Value.DayNumber - startDate.Value.DayNumber + 1;
            prevEnd = startDate.Value.AddDays(-1);
            prevStart = prevEnd.AddDays(-(periodDays - 1));
        }

        var prevInPeriod = await context.Transactions
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.Date >= prevStart && t.Date <= prevEnd)
            .ToListAsync(cancellationToken);

        // The previous period is grouped the same way, so the comparison compares like with like.
        var prevPeriod = await ApplyTransactionGroupsAsync(
            context, userId, prevInPeriod, prevStart, prevEnd, viewMode, loadCategories: false, cancellationToken);
        var prevRows = prevPeriod.Entries;

        var prevIncome = prevRows.Where(r => r.Type == TransactionType.Income).Sum(r => r.Amount);
        var prevExpenses = prevRows.Sum(r => r.Type.SpendAmount(r.Amount));
        var prevNetSaved = prevIncome - prevExpenses;

        return new PeriodComparisonDto(
            PreviousIncome: prevIncome,
            PreviousExpenses: prevExpenses,
            PreviousNetSaved: prevNetSaved,
            IncomeDeltaPercent: ComputeDeltaPercent(currentIncome, prevIncome),
            ExpensesDeltaPercent: ComputeDeltaPercent(currentExpenses, prevExpenses),
            NetSavedDeltaPercent: ComputeDeltaPercent(currentNetSaved, prevNetSaved)
        );
    }

    private static decimal? ComputeDeltaPercent(decimal current, decimal previous)
    {
        if (previous == 0m)
        {
            return null;
        }

        return decimal.Round(((current - previous) / Math.Abs(previous)) * 100m, 1, MidpointRounding.AwayFromZero);
    }

    private static int CalculateMonthCount(
        DateOnly? startDate,
        DateOnly? endDate,
        IReadOnlyList<Transaction> transactions)
    {
        if (startDate.HasValue && endDate.HasValue)
        {
            return ((endDate.Value.Year - startDate.Value.Year) * 12)
                   + (endDate.Value.Month - startDate.Value.Month)
                   + 1;
        }

        if (transactions.Count == 0)
        {
            return 0;
        }

        var effectiveStart = startDate ?? transactions.Min(t => t.Date);
        var effectiveEnd = endDate ?? transactions.Max(t => t.Date);

        if (effectiveEnd < effectiveStart)
        {
            return 1;
        }

        return Math.Max(1,
            ((effectiveEnd.Year - effectiveStart.Year) * 12)
            + (effectiveEnd.Month - effectiveStart.Month)
            + 1);
    }

    /// <summary>
    /// Builds spend per category and subcategory from expenses minus refunds. A (sub)category whose refunds
    /// exceed its expenses is shown at 0 and reports the excess as <c>RefundSurplus</c>. Percentages are taken
    /// of the sum of the shown (clamped) amounts, so the bars still add up to 100%.
    /// </summary>
    private static List<CategorySpendingDto> BuildCategoryBreakdown(
        IReadOnlyList<Transaction> spending,
        int monthCount)
    {
        if (spending.Count == 0)
        {
            return [];
        }

        var parentGroups = spending
            .GroupBy(t => new
            {
                t.CategoryId,
                CategoryName = t.Category?.Name ?? "Uncategorized",
                ColorCode = t.CategoryId.HasValue
                    ? ResolveColor(t.Category?.ColorCode, t.Category?.Name ?? "Category")
                    : UncategorizedColor
            })
            .Select(g =>
            {
                var parentNet = g.Sum(t => t.Type.SpendAmount(t.Amount));
                var essentialNet = EssentialSpend(g);
                var hasEssential = g.Any(t => NecessityOf(t) == SpendingNecessity.Essential);
                var hasDiscretionary = g.Any(t => NecessityOf(t) == SpendingNecessity.Discretionary);

                var subGroups = g
                    .GroupBy(t => new
                    {
                        t.SubcategoryId,
                        SubcategoryName = t.Subcategory?.Name ?? "General",
                        SubColor = !string.IsNullOrWhiteSpace(t.Subcategory?.ColorCode)
                            ? t.Subcategory.ColorCode!
                            : g.Key.ColorCode
                    })
                    .Select(sg => new
                    {
                        sg.Key,
                        Net = sg.Sum(t => t.Type.SpendAmount(t.Amount)),
                        Count = sg.Count(),
                        // Every entry of a subgroup has the same main category and subcategory.
                        Necessity = NecessityOf(sg.First())
                    })
                    .ToList();

                return new
                {
                    g.Key,
                    Net = parentNet,
                    Total = Math.Max(0m, parentNet),
                    Count = g.Count(),
                    SubGroups = subGroups,
                    EssentialNet = essentialNet,
                    DiscretionaryNet = parentNet - essentialNet,
                    Badge = hasEssential
                        ? hasDiscretionary ? NecessityBadge.Mixed : NecessityBadge.Essential
                        : NecessityBadge.None
                };
            })
            .ToList();

        var breakdownBase = parentGroups.Sum(p => p.Total);

        return parentGroups
            .Select(p =>
            {
                var parentPct = Percent(p.Total, breakdownBase);
                var monthlyAvg = monthCount > 0
                    ? decimal.Round(p.Total / monthCount, 2, MidpointRounding.AwayFromZero)
                    : 0m;

                var subBase = p.SubGroups.Sum(s => Math.Max(0m, s.Net));
                var subcategories = p.SubGroups
                    .Select(s =>
                    {
                        var subTotal = Math.Max(0m, s.Net);
                        return new SubcategorySpendingDto(
                            SubcategoryId: s.Key.SubcategoryId,
                            SubcategoryName: s.Key.SubcategoryName,
                            ColorCode: s.Key.SubColor,
                            TotalAmount: subTotal,
                            PercentageOfParent: Percent(subTotal, subBase),
                            PercentageOfTotalExpenses: Percent(subTotal, breakdownBase),
                            TransactionCount: s.Count,
                            RefundSurplus: Math.Max(0m, -s.Net),
                            EffectiveNecessity: s.Necessity
                        );
                    })
                    .OrderByDescending(s => s.TotalAmount)
                    .ThenBy(s => s.SubcategoryName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return new CategorySpendingDto(
                    CategoryId: p.Key.CategoryId,
                    CategoryName: p.Key.CategoryName,
                    ColorCode: p.Key.ColorCode,
                    TotalAmount: p.Total,
                    Percentage: parentPct,
                    MonthlyAverage: monthlyAvg,
                    TransactionCount: p.Count,
                    Subcategories: subcategories,
                    RefundSurplus: Math.Max(0m, -p.Net),
                    EssentialAmount: p.EssentialNet,
                    DiscretionaryAmount: p.DiscretionaryNet,
                    NecessityBadge: p.Badge
                );
            })
            .OrderByDescending(c => c.TotalAmount)
            .ThenBy(c => c.CategoryName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Uncategorized spending is discretionary; otherwise the entry's (sub)category decides.</summary>
    private static SpendingNecessity NecessityOf(Transaction t) =>
        t.CategoryId.HasValue
            ? SpendingNecessityResolver.Resolve(t.Category, t.Subcategory)
            : SpendingNecessityResolver.Default;

    /// <summary>Net essential spend (expenses minus refunds) of the entries; income and transfers count 0.</summary>
    private static decimal EssentialSpend(IEnumerable<Transaction> entries) =>
        entries
            .Where(t => NecessityOf(t) == SpendingNecessity.Essential)
            .Sum(t => t.Type.SpendAmount(t.Amount));

    private static decimal Percent(decimal part, decimal whole) =>
        whole > 0m
            ? decimal.Round((part / whole) * 100m, 1, MidpointRounding.AwayFromZero)
            : 0m;

    private static List<MonthlyTrendDto> BuildMonthlyTrends(IReadOnlyList<Transaction> transactions)
    {
        if (transactions.Count == 0)
        {
            return [];
        }

        return transactions
            .GroupBy(t => new { t.Date.Year, t.Date.Month })
            .OrderBy(g => g.Key.Year)
            .ThenBy(g => g.Key.Month)
            .Select(g =>
            {
                var income = g.Where(t => t.Type == TransactionType.Income).Sum(t => t.Amount);
                var expenses = g.Sum(t => t.Type.SpendAmount(t.Amount));
                var essential = EssentialSpend(g);
                var label = new DateOnly(g.Key.Year, g.Key.Month, 1)
                    .ToString("MMM yyyy", CultureInfo.InvariantCulture);

                return new MonthlyTrendDto(
                    Year: g.Key.Year,
                    Month: g.Key.Month,
                    Label: label,
                    Income: income,
                    Expenses: expenses,
                    Saved: income - expenses,
                    EssentialExpenses: essential,
                    DiscretionaryExpenses: expenses - essential
                );
            })
            .ToList();
    }

    private static List<MerchantSpendingDto> BuildTopMerchants(
        IReadOnlyList<Transaction> expenses,
        decimal totalExpenses)
    {
        if (expenses.Count == 0)
        {
            return [];
        }

        return expenses
            .GroupBy(
                t => string.IsNullOrWhiteSpace(t.Description) ? "Unknown" : t.Description.Trim(),
                StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var total = g.Sum(t => t.Amount);
                var pct = totalExpenses > 0m
                    ? decimal.Round((total / totalExpenses) * 100m, 1, MidpointRounding.AwayFromZero)
                    : 0m;

                return new MerchantSpendingDto(
                    MerchantName: g.First().Description.Trim() is { Length: > 0 } d ? d : "Unknown",
                    TotalAmount: total,
                    TransactionCount: g.Count(),
                    PercentageOfTotalExpenses: pct
                );
            })
            .OrderByDescending(m => m.TotalAmount)
            .ThenByDescending(m => m.TransactionCount)
            .Take(5)
            .ToList();
    }

    private static string ResolveColor(string? configuredColor, string categoryName)
    {
        if (!string.IsNullOrWhiteSpace(configuredColor))
        {
            return configuredColor.Trim();
        }

        var hash = 0;
        foreach (var ch in categoryName)
        {
            hash = ((hash * 31) + ch) & 0x7FFFFFFF;
        }

        return FallbackPalette[hash % FallbackPalette.Length];
    }

    private sealed record PeriodEntries(
        List<Transaction> Entries,
        List<Transaction> Counted,
        int GroupsBeyondPeriodCount,
        IReadOnlyDictionary<Guid, int> GroupItemCounts);

    /// <summary>
    /// Items view: every transaction in the period is an entry. Transaction groups view: a group is in the period
    /// when its group date is; it then counts with all its members (also those dated outside the period) as one
    /// synthesized entry on the group date, in its effective category. Members of groups dated outside the period
    /// don't count. Loads the members of the period's groups with one extra query.
    /// </summary>
    private static async Task<PeriodEntries> ApplyTransactionGroupsAsync(
        ApplicationDbContext context,
        string userId,
        List<Transaction> inPeriod,
        DateOnly? startDate,
        DateOnly? endDate,
        DashboardViewMode viewMode,
        bool loadCategories,
        CancellationToken cancellationToken)
    {
        var groupIds = inPeriod
            .Where(t => t.TransactionGroupId.HasValue)
            .Select(t => t.TransactionGroupId!.Value)
            .Distinct()
            .ToList();

        if (groupIds.Count == 0)
        {
            return new PeriodEntries(inPeriod, inPeriod, 0, new Dictionary<Guid, int>());
        }

        bool InPeriod(DateOnly date) =>
            (!startDate.HasValue || date >= startDate.Value) && (!endDate.HasValue || date <= endDate.Value);

        var membersQuery = context.Transactions
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.TransactionGroupId.HasValue && groupIds.Contains(t.TransactionGroupId.Value));
        if (loadCategories)
        {
            membersQuery = membersQuery.Include(t => t.Category).Include(t => t.Subcategory);
        }

        var members = await membersQuery.ToListAsync(cancellationToken);
        var membersByGroup = members.GroupBy(t => t.TransactionGroupId!.Value).ToDictionary(g => g.Key, g => g.ToList());

        var groupsBeyondPeriod = membersByGroup.Values.Count(m => m.Any(t => !InPeriod(t.Date)));

        if (viewMode == DashboardViewMode.Items)
        {
            return new PeriodEntries(inPeriod, inPeriod, groupsBeyondPeriod, new Dictionary<Guid, int>());
        }

        var groups = await context.TransactionGroups
            .AsNoTracking()
            .Where(g => g.UserId == userId && groupIds.Contains(g.Id))
            .ToListAsync(cancellationToken);

        var entries = inPeriod
            .Where(t => !t.TransactionGroupId.HasValue || !membersByGroup.ContainsKey(t.TransactionGroupId.Value))
            .ToList();
        var counted = new List<Transaction>(entries);
        var itemCounts = new Dictionary<Guid, int>();
        var synthesized = new List<(Transaction Entry, Guid? CategoryId, Guid? SubcategoryId)>();

        foreach (var group in groups)
        {
            if (!membersByGroup.TryGetValue(group.Id, out var groupMembers))
            {
                continue;
            }

            var calculatorMembers = groupMembers.Select(ToCalculatorMember).ToList();
            var groupDate = TransactionGroupCalculator.GroupDate(calculatorMembers);
            if (groupDate is null || !InPeriod(groupDate.Value))
            {
                continue;
            }

            counted.AddRange(groupMembers);

            var net = TransactionGroupCalculator.NetAmount(calculatorMembers);
            var effective = TransactionGroupCalculator.ResolveCategory(group.CategoryId, group.SubcategoryId, calculatorMembers);

            var entry = new Transaction
            {
                Id = group.Id,
                UserId = userId,
                Date = groupDate.Value,
                // A group that got more back than it cost counts as a refund in its category (clamped there).
                Type = net >= 0m ? TransactionType.Expense : TransactionType.Refund,
                Amount = Math.Abs(net),
                Description = group.Name,
                Notes = group.Notes,
                CategoryId = effective.CategoryId,
                SubcategoryId = effective.CategoryId.HasValue ? effective.SubcategoryId : null,
                TransactionGroupId = group.Id,
                TransactionGroup = group,
                CreatedAtUtc = group.CreatedAtUtc
            };

            itemCounts[group.Id] = groupMembers.Count;
            synthesized.Add((entry, entry.CategoryId, entry.SubcategoryId));
            entries.Add(entry);
        }

        if (loadCategories)
        {
            // Effective categories need their name and color for the breakdown: one query for all of them.
            var categoryIds = synthesized
                .SelectMany(s => new[] { s.CategoryId, s.SubcategoryId })
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

            var categories = categoryIds.Count == 0
                ? new Dictionary<Guid, Category>()
                : await context.Categories
                    .AsNoTracking()
                    .Where(c => c.UserId == userId && categoryIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, cancellationToken);

            foreach (var (entry, categoryId, subcategoryId) in synthesized)
            {
                entry.Category = categoryId.HasValue ? categories.GetValueOrDefault(categoryId.Value) : null;
                entry.Subcategory = subcategoryId.HasValue ? categories.GetValueOrDefault(subcategoryId.Value) : null;
            }
        }

        var ordered = entries
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.CreatedAtUtc)
            .ToList();

        return new PeriodEntries(ordered, counted, groupsBeyondPeriod, itemCounts);
    }

    private static TransactionGroupCalculator.Member ToCalculatorMember(Transaction t) =>
        new(t.Id, t.Date, t.Amount, t.Type, t.CategoryId, t.SubcategoryId, t.CreatedAtUtc);

    private static TransactionDto MapToDto(Transaction t, IReadOnlyDictionary<Guid, int> groupItemCounts) => new(
        Id: t.Id,
        Date: t.Date,
        Amount: t.Amount,
        Description: t.Description,
        Type: t.Type,
        CategoryId: t.CategoryId,
        CategoryName: t.Category?.Name,
        SubcategoryId: t.SubcategoryId,
        SubcategoryName: t.Subcategory?.Name,
        Notes: t.Notes,
        CreatedAtUtc: t.CreatedAtUtc,
        PaymentMethod: t.PaymentMethod,
        TransactionGroupId: t.TransactionGroupId,
        TransactionGroupName: t.TransactionGroup?.Name,
        // A synthesized group entry carries the group's id as its own id.
        TransactionGroupItemCount: t.Id == t.TransactionGroupId && groupItemCounts.TryGetValue(t.Id, out var count)
            ? count
            : null
    );
}
