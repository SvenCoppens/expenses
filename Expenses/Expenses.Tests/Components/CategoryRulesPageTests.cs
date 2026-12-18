using Bunit;
using Expenses.Common;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

public sealed class CategoryRulesPageTests : BunitTestContext
{
    private static readonly CategoryDto Food = new(Guid.NewGuid(), "Food", null, null, null, 1, []);

    private static CategoryRuleDto Rule(string name, params RuleCondition[] conditions) =>
        new(Guid.NewGuid(), name, 1, true, conditions, null, null, null, Food.Id, Food.Name, null, null);

    private void Setup(params CategoryRuleDto[] rules)
    {
        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([Food]));
        MockCategoryRuleService.GetRulesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryRuleDto>>.Success(rules));
        MockCategoryRuleService.CreateRuleAsync(DefaultUserId, Arg.Any<CreateCategoryRuleRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryRuleDto>.Success(Rule("created", new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "x"))));
    }

    private static void ClickButton(IRenderedComponent<CategoryRules> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Contains(text)).Click();

    [Fact]
    public void RulesTable_GroupsConditionsAndShowsExcludes()
    {
        // Arrange
        Setup(Rule("Kreme",
            new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bancontact"),
            new RuleCondition(RuleMatchField.Notes, RuleMatchType.Contains, "terugbetaling", IsExclude: true)));

        // Act
        var cut = RenderComponent<CategoryRules>();

        // Assert
        var cell = cut.Find("[data-testid='rule-conditions']");
        cell.TextContent.Should().MatchRegex(@"Description\s*contains\s*Bcmc\s*or\s*Bancontact");
        cell.QuerySelectorAll(".badge").Count(b => b.TextContent == "Description").Should().Be(1, "same field and match type are grouped");
        var excludes = cut.Find("[data-testid='rule-exclude-conditions']");
        excludes.TextContent.Should().MatchRegex(@"except\s*Notes\s*contains\s*terugbetaling");
    }

    [Fact]
    public void RulesTable_RuleWithoutExcludes_HasNoExceptPart()
    {
        Setup(Rule("Colruyt", new RuleCondition(RuleMatchField.Recipient, RuleMatchType.Equals, "Colruyt")));

        var cut = RenderComponent<CategoryRules>();

        cut.FindAll("[data-testid='rule-exclude-conditions']").Should().BeEmpty();
    }

    [Fact]
    public void AddRule_WithIncludeAndExcludeConditions_SendsAllConditionsInOrder()
    {
        // Arrange
        Setup();
        var cut = RenderComponent<CategoryRules>();
        ClickButton(cut, "Add Rule");
        cut.FindAll("[data-testid='rule-condition-row']").Should().HaveCount(1, "a new rule starts with one include row");

        // Act
        cut.Find("[data-testid='rule-condition-pattern']").Change("Bcmc");
        cut.Find("[data-testid='rule-condition-add']").Click();
        cut.FindAll("[data-testid='rule-condition-pattern']")[1].Change("Bancontact");
        cut.Find("[data-testid='rule-condition-add']").Click();
        cut.FindAll("[data-testid='rule-condition-kind']")[2].Change("exclude");
        cut.FindAll("[data-testid='rule-condition-pattern']")[2].Change("terugbetaling");
        ClickButton(cut, "Create Rule");

        // Assert
        MockCategoryRuleService.Received(1).CreateRuleAsync(
            DefaultUserId,
            Arg.Is<CreateCategoryRuleRequest>(r =>
                r.Conditions.Count == 3 &&
                r.Conditions[0] == new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc", false) &&
                r.Conditions[1] == new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bancontact", false) &&
                r.Conditions[2] == new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "terugbetaling", true)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AddRule_OnlyExcludeConditions_ShowsErrorAndDoesNotSave()
    {
        // Arrange
        Setup();
        var cut = RenderComponent<CategoryRules>();
        ClickButton(cut, "Add Rule");

        // Act
        cut.Find("[data-testid='rule-condition-kind']").Change("exclude");
        cut.Find("[data-testid='rule-condition-pattern']").Change("refund");
        ClickButton(cut, "Create Rule");

        // Assert
        cut.Find(".modal-body .alert-danger").TextContent.Should().Contain("Include");
        MockCategoryRuleService.DidNotReceive().CreateRuleAsync(
            Arg.Any<string>(), Arg.Any<CreateCategoryRuleRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ConditionRows_RemoveIsDisabledForTheLastRow_AndRemovesARow()
    {
        // Arrange
        Setup();
        var cut = RenderComponent<CategoryRules>();
        ClickButton(cut, "Add Rule");
        cut.Find("[data-testid='rule-condition-remove']").HasAttribute("disabled").Should().BeTrue();

        // Act
        cut.Find("[data-testid='rule-condition-pattern']").Change("Bcmc");
        cut.Find("[data-testid='rule-condition-add']").Click();
        cut.FindAll("[data-testid='rule-condition-pattern']")[1].Change("Bancontact");
        cut.FindAll("[data-testid='rule-condition-remove']")[0].Click();

        // Assert
        var patterns = cut.FindAll("[data-testid='rule-condition-pattern']");
        patterns.Should().ContainSingle();
        patterns[0].GetAttribute("value").Should().Be("Bancontact");
    }

    [Fact]
    public void EditRule_LoadsAllConditions_AndSavesThemUnchanged()
    {
        // Arrange
        RuleCondition[] conditions =
        [
            new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new(RuleMatchField.Notes, RuleMatchType.Regex, "terug.*", IsExclude: true)
        ];
        var rule = Rule("Kreme", conditions);
        Setup(rule);
        MockCategoryRuleService.UpdateRuleAsync(DefaultUserId, Arg.Any<UpdateCategoryRuleRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryRuleDto>.Success(rule));
        var cut = RenderComponent<CategoryRules>();

        // Act
        ClickButton(cut, "Edit");
        var patterns = cut.FindAll("[data-testid='rule-condition-pattern']").Select(p => p.GetAttribute("value")).ToList();
        ClickButton(cut, "Save Changes");

        // Assert
        patterns.Should().Equal("Bcmc", "terug.*");
        MockCategoryRuleService.Received(1).UpdateRuleAsync(
            DefaultUserId,
            Arg.Is<UpdateCategoryRuleRequest>(r => r.Id == rule.Id && r.Conditions.SequenceEqual(conditions)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Playground_ShowsTheConditionThatMatched()
    {
        // Arrange
        Setup(Rule("Kreme",
            new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new RuleCondition(RuleMatchField.Description, RuleMatchType.StartsWith, "Bancontact")));
        var cut = RenderComponent<CategoryRules>();

        // Act
        cut.Find("input[placeholder='e.g. COLRUYT HALLE']").Change("Bancontact KREME");
        ClickButton(cut, "Test");

        // Assert
        cut.Find("[data-testid='rule-test-matched-condition']").TextContent
            .Should().MatchRegex(@"Description\s*starts with\s*Bancontact");
    }
}
