using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record CategoryRuleDto(
    Guid Id,
    string Name,
    int Priority,
    bool IsEnabled,
    RuleMatchField MatchField,
    RuleMatchType MatchType,
    string Pattern,
    TransactionType? TransactionTypeFilter,
    decimal? MinAmount,
    decimal? MaxAmount,
    Guid CategoryId,
    string CategoryName,
    Guid? SubcategoryId,
    string? SubcategoryName,
    // A matching Income transaction becomes a Refund. Ignored for other types.
    bool MarkAsRefund = false
);

public sealed record CreateCategoryRuleRequest(
    string Name,
    RuleMatchField MatchField,
    RuleMatchType MatchType,
    string Pattern,
    Guid CategoryId,
    Guid? SubcategoryId = null,
    TransactionType? TransactionTypeFilter = null,
    decimal? MinAmount = null,
    decimal? MaxAmount = null,
    bool IsEnabled = true,
    int? Priority = null,
    bool MarkAsRefund = false
);

public sealed record UpdateCategoryRuleRequest(
    Guid Id,
    string Name,
    RuleMatchField MatchField,
    RuleMatchType MatchType,
    string Pattern,
    Guid CategoryId,
    Guid? SubcategoryId = null,
    TransactionType? TransactionTypeFilter = null,
    decimal? MinAmount = null,
    decimal? MaxAmount = null,
    bool IsEnabled = true,
    bool MarkAsRefund = false
);

public sealed record RuleMatchCandidate(
    string? Description,
    string? Recipient,
    string? Notes,
    TransactionType Type,
    decimal Amount
);

public sealed record RuleMatchResult(
    Guid RuleId,
    string RuleName,
    int Priority,
    Guid CategoryId,
    string CategoryName,
    Guid? SubcategoryId,
    string? SubcategoryName,
    bool MarkAsRefund = false
)
{
    /// <summary>
    /// The type the transaction gets: Income becomes Refund when the rule marks refunds; any other type is kept
    /// (an outflow never becomes a refund).
    /// </summary>
    public TransactionType ResolveType(TransactionType currentType) =>
        MarkAsRefund && currentType == TransactionType.Income ? TransactionType.Refund : currentType;
}
