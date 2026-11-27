namespace Expenses.Models.DTOs;

public sealed record DashboardSummaryDto(
    DateOnly? StartDate,
    DateOnly? EndDate,
    int MonthCount,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetSaved,
    decimal TotalTransfers,
    int TransactionCount,
    int IncomeCount,
    int ExpenseCount,
    decimal AverageMonthlyIncome,
    decimal AverageMonthlyExpenses,
    decimal AverageMonthlySaved,
    IReadOnlyList<CategorySpendingDto> CategoryBreakdown,
    IReadOnlyList<MonthlyTrendDto> MonthlyTrends,
    IReadOnlyList<TransactionDto> RecentTransactions
);

public sealed record CategorySpendingDto(
    Guid? CategoryId,
    string CategoryName,
    string ColorCode,
    decimal TotalAmount,
    decimal Percentage,
    decimal MonthlyAverage,
    int TransactionCount,
    IReadOnlyList<SubcategorySpendingDto> Subcategories
);

public sealed record SubcategorySpendingDto(
    Guid? SubcategoryId,
    string SubcategoryName,
    string ColorCode,
    decimal TotalAmount,
    decimal PercentageOfParent,
    decimal PercentageOfTotalExpenses,
    int TransactionCount
);

public sealed record MonthlyTrendDto(
    int Year,
    int Month,
    string Label,
    decimal Income,
    decimal Expenses,
    decimal Saved
);
