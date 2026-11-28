using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record ParsedVisaTransaction(
    int ItemIndex,
    int Year,
    int Month,
    DateOnly Date,
    decimal Amount,
    TransactionType Type,
    string Description,
    string? Notes,
    bool IsUpcoming = false,
    long? TransactionNumber = null
);

public sealed record ParsedVisaStatement(
    int Year,
    int Month,
    decimal Expends,
    IReadOnlyList<ParsedVisaTransaction> Transactions
);

public sealed record VisaParseResult(
    IReadOnlyList<ParsedVisaStatement> Statements,
    IReadOnlyList<string> Warnings
);

public sealed record VisaSettlementCandidate(
    Guid TransactionId,
    DateOnly Date,
    decimal Amount,
    string Description,
    TransactionType Type,
    string? CategoryName
);

public sealed record VisaMonthPreview(
    int Year,
    int Month,
    decimal StatementTotal,
    int ItemCount,
    VisaSettlementCandidate? MatchedSettlement,
    bool ConvertSettlementToTransferByDefault,
    IReadOnlyList<VisaSettlementCandidate> AlternativeCandidates
);

public sealed record VisaItemPreviewRow(
    Guid StagingId,
    int Year,
    int Month,
    DateOnly Date,
    decimal Amount,
    TransactionType Type,
    string Description,
    string? Notes,
    Guid? ProposedCategoryId,
    string? ProposedCategoryName,
    Guid? ProposedSubcategoryId,
    string? ProposedSubcategoryName,
    string? MatchedRuleName,
    bool IsDuplicate,
    string? DuplicateReason,
    bool SelectedByDefault = true
);

public sealed record VisaEnrichPreviewResult(
    IReadOnlyList<VisaMonthPreview> Months,
    IReadOnlyList<VisaItemPreviewRow> Rows,
    int TotalParsedTransactions,
    int SkippedUpcomingCount,
    IReadOnlyList<string> Warnings
);

public sealed record VisaSettlementConversion(
    Guid TransactionId,
    int Year,
    int Month,
    int ImportedItemCount,
    decimal StatementTotal
);

public sealed record VisaEnrichApplyItem(
    DateOnly Date,
    decimal Amount,
    TransactionType Type,
    string Description,
    string? Notes,
    Guid? CategoryId,
    Guid? SubcategoryId
);

public sealed record VisaEnrichApplyResult(
    int ImportedCount,
    int CategorizedCount,
    int ConvertedSettlementsCount
);
