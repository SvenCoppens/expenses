using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Insights;

/// <summary>
/// Decides whether one payee's payments repeat on a monthly, quarterly or yearly cadence. Pure: the caller groups
/// the payments per payee (<see cref="RulePayees"/>) and passes "today". Thresholds live in <see cref="InsightThresholds"/>.
/// </summary>
public static class RecurringPaymentDetector
{
    public sealed record Payment(Guid TransactionId, DateOnly Date, decimal Amount, string Description);

    /// <param name="TypicalAmount">The latest amount after a price change, otherwise the median of the last 3 payments.</param>
    /// <param name="PriceChange">Latest vs. previous amount, when they differ by at least 5% and €1.</param>
    public sealed record Detection(
        RecurringCadence Cadence,
        decimal TypicalAmount,
        decimal YearlyCost,
        DateOnly LastPaymentDate,
        DateOnly NextExpectedDate,
        RecurringPaymentState State,
        RecurringPriceChangeDto? PriceChange);

    /// <param name="MinDays">Shortest interval between two payments that fits the cadence...</param>
    /// <param name="MaxDays">...and the longest.</param>
    /// <param name="MinPayments">Payments needed to call it recurring.</param>
    /// <param name="Months">The cadence in months, for the next expected date.</param>
    /// <param name="NominalDays">One interval in days, for "possibly stopped".</param>
    private sealed record CadenceRule(
        RecurringCadence Cadence,
        int MinDays,
        int MaxDays,
        int MinPayments,
        int Months,
        int PaymentsPerYear,
        int NominalDays);

    private static readonly CadenceRule[] Cadences =
    [
        new(RecurringCadence.Monthly, MinDays: 25, MaxDays: 35, MinPayments: 3, Months: 1, PaymentsPerYear: 12, NominalDays: 30),
        new(RecurringCadence.Quarterly, MinDays: 80, MaxDays: 100, MinPayments: 3, Months: 3, PaymentsPerYear: 4, NominalDays: 91),
        new(RecurringCadence.Yearly, MinDays: 350, MaxDays: 380, MinPayments: 2, Months: 12, PaymentsPerYear: 1, NominalDays: 365)
    ];

    public static int PaymentsPerYear(RecurringCadence cadence) => Cadences.Single(c => c.Cadence == cadence).PaymentsPerYear;

    /// <summary>
    /// The cadence, amounts and status of the payments up to <paramref name="asOf"/>, or null when they don't repeat:
    /// fewer payments than the cadence needs, more than one interval off the cadence, or amounts that are not stable
    /// (each within ±20% of the median, allowing one price change in between).
    /// </summary>
    public static Detection? Detect(IEnumerable<Payment> payments, DateOnly asOf)
    {
        var sorted = payments
            .Where(p => p.Date <= asOf)
            .OrderBy(p => p.Date)
            .ToList();
        if (sorted.Count < 2)
        {
            return null;
        }

        var intervals = sorted
            .Zip(sorted.Skip(1), (earlier, later) => later.Date.DayNumber - earlier.Date.DayNumber)
            .ToList();

        var cadence = Cadences.FirstOrDefault(c => Fits(c, intervals));
        if (cadence is null || !AmountsStable(sorted.Select(p => p.Amount).ToList()))
        {
            return null;
        }

        var latest = sorted[^1];
        var previous = sorted[^2];
        var priceChange = IsPriceChange(previous.Amount, latest.Amount)
            ? new RecurringPriceChangeDto(
                previous.Amount,
                latest.Amount,
                latest.Date,
                (latest.Amount - previous.Amount) * cadence.PaymentsPerYear)
            : null;

        var typical = priceChange is not null
            ? latest.Amount
            : InsightsService.Median(sorted.TakeLast(3).Select(p => p.Amount));

        var daysSinceLast = asOf.DayNumber - latest.Date.DayNumber;
        var state = daysSinceLast > cadence.NominalDays * InsightThresholds.StoppedAfterIntervals
            ? RecurringPaymentState.PossiblyStopped
            : RecurringPaymentState.Active;

        return new Detection(
            cadence.Cadence,
            typical,
            typical * cadence.PaymentsPerYear,
            latest.Date,
            latest.Date.AddMonths(cadence.Months),
            state,
            priceChange);
    }

    /// <summary>Enough intervals within the cadence's range, and at most one outside it.</summary>
    private static bool Fits(CadenceRule cadence, IReadOnlyList<int> intervals)
    {
        var fitting = intervals.Count(days => days >= cadence.MinDays && days <= cadence.MaxDays);
        var off = intervals.Count - fitting;
        return fitting >= cadence.MinPayments - 1 && off <= InsightThresholds.MaxOffCadenceIntervals;
    }

    /// <summary>All amounts close to their median, or two runs (before and after one price change) that each are.</summary>
    private static bool AmountsStable(IReadOnlyList<decimal> amounts)
    {
        if (CloseToMedian(amounts))
        {
            return true;
        }

        for (var split = 1; split < amounts.Count; split++)
        {
            if (CloseToMedian(amounts.Take(split).ToList()) && CloseToMedian(amounts.Skip(split).ToList()))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CloseToMedian(IReadOnlyList<decimal> amounts)
    {
        var median = InsightsService.Median(amounts);
        var tolerance = median * InsightThresholds.RecurringAmountTolerance;
        return amounts.All(a => Math.Abs(a - median) <= tolerance);
    }

    private static bool IsPriceChange(decimal previous, decimal latest)
    {
        var difference = Math.Abs(latest - previous);
        return difference >= InsightThresholds.MinPriceChangeAmount &&
               difference >= previous * InsightThresholds.MinPriceChangeRatio;
    }
}
