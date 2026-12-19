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
/// <param name="PriceIncreases">Active recurring payments that got more expensive this month, largest yearly impact first.</param>
/// <param name="NewMerchants">Payees (category rules) paid this month and not in the 12 months before, largest first.</param>
public sealed record InsightSignalsDto(
    DateOnly Month,
    DateOnly CurrentMonth,
    bool MonthInProgress,
    DashboardViewMode ViewMode,
    IReadOnlyList<CategorySignalDto> Spikes,
    IReadOnlyList<CategorySignalDto> Drops,
    IReadOnlyList<UnusualTransactionSignalDto> UnusualTransactions,
    IReadOnlyList<PriceIncreaseSignalDto> PriceIncreases,
    IReadOnlyList<NewMerchantSignalDto> NewMerchants)
{
    public bool IsEmpty =>
        Spikes.Count == 0 && Drops.Count == 0 && UnusualTransactions.Count == 0 &&
        PriceIncreases.Count == 0 && NewMerchants.Count == 0;

    /// <summary>The signals with the largest € impact, of every kind.</summary>
    public IReadOnlyList<InsightSignalDto> TopByImpact(int count) =>
        Spikes.Cast<InsightSignalDto>()
            .Concat(Drops)
            .Concat(UnusualTransactions)
            .Concat(PriceIncreases)
            .Concat(NewMerchants)
            .OrderByDescending(s => s.Impact)
            .Take(count)
            .ToList();
}

public enum InsightSignalKind
{
    CategorySpike,
    CategoryDrop,
    UnusualTransaction,
    PriceIncrease,
    NewMerchant
}

/// <summary>An active recurring payment whose latest payment (in the evaluated month) costs more than the one before.</summary>
/// <param name="RuleId">The payee: the category rule that matches its payments.</param>
/// <param name="Name">The rule's name.</param>
/// <param name="YearlyImpact">(latest − previous) × payments per year.</param>
public sealed record PriceIncreaseSignalDto(
    Guid RuleId,
    string Name,
    RecurringCadence Cadence,
    DateOnly Date,
    decimal PreviousAmount,
    decimal LatestAmount,
    decimal YearlyImpact,
    string ColorCode)
    : InsightSignalDto(InsightSignalKind.PriceIncrease, YearlyImpact);

/// <summary>The first expense (≥ €20) of a payee that was not paid in the 12 months before the evaluated month.</summary>
/// <param name="RuleId">The payee: the category rule that matches the expense.</param>
/// <param name="Name">The rule's name.</param>
public sealed record NewMerchantSignalDto(
    Guid RuleId,
    string Name,
    Guid TransactionId,
    DateOnly Date,
    string Description,
    decimal Amount,
    Guid? CategoryId,
    Guid? SubcategoryId,
    string CategoryDisplayName,
    string ColorCode)
    : InsightSignalDto(InsightSignalKind.NewMerchant, Amount);

/// <summary>The Insights "Recurring payments" tab.</summary>
/// <param name="AsOf">The day the detection looked from (today).</param>
/// <param name="From">First day of the history that was searched.</param>
/// <param name="Payments">Every detected recurring payment, ignored ones included, highest yearly cost first.</param>
/// <param name="UnenrichedPayPalCount">PayPal debits without their merchant, left out of the detection.</param>
public sealed record RecurringPaymentsDto(
    DateOnly AsOf,
    DateOnly From,
    IReadOnlyList<RecurringPaymentDto> Payments,
    int UnenrichedPayPalCount)
{
    /// <summary>What the totals count: active payments the user did not ignore.</summary>
    public IReadOnlyList<RecurringPaymentDto> Counted =>
        Payments.Where(p => p.State == RecurringPaymentState.Active && p.Status != RecurringPaymentStatus.Ignored).ToList();

    public decimal YearlyCost => Counted.Sum(p => p.YearlyCost);

    public decimal EssentialYearlyCost => Counted.Where(p => p.Necessity == SpendingNecessity.Essential).Sum(p => p.YearlyCost);

    /// <summary>"Easy savings": every cancelled discretionary payment saves its yearly cost.</summary>
    public decimal DiscretionaryYearlyCost => Counted.Where(p => p.Necessity != SpendingNecessity.Essential).Sum(p => p.YearlyCost);
}

/// <summary>A payee (category rule) that is paid on a regular cadence.</summary>
/// <param name="RuleId">The category rule that matches the payments.</param>
/// <param name="Name">The rule's name.</param>
/// <param name="CategoryId">Category of the latest payment; null when it is uncategorized.</param>
/// <param name="Necessity">Of the latest payment's category (uncategorized = discretionary).</param>
/// <param name="TypicalAmount">The latest amount after a price change, otherwise the median of the last 3 payments.</param>
/// <param name="YearlyCost">Typical amount × payments per year.</param>
/// <param name="Status">The user's verdict; null when not reviewed.</param>
/// <param name="PriceChange">Latest vs. previous amount, when they differ by at least 5% and €1.</param>
/// <param name="Items">The payments, newest first.</param>
public sealed record RecurringPaymentDto(
    Guid RuleId,
    string Name,
    Guid? CategoryId,
    Guid? SubcategoryId,
    string CategoryDisplayName,
    string ColorCode,
    SpendingNecessity Necessity,
    RecurringCadence Cadence,
    decimal TypicalAmount,
    decimal YearlyCost,
    DateOnly LastPaymentDate,
    DateOnly NextExpectedDate,
    RecurringPaymentState State,
    RecurringPaymentStatus? Status,
    RecurringPriceChangeDto? PriceChange,
    IReadOnlyList<RecurringPaymentItemDto> Items);

/// <param name="ChangedOn">Date of the latest payment, the first at the new amount.</param>
/// <param name="YearlyImpact">(latest − previous) × payments per year; negative for a decrease.</param>
public sealed record RecurringPriceChangeDto(
    decimal PreviousAmount,
    decimal LatestAmount,
    DateOnly ChangedOn,
    decimal YearlyImpact)
{
    public bool IsIncrease => LatestAmount > PreviousAmount;
}

public sealed record RecurringPaymentItemDto(Guid TransactionId, DateOnly Date, decimal Amount, string Description);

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
