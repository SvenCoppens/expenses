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
    string? SubcategoryName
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
    int? Priority = null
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
    bool IsEnabled = true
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
    string? SubcategoryName
);
