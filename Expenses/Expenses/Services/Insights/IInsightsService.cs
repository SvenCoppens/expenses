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

    /// <summary>
    /// What is unusual in <paramref name="month"/> (default: the current month, evaluated "so far"): categories far
    /// above or below their normal spending and expenses far above what is usual in their category. Category signals
    /// follow <paramref name="viewMode"/>; unusual transactions always look at individual expenses.
    /// </summary>
    Task<Result<InsightSignalsDto>> GetSignalsAsync(
        string userId,
        DateOnly? month = null,
        DashboardViewMode viewMode = DashboardViewMode.TransactionGroups,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Payments that repeat monthly, quarterly or yearly in the last 18 months, per payee (the category rule that
    /// matches them), with their yearly cost, price change and the user's verdict. Ignored ones are included.
    /// </summary>
    Task<Result<RecurringPaymentsDto>> GetRecurringPaymentsAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Confirms or ignores the recurring payment of a rule; null removes the verdict.</summary>
    Task<Result> SetRecurringPaymentStatusAsync(
        string userId,
        Guid ruleId,
        RecurringPaymentStatus? status,
        CancellationToken cancellationToken = default);
}
