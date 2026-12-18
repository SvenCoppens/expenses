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

/// <summary>The Insights Outliers tab and the Home "This month" card: what is unusual in one month.</summary>
/// <param name="Month">First day of the evaluated month.</param>
/// <param name="CurrentMonth">First day of the current month (the latest month that can be evaluated).</param>
/// <param name="MonthInProgress">The current month, evaluated "so far": it never has drops.</param>
/// <param name="Spikes">Categories far above their baseline, largest impact first.</param>
/// <param name="Drops">Categories far below their baseline (completed months only), largest impact first.</param>
/// <param name="UnusualTransactions">Expenses far above what is usual in their category, largest impact first.</param>
public sealed record InsightSignalsDto(
    DateOnly Month,
    DateOnly CurrentMonth,
    bool MonthInProgress,
    DashboardViewMode ViewMode,
    IReadOnlyList<CategorySignalDto> Spikes,
    IReadOnlyList<CategorySignalDto> Drops,
    IReadOnlyList<UnusualTransactionSignalDto> UnusualTransactions)
{
    public bool IsEmpty => Spikes.Count == 0 && Drops.Count == 0 && UnusualTransactions.Count == 0;

    /// <summary>The signals with the largest € impact, of every kind.</summary>
    public IReadOnlyList<InsightSignalDto> TopByImpact(int count) =>
        Spikes.Cast<InsightSignalDto>()
            .Concat(Drops)
            .Concat(UnusualTransactions)
            .OrderByDescending(s => s.Impact)
            .Take(count)
            .ToList();
}

public enum InsightSignalKind
{
    CategorySpike,
    CategoryDrop,
    UnusualTransaction
}

/// <param name="Impact">How many euros the signal is about (always positive); used for ranking.</param>
public abstract record InsightSignalDto(InsightSignalKind Kind, decimal Impact);

/// <summary>A main category, Uncategorized or a subcategory whose month is far from its baseline.</summary>
/// <param name="CategoryId">Main category; null for Uncategorized.</param>
/// <param name="SubcategoryId">Set when the signal is about a subcategory.</param>
/// <param name="Amount">Spend in the month: expenses minus refunds, at least €0 (as on the Trends tab).</param>
/// <param name="Baseline">Median of the 6 completed months before.</param>
/// <param name="DeltaPercent">Null when the baseline is €0.</param>
public sealed record CategorySignalDto(
    InsightSignalKind Kind,
    Guid? CategoryId,
    Guid? SubcategoryId,
    string CategoryName,
    string? SubcategoryName,
    string ColorCode,
    decimal Amount,
    decimal Baseline,
    decimal DeltaAmount,
    decimal? DeltaPercent)
    : InsightSignalDto(Kind, Math.Abs(DeltaAmount))
{
    public string DisplayName => SubcategoryName is null ? CategoryName : $"{CategoryName} › {SubcategoryName}";
}

/// <summary>An expense far above what is usual in its category.</summary>
/// <param name="UsualAmount">Median of the comparison set.</param>
/// <param name="ThresholdAmount">The amount above which an expense counts as unusual (1.5 × the 90th percentile).</param>
/// <param name="ComparedCount">Number of expenses in the comparison set.</param>
/// <param name="ComparedWithSubcategory">True when compared with the subcategory, false for the main category (or Uncategorized).</param>
public sealed record UnusualTransactionSignalDto(
    Guid TransactionId,
    DateOnly Date,
    string Description,
    decimal Amount,
    Guid? CategoryId,
    Guid? SubcategoryId,
    string CategoryName,
    string? SubcategoryName,
    string ColorCode,
    decimal UsualAmount,
    decimal ThresholdAmount,
    int ComparedCount,
    bool ComparedWithSubcategory)
    : InsightSignalDto(InsightSignalKind.UnusualTransaction, Amount - UsualAmount)
{
    public string CategoryDisplayName => SubcategoryName is null ? CategoryName : $"{CategoryName} › {SubcategoryName}";
}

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
