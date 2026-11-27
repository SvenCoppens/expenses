using System.Globalization;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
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
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<DashboardSummaryDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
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
                .Where(t => t.UserId == userId);

            if (startDate.HasValue)
            {
                query = query.Where(t => t.Date >= startDate.Value);
            }

            if (endDate.HasValue)
            {
                query = query.Where(t => t.Date <= endDate.Value);
            }

            var transactions = await query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var totalIncome = transactions
                .Where(t => t.Type == TransactionType.Income)
                .Sum(t => t.Amount);

            var expenses = transactions
                .Where(t => t.Type == TransactionType.Expense)
                .ToList();

            var totalExpenses = expenses.Sum(t => t.Amount);

            var totalTransfers = transactions
                .Where(t => t.Type == TransactionType.Transfer)
                .Sum(t => t.Amount);

            var netSaved = totalIncome - totalExpenses;
            var incomeCount = transactions.Count(t => t.Type == TransactionType.Income);
            var expenseCount = expenses.Count;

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

            var categoryBreakdown = BuildCategoryBreakdown(expenses, totalExpenses, monthCount);
            var monthlyTrends = BuildMonthlyTrends(transactions);
            var recentTransactions = transactions
                .Take(5)
                .Select(MapToDto)
                .ToList();

            var summary = new DashboardSummaryDto(
                StartDate: startDate,
                EndDate: endDate,
                MonthCount: monthCount,
                TotalIncome: totalIncome,
                TotalExpenses: totalExpenses,
                NetSaved: netSaved,
                TotalTransfers: totalTransfers,
                TransactionCount: transactions.Count,
                IncomeCount: incomeCount,
                ExpenseCount: expenseCount,
                AverageMonthlyIncome: avgIncome,
                AverageMonthlyExpenses: avgExpenses,
                AverageMonthlySaved: avgSaved,
                CategoryBreakdown: categoryBreakdown,
                MonthlyTrends: monthlyTrends,
                RecentTransactions: recentTransactions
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

    private static List<CategorySpendingDto> BuildCategoryBreakdown(
        IReadOnlyList<Transaction> expenses,
        decimal totalExpenses,
        int monthCount)
    {
        if (expenses.Count == 0)
        {
            return [];
        }

        var parentGroups = expenses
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
                var parentTotal = g.Sum(t => t.Amount);
                var parentPct = totalExpenses > 0
                    ? decimal.Round((parentTotal / totalExpenses) * 100m, 1, MidpointRounding.AwayFromZero)
                    : 0m;
                var monthlyAvg = monthCount > 0
                    ? decimal.Round(parentTotal / monthCount, 2, MidpointRounding.AwayFromZero)
                    : 0m;

                var subcategories = g
                    .GroupBy(t => new
                    {
                        t.SubcategoryId,
                        SubcategoryName = t.Subcategory?.Name ?? "General",
                        SubColor = !string.IsNullOrWhiteSpace(t.Subcategory?.ColorCode)
                            ? t.Subcategory.ColorCode!
                            : g.Key.ColorCode
                    })
                    .Select(sg =>
                    {
                        var subTotal = sg.Sum(t => t.Amount);
                        var pctOfParent = parentTotal > 0
                            ? decimal.Round((subTotal / parentTotal) * 100m, 1, MidpointRounding.AwayFromZero)
                            : 0m;
                        var pctOfTotal = totalExpenses > 0
                            ? decimal.Round((subTotal / totalExpenses) * 100m, 1, MidpointRounding.AwayFromZero)
                            : 0m;

                        return new SubcategorySpendingDto(
                            SubcategoryId: sg.Key.SubcategoryId,
                            SubcategoryName: sg.Key.SubcategoryName,
                            ColorCode: sg.Key.SubColor,
                            TotalAmount: subTotal,
                            PercentageOfParent: pctOfParent,
                            PercentageOfTotalExpenses: pctOfTotal,
                            TransactionCount: sg.Count()
                        );
                    })
                    .OrderByDescending(s => s.TotalAmount)
                    .ThenBy(s => s.SubcategoryName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return new CategorySpendingDto(
                    CategoryId: g.Key.CategoryId,
                    CategoryName: g.Key.CategoryName,
                    ColorCode: g.Key.ColorCode,
                    TotalAmount: parentTotal,
                    Percentage: parentPct,
                    MonthlyAverage: monthlyAvg,
                    TransactionCount: g.Count(),
                    Subcategories: subcategories
                );
            })
            .OrderByDescending(c => c.TotalAmount)
            .ThenBy(c => c.CategoryName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return parentGroups;
    }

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
                var expenses = g.Where(t => t.Type == TransactionType.Expense).Sum(t => t.Amount);
                var label = new DateOnly(g.Key.Year, g.Key.Month, 1)
                    .ToString("MMM yyyy", CultureInfo.InvariantCulture);

                return new MonthlyTrendDto(
                    Year: g.Key.Year,
                    Month: g.Key.Month,
                    Label: label,
                    Income: income,
                    Expenses: expenses,
                    Saved: income - expenses
                );
            })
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

    private static TransactionDto MapToDto(Transaction t) => new(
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
        CreatedAtUtc: t.CreatedAtUtc
    );
}
