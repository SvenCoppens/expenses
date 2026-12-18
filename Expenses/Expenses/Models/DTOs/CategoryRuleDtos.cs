using Expenses.Models.Entities;
using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record CategoryRuleDto(
    Guid Id,
    string Name,
    int Priority,
    bool IsEnabled,
    // Include conditions (any must match) and exclude conditions (none may match).
    IReadOnlyList<RuleCondition> Conditions,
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
    IReadOnlyList<RuleCondition> Conditions,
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
    IReadOnlyList<RuleCondition> Conditions,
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
    bool MarkAsRefund = false,
    // The include condition that matched (the first one, in the rule's order); null when not reported.
    RuleCondition? MatchedCondition = null
)
{
    /// <summary>
    /// The type the transaction gets: Income becomes Refund when the rule marks refunds; any other type is kept
    /// (an outflow never becomes a refund).
    /// </summary>
    public TransactionType ResolveType(TransactionType currentType) =>
        MarkAsRefund && currentType == TransactionType.Income ? TransactionType.Refund : currentType;
}
