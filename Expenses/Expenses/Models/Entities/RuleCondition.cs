using Expenses.Models.Enums;

namespace Expenses.Models.Entities;

/// <summary>
/// One condition of a category rule. A rule matches when at least one include condition matches and no
/// exclude condition matches. Stored as part of the rule's JSON <c>Conditions</c> column.
/// </summary>
public sealed record RuleCondition(
    RuleMatchField Field,
    RuleMatchType MatchType,
    string Pattern,
    bool IsExclude = false);
