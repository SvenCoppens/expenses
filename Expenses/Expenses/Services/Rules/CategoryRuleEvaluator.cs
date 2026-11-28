using System.Text.RegularExpressions;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Rules;

public static class CategoryRuleEvaluator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static RuleMatchResult? Evaluate(
        IEnumerable<CategoryRuleDto> rules,
        RuleMatchCandidate candidate)
    {
        foreach (var rule in rules.Where(r => r.IsEnabled).OrderBy(r => r.Priority))
        {
            if (IsMatch(rule, candidate))
            {
                return new RuleMatchResult(
                    rule.Id,
                    rule.Name,
                    rule.Priority,
                    rule.CategoryId,
                    rule.CategoryName,
                    rule.SubcategoryId,
                    rule.SubcategoryName);
            }
        }

        return null;
    }

    public static bool IsMatch(CategoryRuleDto rule, RuleMatchCandidate candidate)
    {
        if (!rule.IsEnabled || string.IsNullOrWhiteSpace(rule.Pattern))
        {
            return false;
        }

        if (rule.TransactionTypeFilter.HasValue && rule.TransactionTypeFilter.Value != candidate.Type)
        {
            return false;
        }

        if (rule.MinAmount.HasValue && candidate.Amount < rule.MinAmount.Value)
        {
            return false;
        }

        if (rule.MaxAmount.HasValue && candidate.Amount > rule.MaxAmount.Value)
        {
            return false;
        }

        return rule.MatchField switch
        {
            RuleMatchField.Description => MatchText(candidate.Description, rule.Pattern, rule.MatchType),
            RuleMatchField.Recipient => MatchText(candidate.Recipient, rule.Pattern, rule.MatchType),
            RuleMatchField.Notes => MatchText(candidate.Notes, rule.Pattern, rule.MatchType),
            RuleMatchField.AnyText =>
                MatchText(candidate.Description, rule.Pattern, rule.MatchType) ||
                MatchText(candidate.Recipient, rule.Pattern, rule.MatchType) ||
                MatchText(candidate.Notes, rule.Pattern, rule.MatchType),
            _ => false
        };
    }

    private static bool MatchText(string? input, string pattern, RuleMatchType matchType)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmedInput = input.Trim();
        var trimmedPattern = pattern.Trim();

        return matchType switch
        {
            RuleMatchType.Contains => trimmedInput.Contains(trimmedPattern, StringComparison.OrdinalIgnoreCase),
            RuleMatchType.Equals => string.Equals(trimmedInput, trimmedPattern, StringComparison.OrdinalIgnoreCase),
            RuleMatchType.StartsWith => trimmedInput.StartsWith(trimmedPattern, StringComparison.OrdinalIgnoreCase),
            RuleMatchType.Regex => TryRegexMatch(trimmedInput, trimmedPattern),
            _ => false
        };
    }

    private static bool TryRegexMatch(string input, string pattern)
    {
        try
        {
            return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
