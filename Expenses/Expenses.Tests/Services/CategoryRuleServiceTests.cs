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
            "Tikkie", RuleMatchField.Description, RuleMatchType.Contains, "TIKKIE", food.Id,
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
            "Tikkie", RuleMatchField.Description, RuleMatchType.Contains, "TIKKIE", food.Id, MarkAsRefund: true));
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
            RuleMatchField.Description,
            RuleMatchType.Contains,
            "BCMC",
            transportCat.Id));

        var r2 = await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Colruyt Groceries",
            RuleMatchField.Recipient,
            RuleMatchType.Contains,
            "Colruyt",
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
            RuleMatchField.Description,
            RuleMatchType.StartsWith,
            "DELHAIZE",
            foodCat.Id));

        await service.CreateRuleAsync(userId, new CreateCategoryRuleRequest(
            "Salary",
            RuleMatchField.Description,
            RuleMatchType.Contains,
            "Salary",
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
            RuleMatchField.Description,
            RuleMatchType.Contains,
            "COLRUYT",
            groceriesSub.Id));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_CATEGORY");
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
            RuleMatchField.Description,
            RuleMatchType.Contains,
            "COLRUYT",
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
