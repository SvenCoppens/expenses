using System.Text;
using System.Text.RegularExpressions;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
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
            var matchedCondition = FindMatchingCondition(rule, candidate);
            if (matchedCondition is not null)
            {
                return new RuleMatchResult(
                    rule.Id,
                    rule.Name,
                    rule.Priority,
                    rule.CategoryId,
                    rule.CategoryName,
                    rule.SubcategoryId,
                    rule.SubcategoryName,
                    rule.MarkAsRefund,
                    matchedCondition);
            }
        }

        return null;
    }

    public static bool IsMatch(CategoryRuleDto rule, RuleMatchCandidate candidate) =>
        FindMatchingCondition(rule, candidate) is not null;

    /// <summary>
    /// Returns the first include condition that matches, provided the rule-level filters hold and no exclude
    /// condition matches; otherwise null.
    /// </summary>
    private static RuleCondition? FindMatchingCondition(CategoryRuleDto rule, RuleMatchCandidate candidate)
    {
        if (!rule.IsEnabled || rule.Conditions is null || rule.Conditions.Count == 0)
        {
            return null;
        }

        if (rule.TransactionTypeFilter.HasValue && rule.TransactionTypeFilter.Value != candidate.Type)
        {
            return null;
        }

        if (rule.MinAmount.HasValue && candidate.Amount < rule.MinAmount.Value)
        {
            return null;
        }

        if (rule.MaxAmount.HasValue && candidate.Amount > rule.MaxAmount.Value)
        {
            return null;
        }

        RuleCondition? matchedInclude = null;
        foreach (var condition in rule.Conditions)
        {
            if (!condition.IsExclude && matchedInclude is null && MatchCondition(condition, candidate))
            {
                matchedInclude = condition;
            }
        }

        if (matchedInclude is null)
        {
            return null;
        }

        foreach (var condition in rule.Conditions)
        {
            if (condition.IsExclude && MatchCondition(condition, candidate))
            {
                return null;
            }
        }

        return matchedInclude;
    }

    private static bool MatchCondition(RuleCondition condition, RuleMatchCandidate candidate)
    {
        if (string.IsNullOrWhiteSpace(condition.Pattern))
        {
            return false;
        }

        return condition.Field switch
        {
            RuleMatchField.Description => MatchText(candidate.Description, condition.Pattern, condition.MatchType),
            RuleMatchField.Recipient => MatchText(candidate.Recipient, condition.Pattern, condition.MatchType),
            RuleMatchField.Notes => MatchText(candidate.Notes, condition.Pattern, condition.MatchType),
            RuleMatchField.AnyText =>
                MatchText(candidate.Description, condition.Pattern, condition.MatchType) ||
                MatchText(candidate.Recipient, condition.Pattern, condition.MatchType) ||
                MatchText(candidate.Notes, condition.Pattern, condition.MatchType),
            _ => false
        };
    }

    private static bool MatchText(string? input, string pattern, RuleMatchType matchType)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        // Bank exports often pad fields with repeated or non-breaking spaces ("KREME   MERELBEKE"),
        // which the UI renders as a single space. Collapse all whitespace so rules match what the user sees.
        var normalizedInput = NormalizeWhitespace(input);

        return matchType switch
        {
            RuleMatchType.Contains => normalizedInput.Contains(NormalizeWhitespace(pattern), StringComparison.OrdinalIgnoreCase),
            RuleMatchType.Equals => string.Equals(normalizedInput, NormalizeWhitespace(pattern), StringComparison.OrdinalIgnoreCase),
            RuleMatchType.StartsWith => normalizedInput.StartsWith(NormalizeWhitespace(pattern), StringComparison.OrdinalIgnoreCase),
            // The regex pattern is left untouched so constructs like \s+ or literal spacing keep their meaning.
            RuleMatchType.Regex => TryRegexMatch(normalizedInput, pattern.Trim()),
            _ => false
        };
    }

    /// <summary>
    /// Trims the text and replaces every run of whitespace (spaces, tabs, line breaks, non-breaking and other
    /// Unicode spaces) with a single regular space.
    /// </summary>
    internal static string NormalizeWhitespace(string value)
    {
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;

        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        return builder.ToString();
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
