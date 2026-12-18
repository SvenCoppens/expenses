using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record ParsedPayPalActivity(
    int ItemIndex,
    DateOnly Date,
    decimal Amount,
    TransactionType Type,
    string MerchantName,
    string? ItemTitle = null,
    string? Notes = null,
    string? PayPalTransactionId = null
);

public sealed record PayPalParseResult(
    IReadOnlyList<ParsedPayPalActivity> Activities,
    IReadOnlyList<string> Warnings
);

public sealed record PayPalEnrichPreviewRow(
    Guid TransactionId,
    DateOnly TransactionDate,
    DateOnly PayPalDate,
    decimal Amount,
    TransactionType Type,
    string CurrentDescription,
    string ProposedDescription,
    string? CurrentCategoryName,
    Guid? ProposedCategoryId,
    string? ProposedCategoryName,
    Guid? ProposedSubcategoryId,
    string? ProposedSubcategoryName,
    string? MatchedRuleName,
    string MerchantName,
    string? ProposedNotes,
    bool SelectedByDefault = true,
    // Set when the matched rule changes the type (Income -> Refund).
    TransactionType? ProposedType = null
);

public sealed record PayPalEnrichPreviewResult(
    IReadOnlyList<PayPalEnrichPreviewRow> MatchedRows,
    int TotalPayPalRecordsParsed,
    int UnmatchedPayPalRecordsCount,
    IReadOnlyList<string> Warnings
);

public sealed record PayPalEnrichApplyItem(
    Guid TransactionId,
    string NewDescription,
    string? NewNotes,
    Guid? NewCategoryId,
    Guid? NewSubcategoryId,
    // Only Refund is applied, and only to an Income transaction.
    TransactionType? NewType = null
);

public sealed record PayPalEnrichApplyResult(
    int EnrichedCount,
    int CategorizedCount
);
