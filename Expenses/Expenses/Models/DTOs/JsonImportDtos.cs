using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record ParsedJsonTransaction(
    int ItemIndex,
    DateOnly Date,
    decimal Amount,
    string Description,
    TransactionType Type,
    string? CategoryName = null,
    string? SubcategoryName = null,
    string? Notes = null,
    string? Recipient = null,
    PaymentMethod PaymentMethod = PaymentMethod.Bank,
    // Optional "transactionGroup" of the plain format; found or created by name on import.
    string? TransactionGroupName = null
);

public sealed record JsonParseResult(
    IReadOnlyList<ParsedJsonTransaction> Transactions,
    IReadOnlyList<string> Warnings
);

public sealed record JsonStagedRow(
    Guid StagingId,
    ParsedJsonTransaction Transaction,
    bool IsDuplicate,
    string? DuplicateReason,
    bool SelectedByDefault,
    string? MatchedRuleName = null
);

public sealed record JsonImportPreviewResult(
    IReadOnlyList<JsonStagedRow> Rows,
    IReadOnlyList<string> CategoriesToCreate,
    IReadOnlyList<string> Warnings
);

public sealed record JsonImportResult(
    int ImportedCount,
    int SkippedCount,
    int CreatedCategoriesCount
);
