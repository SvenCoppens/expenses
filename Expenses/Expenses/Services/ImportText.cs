using Expenses.Data.Configurations;

namespace Expenses.Services;

/// <summary>
/// Trims and cuts imported text to what the database columns hold. Shared by every import and enrichment, so all of
/// them apply the same limits (taken from the entity configurations).
/// </summary>
internal static class ImportText
{
    /// <summary>The trimmed description, at most <see cref="TransactionConfiguration.MaxDescriptionLength"/> characters.</summary>
    public static string Description(string value) =>
        Truncate(value.Trim(), TransactionConfiguration.MaxDescriptionLength);

    /// <summary>The trimmed notes, at most <see cref="TransactionConfiguration.MaxNotesLength"/> characters; null when blank.</summary>
    public static string? Notes(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Truncate(value.Trim(), TransactionConfiguration.MaxNotesLength);

    /// <summary>The trimmed category name, at most <see cref="CategoryConfiguration.MaxNameLength"/> characters; null when blank.</summary>
    public static string? CategoryName(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Truncate(value.Trim(), CategoryConfiguration.MaxNameLength);

    public static string Truncate(string value, int maxLength) =>
        value.Length > maxLength ? value[..maxLength] : value;
}
