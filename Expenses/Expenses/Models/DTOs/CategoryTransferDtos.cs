using Expenses.Models.Entities;
using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

/// <summary>
/// Portable JSON document used to move categories, subcategories and category rules between installations.
/// Rules reference categories by name (not by Id) so the file can be merged into any database.
/// The order of <see cref="Rules"/> is the rule priority (first = highest importance).
/// </summary>
public sealed record CategoryTransferDocument(
    int FormatVersion,
    DateTime ExportedAtUtc,
    IReadOnlyList<CategoryTransferItem> Categories,
    IReadOnlyList<CategoryRuleTransferItem> Rules
);

public sealed record CategoryTransferItem(
    string Name,
    string? ColorCode,
    string? Icon,
    int DisplayOrder,
    IReadOnlyList<SubcategoryTransferItem> Subcategories,
    // Always written on export. Missing in older files: those import as Discretionary.
    SpendingNecessity? Necessity = null
);

public sealed record SubcategoryTransferItem(
    string Name,
    string? ColorCode,
    string? Icon,
    int DisplayOrder,
    // Null = inherit from the main category (also for older files without the property).
    SpendingNecessity? Necessity = null
);

public sealed record CategoryRuleTransferItem(
    string Name,
    bool IsEnabled,
    // Include conditions (any must match) and exclude conditions (none may match). Format version 2 and up.
    IReadOnlyList<RuleCondition> Conditions,
    TransactionType? TransactionTypeFilter,
    decimal? MinAmount,
    decimal? MaxAmount,
    string CategoryName,
    string? SubcategoryName,
    // Missing in files exported before refund rules existed: those import as false.
    bool MarkAsRefund = false
);

public sealed record CategoryTransferExportResult(
    byte[] Content,
    string FileName,
    int CategoryCount,
    int SubcategoryCount,
    int RuleCount
);

public sealed record CategoryTransferImportSummary(
    int CategoriesCreated,
    int SubcategoriesCreated,
    int CategoriesMatched,
    int RulesCreated,
    int RulesSkipped
);
