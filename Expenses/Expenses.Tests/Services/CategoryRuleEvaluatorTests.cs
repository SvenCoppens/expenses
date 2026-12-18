using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Rules;
using FluentAssertions;

namespace Expenses.Tests.Services;

public class CategoryRuleEvaluatorTests
{
    private const string Nbsp = "\u00A0";

    private static CategoryRuleDto CreateRule(
        string pattern,
        RuleMatchType matchType = RuleMatchType.Contains,
        RuleMatchField matchField = RuleMatchField.Description) =>
        CreateRule([new RuleCondition(matchField, matchType, pattern)]);

    private static CategoryRuleDto CreateRule(IReadOnlyList<RuleCondition> conditions) =>
        new(
            Id: Guid.NewGuid(),
            Name: "Test rule",
            Priority: 1,
            IsEnabled: true,
            Conditions: conditions,
            TransactionTypeFilter: null,
            MinAmount: null,
            MaxAmount: null,
            CategoryId: Guid.NewGuid(),
            CategoryName: "Food",
            SubcategoryId: null,
            SubcategoryName: null);

    private static RuleMatchCandidate CreateCandidate(string? description, string? notes = null) =>
        new(description, Recipient: null, notes, TransactionType.Expense, 33.90m);

    [Theory]
    [InlineData("2026-12-04 09:56:52 - Bcmc - KREME  MERELBEKE - Be")]          // double space
    [InlineData("2026-12-04 09:56:52 - Bcmc - KREME      MERELBEKE - Be")]      // padded field
    [InlineData("2026-12-04 09:56:52 - Bcmc - KREME" + Nbsp + "MERELBEKE - Be")] // non-breaking space
    [InlineData("2026-12-04 09:56:52 - Bcmc - KREME\tMERELBEKE - Be")]          // tab
    public void IsMatch_Contains_IgnoresWhitespaceDifferencesInTransactionText(string description)
    {
        // Arrange
        var rule = CreateRule("KREME MERELBEKE");

        // Act
        var isMatch = CategoryRuleEvaluator.IsMatch(rule, CreateCandidate(description));

        // Assert
        isMatch.Should().BeTrue();
    }

    [Fact]
    public void IsMatch_Contains_IgnoresWhitespaceDifferencesInPattern()
    {
        // Arrange
        var rule = CreateRule("  kreme   merelbeke ");

        // Act
        var isMatch = CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Bcmc - KREME MERELBEKE - Be"));

        // Assert
        isMatch.Should().BeTrue();
    }

    [Theory]
    [InlineData(RuleMatchType.Equals, "KREME MERELBEKE", "KREME" + Nbsp + Nbsp + "MERELBEKE")]
    [InlineData(RuleMatchType.StartsWith, "Kaartbetaling KREME", "  Kaartbetaling   KREME   MERELBEKE")]
    public void IsMatch_EqualsAndStartsWith_IgnoreWhitespaceDifferences(RuleMatchType matchType, string pattern, string description)
    {
        // Arrange
        var rule = CreateRule(pattern, matchType);

        // Act
        var isMatch = CategoryRuleEvaluator.IsMatch(rule, CreateCandidate(description));

        // Assert
        isMatch.Should().BeTrue();
    }

    [Fact]
    public void IsMatch_NotesField_IgnoresWhitespaceDifferences()
    {
        // Arrange
        var rule = CreateRule("KREME MERELBEKE", matchField: RuleMatchField.Notes);

        // Act
        var isMatch = CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Other", notes: "Kaartbetaling 2026-12-04 - KREME   MERELBEKE"));

        // Assert
        isMatch.Should().BeTrue();
    }

    [Theory]
    [InlineData(@"KREME\s+MERELBEKE")]
    [InlineData("KREME MERELBEKE")]
    public void IsMatch_Regex_MatchesPaddedText(string pattern)
    {
        // Arrange
        var rule = CreateRule(pattern, RuleMatchType.Regex);

        // Act
        var isMatch = CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Bcmc - KREME" + Nbsp + "   MERELBEKE - Be"));

        // Assert
        isMatch.Should().BeTrue();
    }

    [Fact]
    public void IsMatch_Contains_DoesNotMatchWordsJoinedWithoutSpace()
    {
        // Arrange: collapsing whitespace must not remove it entirely
        var rule = CreateRule("KREME MERELBEKE");

        // Act
        var isMatch = CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("KREMEMERELBEKE"));

