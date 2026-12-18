using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record DashboardSummaryDto(
    DateOnly? StartDate,
    DateOnly? EndDate,
    int MonthCount,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetSaved,
    decimal TotalTransfers,
    decimal SavingsRatePercent,
    decimal DailyAverageExpenses,
    decimal? ProjectedMonthlyExpenses,
    int UncategorizedCount,
    decimal UncategorizedAmount,
    int TransactionCount,
    int IncomeCount,
    int ExpenseCount,
    decimal AverageMonthlyIncome,
    decimal AverageMonthlyExpenses,
    decimal AverageMonthlySaved,
    PeriodComparisonDto? Comparison,
    IReadOnlyList<CategorySpendingDto> CategoryBreakdown,
    IReadOnlyList<MonthlyTrendDto> MonthlyTrends,
    IReadOnlyList<MerchantSpendingDto> TopMerchants,
    IReadOnlyList<TransactionDto> LargestExpenses,
    IReadOnlyList<TransactionDto> RecentTransactions,
    // Sum of Refund transactions in the period; already subtracted from TotalExpenses.
    decimal TotalRefunds = 0m,
    int RefundCount = 0,
    DashboardViewMode ViewMode = DashboardViewMode.TransactionGroups,
    // Groups with members both inside and outside the period: their totals differ between the two views.
    int TransactionGroupsBeyondPeriodCount = 0
);

public sealed record PeriodComparisonDto(
    decimal PreviousIncome,
    decimal PreviousExpenses,
    decimal PreviousNetSaved,
    decimal? IncomeDeltaPercent,
    decimal? ExpensesDeltaPercent,
    decimal? NetSavedDeltaPercent
);

public sealed record CategorySpendingDto(
    Guid? CategoryId,
    string CategoryName,
    string ColorCode,
    decimal TotalAmount,
    decimal Percentage,
    decimal MonthlyAverage,
    int TransactionCount,
    IReadOnlyList<SubcategorySpendingDto> Subcategories,
    // Amount by which refunds exceeded spending in the period. TotalAmount is clamped at 0 when this is > 0.
    decimal RefundSurplus = 0m
);

public sealed record SubcategorySpendingDto(
    Guid? SubcategoryId,
    string SubcategoryName,
    string ColorCode,
    decimal TotalAmount,
    decimal PercentageOfParent,
    decimal PercentageOfTotalExpenses,
    int TransactionCount,
    decimal RefundSurplus = 0m
);

public sealed record MonthlyTrendDto(
    int Year,
    int Month,
    string Label,
    decimal Income,
    decimal Expenses,
    decimal Saved
);

public sealed record MerchantSpendingDto(
    string MerchantName,
    decimal TotalAmount,
    int TransactionCount,
    decimal PercentageOfTotalExpenses
);
