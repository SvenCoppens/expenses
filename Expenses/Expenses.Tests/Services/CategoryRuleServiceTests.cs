using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Rules;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class CategoryRuleServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public CategoryRuleServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private CategoryRuleService CreateService() =>
        new(_fixture.Factory, NullLogger<CategoryRuleService>.Instance);

    [Fact]
    public async Task CreateRuleAsync_MarkAsRefundWithExpenseFilter_IsRejected()
    {
        var userId = "rule-refund-invalid-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.Add(food);
            await ctx.SaveChangesAsync();
        }

        var result = await CreateService().CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Tikkie", TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "TIKKIE"), food.Id,
            TransactionTypeFilter: TransactionType.Expense, MarkAsRefund: true));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_REFUND_RULE");
    }

    [Fact]
    public async Task ApplyRulesToExistingTransactionsAsync_MarkAsRefundRule_TurnsIncomeIntoCategorizedRefund()
    {
        // Arrange
        var userId = "rule-refund-apply-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.Add(food);
            ctx.Transactions.AddRange(
                new Transaction
                {
                    UserId = userId, Date = new DateOnly(2026, 11, 20), Amount = 25m,
                    Description = "TIKKIE Jan dinner", Type = TransactionType.Income
                },
                new Transaction
                {
                    UserId = userId, Date = new DateOnly(2026, 11, 21), Amount = 80m,
                    Description = "TIKKIE payment to Jan", Type = TransactionType.Expense
                });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var rule = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Tikkie", TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "TIKKIE"), food.Id, MarkAsRefund: true));
        rule.IsSuccess.Should().BeTrue();
        rule.Value!.MarkAsRefund.Should().BeTrue();

        // Act
        var applyResult = await service.ApplyRulesToExistingTransactionsAsync(userId);

        // Assert
        applyResult.IsSuccess.Should().BeTrue();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var txs = await ctx.Transactions.Where(t => t.UserId == userId).OrderBy(t => t.Date).ToListAsync();
            txs[0].Type.Should().Be(TransactionType.Refund);
            txs[0].CategoryId.Should().Be(food.Id);
            txs[1].Type.Should().Be(TransactionType.Expense, "outgoing payments are never changed");
            txs[1].CategoryId.Should().Be(food.Id);
        }
    }

    [Fact]
    public async Task CreateAndMoveRules_MaintainsPriorityOrder_AndEvaluatesHighestImportanceFirst()
    {
        // Arrange
        var userId = "rule-user-" + Guid.NewGuid();
        var foodCat = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        var groceriesSub = new Category { UserId = userId, Name = "Groceries", ParentCategoryId = foodCat.Id, DisplayOrder = 1 };
        var transportCat = new Category { UserId = userId, Name = "Transport", DisplayOrder = 2 };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.AddRange(foodCat, groceriesSub, transportCat);
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();

        var r1 = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Generic Bancontact",
            TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "BCMC"),
            transportCat.Id));

        var r2 = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Colruyt Groceries",
            TestRules.Include(RuleMatchField.Recipient, RuleMatchType.Contains, "Colruyt"),
            foodCat.Id,
            groceriesSub.Id));

        r1.IsSuccess.Should().BeTrue();
        r2.IsSuccess.Should().BeTrue();
        r1.Value!.Priority.Should().Be(1);
        r2.Value!.Priority.Should().Be(2);

        // Act: Move Colruyt rule up to #1 importance
        var moveResult = await service.MoveRuleAsync(userId, r2.Value.Id, moveUp: true);
        moveResult.IsSuccess.Should().BeTrue();

        var rulesResult = await service.GetRulesAsync(userId);
        rulesResult.IsSuccess.Should().BeTrue();
        var rules = rulesResult.Value!;
        rules[0].Id.Should().Be(r2.Value.Id);
        rules[0].Priority.Should().Be(1);
        rules[1].Id.Should().Be(r1.Value.Id);
        rules[1].Priority.Should().Be(2);

        // Evaluate candidate matching both rules -> Colruyt (#1) must win
        var match = CategoryRuleEvaluator.Evaluate(
            rules,
            new RuleMatchCandidate("BCMC payment", "Colruyt Group", null, TransactionType.Expense, 42.50m));

        match.Should().NotBeNull();
        match!.RuleName.Should().Be("Colruyt Groceries");
        match.CategoryName.Should().Be("Food");
        match.SubcategoryName.Should().Be("Groceries");
    }

    [Fact]
    public async Task ApplyRulesToExistingTransactionsAsync_UpdatesUncategorizedOnly_EvenCategoryNamedCashIsLeftAlone()
    {
        // Arrange
        var userId = "rule-apply-" + Guid.NewGuid();
        var cashCat = new Category { UserId = userId, Name = "CASH", DisplayOrder = 1 };
        var foodCat = new Category { UserId = userId, Name = "Food", DisplayOrder = 2 };
        var salaryCat = new Category { UserId = userId, Name = "Salary", DisplayOrder = 3 };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.AddRange(cashCat, foodCat, salaryCat);
            ctx.Transactions.AddRange(
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 20),
                    Amount = 50m,
                    Description = "DELHAIZE BRUSSELS",
                    Type = TransactionType.Expense,
                    CategoryId = cashCat.Id
                },
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 21),
                    Amount = 2500m,
                    Description = "Monthly Salary",
                    Type = TransactionType.Income,
                    CategoryId = null
                },
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 22),
                    Amount = 15m,
                    Description = "DELHAIZE SNACK",
                    Type = TransactionType.Expense,
                    CategoryId = salaryCat.Id // Already assigned to non-CASH category -> must NOT be overwritten
                });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Delhaize",
            TestRules.Include(RuleMatchField.Description, RuleMatchType.StartsWith, "DELHAIZE"),
            foodCat.Id));

        await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Salary",
            TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "Salary"),
            salaryCat.Id,
            TransactionTypeFilter: TransactionType.Income));

        // Act
        var applyResult = await service.ApplyRulesToExistingTransactionsAsync(userId);

        // Assert
        applyResult.IsSuccess.Should().BeTrue();
        applyResult.Value.Should().Be(1);

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var txs = await ctx.Transactions
                .Where(t => t.UserId == userId)
                .OrderBy(t => t.Date)
                .ToListAsync();

            txs[0].CategoryId.Should().Be(cashCat.Id, "a category called CASH is no longer treated as uncategorized");
            txs[1].CategoryId.Should().Be(salaryCat.Id);
            txs[2].CategoryId.Should().Be(salaryCat.Id);
        }
    }

    [Fact]
    public async Task CreateRuleAsync_RejectsSubcategoryAsParentCategory()
    {
        // Arrange
        var userId = "rule-sub-parent-" + Guid.NewGuid();
        var foodCat = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        var groceriesSub = new Category { UserId = userId, Name = "Groceries", ParentCategoryId = foodCat.Id, DisplayOrder = 1 };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.AddRange(foodCat, groceriesSub);
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();

        // Act
        var result = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Invalid Parent",
            TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "COLRUYT"),
            groceriesSub.Id));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("NOT_A_MAIN_CATEGORY");
    }

    public static TheoryData<List<RuleCondition>, string> InvalidConditionSets => new()
    {
        { [], "NO_INCLUDE_CONDITION" },
        { [new RuleCondition(RuleMatchField.Notes, RuleMatchType.Contains, "refund", IsExclude: true)], "NO_INCLUDE_CONDITION" },
        { Enumerable.Range(1, 21).Select(i => new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, $"P{i}")).ToList(), "TOO_MANY_CONDITIONS" },
        { [new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"), new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "  ")], "INVALID_PATTERN" },
        { [new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, new string('x', 501))], "PATTERN_TOO_LONG" },
        { [new RuleCondition((RuleMatchField)99, RuleMatchType.Contains, "Bcmc")], "INVALID_CONDITION" }
    };

    [Theory]
    [MemberData(nameof(InvalidConditionSets))]
    public void ValidateRuleInput_InvalidConditions_ReturnsErrorCode(List<RuleCondition> conditions, string expectedCode)
    {
        // Act
        var error = CategoryRuleService.ValidateRuleInput("Rule", conditions, null, null);

        // Assert
        error.Should().NotBeNull();
        error!.Value.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void ValidateRuleInput_InvalidRegex_NamesTheConditionPosition()
    {
        // Arrange
        List<RuleCondition> conditions =
        [
            new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new(RuleMatchField.Description, RuleMatchType.Regex, "([unclosed")
        ];

        // Act
        var error = CategoryRuleService.ValidateRuleInput("Rule", conditions, null, null);

        // Assert
        error.Should().NotBeNull();
        error!.Value.Code.Should().Be("INVALID_REGEX");
        error.Value.Message.Should().StartWith("Condition 2");
    }

    [Fact]
    public void ValidateRuleInput_IncludeAndExcludeConditions_IsValid()
    {
        List<RuleCondition> conditions =
        [
            new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new(RuleMatchField.Description, RuleMatchType.Regex, "^BANCONTACT"),
            new(RuleMatchField.Notes, RuleMatchType.Contains, "terugbetaling", IsExclude: true)
        ];

        CategoryRuleService.ValidateRuleInput("Rule", conditions, null, null).Should().BeNull();
    }

    [Fact]
    public async Task CreateRuleAsync_SeveralConditions_StoresThemInOrderWithTrimmedPatterns_AndNamesRuleAfterFirstInclude()
    {
        // Arrange
        var userId = "rule-conditions-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.Add(food);
            await ctx.SaveChangesAsync();
        }

        List<RuleCondition> conditions =
        [
            new(RuleMatchField.Notes, RuleMatchType.Contains, "  terugbetaling ", IsExclude: true),
            new(RuleMatchField.Description, RuleMatchType.Contains, "  Bcmc "),
            new(RuleMatchField.Recipient, RuleMatchType.Equals, "Bancontact")
        ];

        // Act
        var result = await CreateService().CreateRuleAsync(userId, new CreateCategoryRuleRequest("  ", conditions, food.Id));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("Bcmc");

        var stored = (await CreateService().GetRulesAsync(userId)).Value!.Single();
        stored.Conditions.Should().Equal(
            new RuleCondition(RuleMatchField.Notes, RuleMatchType.Contains, "terugbetaling", IsExclude: true),
            new RuleCondition(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new RuleCondition(RuleMatchField.Recipient, RuleMatchType.Equals, "Bancontact"));
    }

    [Fact]
    public async Task UpdateRuleAsync_ReplacesConditions()
    {
        // Arrange
        var userId = "rule-update-conditions-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.Add(food);
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var created = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest("Kreme", TestRules.Include("Bcmc"), food.Id));

        // Act
        var updated = await service.UpdateRuleAsync(userId, new UpdateCategoryRuleRequest(
            created.Value!.Id,
            "Kreme",
            [new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"), new(RuleMatchField.Description, RuleMatchType.Contains, "Bancontact")],
            food.Id));

        // Assert
        updated.IsSuccess.Should().BeTrue();
        var stored = (await service.GetRulesAsync(userId)).Value!.Single();
        stored.Conditions.Select(c => c.Pattern).Should().Equal("Bcmc", "Bancontact");
    }

    [Fact]
    public async Task ApplyRulesToExistingTransactionsAsync_ExcludeCondition_LeavesExcludedTransactionUncategorized()
    {
        // Arrange
        var userId = "rule-apply-exclude-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.Add(food);
            ctx.Transactions.AddRange(
                new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 1), Amount = 12m, Description = "Bcmc KREME", Type = TransactionType.Expense },
                new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 2), Amount = 9m, Description = "Bancontact KREME", Type = TransactionType.Expense },
                new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 3), Amount = 5m, Description = "Bcmc KREME", Notes = "terugbetaling", Type = TransactionType.Expense });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Kreme",
            [
                new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
                new(RuleMatchField.Description, RuleMatchType.Contains, "Bancontact"),
                new(RuleMatchField.Notes, RuleMatchType.Contains, "terugbetaling", IsExclude: true)
            ],
            food.Id));

        // Act
        var applyResult = await service.ApplyRulesToExistingTransactionsAsync(userId);

        // Assert
        applyResult.Value.Should().Be(2);
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var txs = await ctx.Transactions.Where(t => t.UserId == userId).OrderBy(t => t.Date).ToListAsync();
            txs[0].CategoryId.Should().Be(food.Id);
            txs[1].CategoryId.Should().Be(food.Id);
            txs[2].CategoryId.Should().BeNull("the exclude condition blocks the rule");
        }
    }

    [Fact]
    public async Task DeletingReferencedSubcategory_SetsRuleSubcategoryIdToNull()
    {
        // Arrange
        var userId = "rule-del-sub-" + Guid.NewGuid();
        var foodCat = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        var groceriesSub = new Category { UserId = userId, Name = "Groceries", ParentCategoryId = foodCat.Id, DisplayOrder = 1 };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.AddRange(foodCat, groceriesSub);
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var createResult = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Colruyt",
            TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "COLRUYT"),
            foodCat.Id,
            groceriesSub.Id));
        createResult.IsSuccess.Should().BeTrue();

        // Act
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var sub = await ctx.Categories.FirstAsync(c => c.Id == groceriesSub.Id);
            ctx.Categories.Remove(sub);
            await ctx.SaveChangesAsync();
        }

        // Assert
        var rulesResult = await service.GetRulesAsync(userId);
        rulesResult.IsSuccess.Should().BeTrue();
        rulesResult.Value.Should().ContainSingle();
        rulesResult.Value![0].CategoryId.Should().Be(foodCat.Id);
        rulesResult.Value[0].SubcategoryId.Should().BeNull();
    }
}
