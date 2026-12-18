using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public enum CsvImportFormat
{
    SideBySideBudgetSheet = 1,
    StandardSingleTable = 2
}

public sealed record ParsedCsvTransaction(
    int RowNumber,
    DateOnly Date,
    decimal Amount,
    string Description,
    TransactionType Type,
    string? CategoryName = null,
    string? SubcategoryName = null,
    PaymentMethod PaymentMethod = PaymentMethod.Bank,
    // Optional TransactionGroup column; found or created by name on import.
    string? TransactionGroupName = null
);

public sealed record CsvParseResult(
    CsvImportFormat DetectedFormat,
    IReadOnlyList<ParsedCsvTransaction> Transactions,
    IReadOnlyList<string> Warnings
);

public sealed record CsvStagedRow(
    Guid StagingId,
    ParsedCsvTransaction Transaction,
    bool IsDuplicate,
    string? DuplicateReason,
    bool SelectedByDefault
);

public sealed record CsvImportPreviewResult(
    CsvImportFormat DetectedFormat,
    IReadOnlyList<CsvStagedRow> Rows,
    IReadOnlyList<string> CategoriesToCreate,
    IReadOnlyList<string> Warnings
);

public sealed record CsvImportResult(
    int ImportedCount,
    int SkippedCount,
    int CreatedCategoriesCount
);
