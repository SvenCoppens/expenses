namespace Expenses.Models.Enums;

/// <summary>How often a detected recurring payment comes back.</summary>
public enum RecurringCadence
{
    Monthly,
    Quarterly,
    Yearly
}

/// <summary>Whether a detected recurring payment is still being paid.</summary>
public enum RecurringPaymentState
{
    /// <summary>The last payment is less than 1.5 intervals ago.</summary>
    Active,

    /// <summary>No payment for more than 1.5 intervals: a cancellation that took effect, or a missed payment.</summary>
    PossiblyStopped
}
