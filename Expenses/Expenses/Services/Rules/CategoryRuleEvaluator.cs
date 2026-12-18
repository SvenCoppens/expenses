using System.Text;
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
                    rule.SubcategoryName,
                    rule.MarkAsRefund);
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
