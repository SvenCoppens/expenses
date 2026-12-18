using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

/// <summary>The Insights Trends tab: spending per category per month, compared with what is normal for the user.</summary>
/// <param name="SelectedMonth">First day of the month the comparisons are about.</param>
/// <param name="CurrentMonth">First day of the current month (the latest month that can be selected).</param>
/// <param name="Months">The table's months, oldest first, ending with the selected month.</param>
/// <param name="Rows">Main categories (and Uncategorized), sorted by largest increase vs. baseline.</param>
/// <param name="Total">Net spending of all categories (not clamped, like the dashboard's total expenses).</param>
/// <param name="Essential">Net essential spending.</param>
/// <param name="Discretionary">Net discretionary spending (uncategorized included).</param>
public sealed record CategoryTrendsDto(
    DateOnly SelectedMonth,
    DateOnly CurrentMonth,
    bool SelectedMonthInProgress,
    DashboardViewMode ViewMode,
    IReadOnlyList<TrendMonthDto> Months,
    IReadOnlyList<CategoryTrendRowDto> Rows,
    CategoryTrendRowDto Total,
    CategoryTrendRowDto Essential,
    CategoryTrendRowDto Discretionary);

/// <param name="InProgress">The current month: its amounts are not final.</param>
/// <param name="HasHistory">False for months before the user's first transaction: their amounts mean "no data", not €0.</param>
public sealed record TrendMonthDto(
    int Year,
    int Month,
    string Label,
    bool InProgress,
    bool HasHistory)
{
    public DateOnly FirstDay => new(Year, Month, 1);

    public DateOnly LastDay => FirstDay.AddMonths(1).AddDays(-1);
}

/// <summary>
/// One row of the Trends table. Category rows show amounts clamped at €0 (a refund surplus is reported separately);
/// the Total / Essential / Discretionary rows show net amounts. Comparison values are null when there is too little
/// history for them.
/// </summary>
/// <param name="CategoryId">Main category; null for Uncategorized and the subtotal rows.</param>
/// <param name="SubcategoryId">Subcategory; null for main category rows and the "General" (no subcategory) row.</param>
/// <param name="Cells">One per month of <see cref="CategoryTrendsDto.Months"/>, same order.</param>
/// <param name="Baseline">Median of the 6 completed months before the selected month; null with fewer than 3 months of data.</param>
/// <param name="SameMonthLastYear">Null when that month is before the user's first transaction.</param>
/// <param name="PreviousYearToDate">Same months one year earlier; null when that period is not fully covered by the user's data.</param>
/// <param name="Previous12Months">The 12 months before the last 12; null when not fully covered by the user's data.</param>
public sealed record CategoryTrendRowDto(
    TrendRowKind Kind,
    Guid? CategoryId,
    Guid? SubcategoryId,
    string Name,
    string ColorCode,
    IReadOnlyList<TrendCellDto> Cells,
    decimal SelectedAmount,
    decimal? Baseline,
    decimal? DeltaAmount,
    decimal? DeltaPercent,
    decimal? SameMonthLastYear,
    decimal YearToDate,
    decimal? PreviousYearToDate,
    decimal? YearToDateDeltaPercent,
    decimal Last12Months,
    decimal? Previous12Months,
    decimal? Last12MonthsDeltaPercent,
    IReadOnlyList<CategoryTrendRowDto> Subcategories);

/// <param name="RefundSurplus">How much refunds exceeded expenses this month (the amount is then €0).</param>
/// <param name="ShadeLevel">
/// Amount vs. the row's baseline: 0 within ±15%, 1..3 above (stronger the bigger the difference), -1..-3 below;
/// null when the row has no baseline or the month has no history.
/// </param>
public sealed record TrendCellDto(
    int Year,
    int Month,
    decimal Amount,
    decimal RefundSurplus,
    int? ShadeLevel);
