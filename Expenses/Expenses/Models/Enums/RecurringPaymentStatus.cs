namespace Expenses.Models.Enums;

/// <summary>
/// What the user said about a detected recurring payment. Stored as an integer: never renumber.
/// No preference at all is "not reviewed yet".
/// </summary>
public enum RecurringPaymentStatus
{
    /// <summary>"Yes, this is a subscription."</summary>
    Confirmed = 1,

    /// <summary>"Not recurring" (e.g. the weekly bakery): hidden by default and left out of totals and signals.</summary>
    Ignored = 2
}
