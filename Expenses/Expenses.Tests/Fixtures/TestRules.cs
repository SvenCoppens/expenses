using Expenses.Models.Entities;
using Expenses.Models.Enums;

namespace Expenses.Tests.Fixtures;

/// <summary>Builds rule condition lists for tests.</summary>
public static class TestRules
{
    /// <summary>One include condition: the shape every rule had before rules got several conditions.</summary>
    public static List<RuleCondition> Include(RuleMatchField field, RuleMatchType matchType, string pattern) =>
        [new RuleCondition(field, matchType, pattern)];

    /// <summary>One "Description contains" include condition.</summary>
    public static List<RuleCondition> Include(string pattern) =>
        Include(RuleMatchField.Description, RuleMatchType.Contains, pattern);
}