        // Assert
        isMatch.Should().BeFalse();
    }

    [Theory]
    [InlineData("  a  b  ", "a b")]
    [InlineData("a\u00A0\u202F\tb", "a b")]
    [InlineData("a\r\nb", "a b")]
    [InlineData("   ", "")]
    [InlineData("abc", "abc")]
    public void NormalizeWhitespace_CollapsesAndTrims(string input, string expected)
    {
        CategoryRuleEvaluator.NormalizeWhitespace(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(TransactionType.Income, TransactionType.Refund)]
    [InlineData(TransactionType.Expense, TransactionType.Expense)]
    [InlineData(TransactionType.Transfer, TransactionType.Transfer)]
    [InlineData(TransactionType.Refund, TransactionType.Refund)]
    public void Evaluate_MarkAsRefundRule_TurnsOnlyIncomeIntoRefund(TransactionType type, TransactionType expected)
    {
        // Arrange
        var rule = CreateRule("TIKKIE") with { MarkAsRefund = true };
        var candidate = new RuleMatchCandidate("Tikkie Jan dinner", Recipient: null, Notes: null, type, 25m);

        // Act
        var match = CategoryRuleEvaluator.Evaluate([rule], candidate);

        // Assert
        match.Should().NotBeNull();
        match!.MarkAsRefund.Should().BeTrue();
        match.ResolveType(type).Should().Be(expected);
    }

    [Fact]
    public void Evaluate_RuleWithoutMarkAsRefund_KeepsIncome()
    {
        var match = CategoryRuleEvaluator.Evaluate(
            [CreateRule("TIKKIE")],
            new RuleMatchCandidate("Tikkie Jan dinner", Recipient: null, Notes: null, TransactionType.Income, 25m));

        match!.ResolveType(TransactionType.Income).Should().Be(TransactionType.Income);
    }

    private static readonly RuleCondition IncludeBcmc = new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc");
    private static readonly RuleCondition IncludeBancontact = new(RuleMatchField.Description, RuleMatchType.StartsWith, "Bancontact");
    private static readonly RuleCondition ExcludeRefundNote = new(RuleMatchField.Notes, RuleMatchType.Contains, "terugbetaling", IsExclude: true);

    [Theory]
    [InlineData("Bcmc - KREME MERELBEKE")]
    [InlineData("Bancontact KREME MERELBEKE")]
    public void IsMatch_AnyIncludeConditionMatches_Matches(string description)
    {
        var rule = CreateRule([IncludeBcmc, IncludeBancontact]);

        CategoryRuleEvaluator.IsMatch(rule, CreateCandidate(description)).Should().BeTrue();
    }

    [Fact]
    public void IsMatch_NoIncludeConditionMatches_DoesNotMatch()
    {
        var rule = CreateRule([IncludeBcmc, IncludeBancontact]);

        CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Maestro KREME MERELBEKE")).Should().BeFalse();
    }

    [Fact]
    public void IsMatch_ExcludeConditionMatches_DoesNotMatch()
    {
        var rule = CreateRule([IncludeBcmc, ExcludeRefundNote]);

        CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Bcmc KREME", notes: "Terugbetaling kassa")).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Kaartbetaling")]
    public void IsMatch_ExcludeConditionDoesNotMatch_OrFieldEmpty_StillMatches(string? notes)
    {
        var rule = CreateRule([IncludeBcmc, ExcludeRefundNote]);

        CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Bcmc KREME", notes)).Should().BeTrue();
    }

    [Fact]
    public void IsMatch_OnlyExcludeConditions_NeverMatches()
    {
        var rule = CreateRule([ExcludeRefundNote]);

        CategoryRuleEvaluator.IsMatch(rule, CreateCandidate("Anything")).Should().BeFalse();
    }

    [Fact]
    public void IsMatch_MixedFieldsAndMatchTypes_RegexIncludeWithContainsExclude()
    {
        // Arrange: Recipient equals "Spotify AB" or Description matches a regex, but never when Description contains "family"
        var rule = CreateRule(
        [
            new RuleCondition(RuleMatchField.Recipient, RuleMatchType.Equals, "Spotify AB"),
            new RuleCondition(RuleMatchField.Description, RuleMatchType.Regex, @"^SPOTIFY\s+P\d+"),
            new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "family", IsExclude: true)
        ]);

        // Act + Assert
        CategoryRuleEvaluator.IsMatch(rule, new RuleMatchCandidate("Card payment", "Spotify AB", null, TransactionType.Expense, 10.99m))
            .Should().BeTrue();
        CategoryRuleEvaluator.IsMatch(rule, new RuleMatchCandidate("SPOTIFY P1234", null, null, TransactionType.Expense, 10.99m))
            .Should().BeTrue();
        CategoryRuleEvaluator.IsMatch(rule, new RuleMatchCandidate("SPOTIFY P1234 Family", null, null, TransactionType.Expense, 17.99m))
            .Should().BeFalse();
    }

    [Fact]
    public void IsMatch_RuleLevelFiltersStillApply()
    {
        var rule = CreateRule([IncludeBcmc, IncludeBancontact]) with { TransactionTypeFilter = TransactionType.Expense, MaxAmount = 20m };

        CategoryRuleEvaluator.IsMatch(rule, new RuleMatchCandidate("Bcmc KREME", null, null, TransactionType.Expense, 12m)).Should().BeTrue();
        CategoryRuleEvaluator.IsMatch(rule, new RuleMatchCandidate("Bcmc KREME", null, null, TransactionType.Income, 12m)).Should().BeFalse();
        CategoryRuleEvaluator.IsMatch(rule, new RuleMatchCandidate("Bancontact KREME", null, null, TransactionType.Expense, 25m)).Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ReportsTheFirstIncludeConditionThatMatched()
    {
        var rule = CreateRule([ExcludeRefundNote, IncludeBcmc, IncludeBancontact]);

        var match = CategoryRuleEvaluator.Evaluate([rule], CreateCandidate("Bancontact KREME"));

        match.Should().NotBeNull();
        match!.MatchedCondition.Should().Be(IncludeBancontact);
    }

    [Fact]
    public void Evaluate_ExcludedByHigherPriorityRule_FallsThroughToNextRule()
    {
        // Arrange
        var kreme = CreateRule([IncludeBcmc, ExcludeRefundNote]) with { Name = "Kreme", Priority = 1 };
        var anyBcmc = CreateRule([IncludeBcmc]) with { Name = "Any Bcmc", Priority = 2 };

        // Act
        var match = CategoryRuleEvaluator.Evaluate([kreme, anyBcmc], CreateCandidate("Bcmc KREME", notes: "terugbetaling"));

        // Assert
        match!.RuleName.Should().Be("Any Bcmc");
    }
}
