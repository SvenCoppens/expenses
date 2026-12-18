using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Insights;

public interface IInsightsService
{
    /// <summary>
    /// Spending per category per month for the <paramref name="monthCount"/> months ending with
    /// <paramref name="selectedMonth"/> (default: the last completed month), with each category's selected month
    /// compared to its normal spending, the same month last year, year-to-date and the last 12 months.
    /// </summary>
    /// <param name="monthCount">Table length: 6, 12 or 24.</param>
    Task<Result<CategoryTrendsDto>> GetCategoryTrendsAsync(
        string userId,
        DateOnly? selectedMonth = null,
        int monthCount = 12,
        DashboardViewMode viewMode = DashboardViewMode.TransactionGroups,
        CancellationToken cancellationToken = default);
}
