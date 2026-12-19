namespace Expenses.Services.PayPal;

/// <summary>How PayPal debits look in bank descriptions, before and after enrichment.</summary>
public static class PayPalText
{
    /// <summary>Enrichment replaces the description with "PayPal - &lt;merchant&gt;".</summary>
    public const string EnrichedPrefix = "PayPal - ";

    /// <summary>
    /// A bank debit that mentions PayPal but was not enriched: it says "PayPal", not who was paid, so many unrelated
    /// purchases share the same text.
    /// </summary>
    public static bool IsUnenriched(string? description) =>
        !string.IsNullOrWhiteSpace(description) &&
        description.Contains("paypal", StringComparison.OrdinalIgnoreCase) &&
        !description.TrimStart().StartsWith(EnrichedPrefix, StringComparison.OrdinalIgnoreCase);
}
