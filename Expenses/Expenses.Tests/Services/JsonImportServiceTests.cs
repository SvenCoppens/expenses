using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Json;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class JsonImportServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public JsonImportServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private JsonImportService CreateService() =>
        new(_fixture.Factory, new JsonTransactionParser(), NullLogger<JsonImportService>.Instance);

    [Fact]
    public async Task PreviewImportAsync_FlagsDuplicatesWithinOneDayWindow_AndIsolatesByUser()
    {
        // Arrange
        var userA = "json-user-a-" + Guid.NewGuid();
        var userB = "json-user-b-" + Guid.NewGuid();

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userA, UserName = userA, Email = $"{userA}@test.local" });
            ctx.Users.Add(new ApplicationUser { Id = userB, UserName = userB, Email = $"{userB}@test.local" });
            ctx.Categories.Add(new Category { UserId = userA, Name = "Food", DisplayOrder = 1 });
            ctx.Transactions.Add(new Transaction
            {
                UserId = userA,
                Date = new DateOnly(2026, 11, 26), // 1 day before 2026-11-27
                Amount = 42.50m,
                Description = "Colruyt",
                Type = TransactionType.Expense
            });
            ctx.Transactions.Add(new Transaction
            {
                UserId = userB, // Different user — must NOT trigger duplicate for User A
                Date = new DateOnly(2026, 11, 27),
                Amount = 100.00m,
                Description = "Bonus",
                Type = TransactionType.Income
            });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            [
              { "date": "2026-11-27", "amount": 42.50, "description": "Colruyt", "type": "Expense", "category": "Food" },
              { "date": "2026-11-27", "amount": 100.00, "description": "Bonus", "type": "Income", "category": "Salary" }
            ]
            """;

        var service = CreateService();

        // Act
        var result = await service.PreviewImportAsync(userA, json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var preview = result.Value!;
        preview.Rows.Should().HaveCount(2);
        preview.CategoriesToCreate.Should().ContainSingle().Which.Should().Be("Salary");

        var dupRow = preview.Rows.Single(r => r.Transaction.Description == "Colruyt");
        dupRow.IsDuplicate.Should().BeTrue();
        dupRow.SelectedByDefault.Should().BeFalse();

        var newRow = preview.Rows.Single(r => r.Transaction.Description == "Bonus");
        newRow.IsDuplicate.Should().BeFalse();
        newRow.SelectedByDefault.Should().BeTrue();
    }

    [Fact]
    public async Task ConfirmImportAsync_AutoCreatesCategoriesAndSubcategories_AndImportsTransactions()
    {
        // Arrange
        var userId = "json-user-commit-" + Guid.NewGuid();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var selected = new List<ParsedJsonTransaction>
        {
            new(1, new DateOnly(2026, 11, 27), 25.40m, "Lunch", TransactionType.Expense, "Food", "Restaurant", "Team lunch"),
            new(2, new DateOnly(2026, 11, 27), 15.00m, "Bakery", TransactionType.Expense, "Food", "Groceries")
        };

        // Act
        var result = await service.ConfirmImportAsync(userId, selected, totalParsedCount: 3);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.ImportedCount.Should().Be(2);
        result.Value.SkippedCount.Should().Be(1);
        result.Value.CreatedCategoriesCount.Should().Be(3); // Food + Restaurant + Groceries

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var categories = await ctx.Categories.Where(c => c.UserId == userId).ToListAsync();
            categories.Should().HaveCount(3);
            categories.Where(c => c.ParentCategoryId == null).Should().OnlyContain(c => c.Necessity == SpendingNecessity.Discretionary);
            categories.Where(c => c.ParentCategoryId != null).Should().OnlyContain(c => c.Necessity == null, "created subcategories inherit");

            var transactions = await ctx.Transactions.Where(t => t.UserId == userId).ToListAsync();
            transactions.Should().HaveCount(2);
            transactions.Should().Contain(t => t.Description == "Lunch" && t.Notes == "Team lunch" && t.CategoryId != null && t.SubcategoryId != null);
        }
    }

    [Fact]
    public async Task ConfirmImportAsync_StoresSelectedPaymentMethod()
    {
        // Arrange
        var userId = "json-user-pm-" + Guid.NewGuid();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            await ctx.SaveChangesAsync();
        }

        var selected = new List<ParsedJsonTransaction>
        {
            new(1, new DateOnly(2026, 11, 27), 120m, "Top-up", TransactionType.Income, PaymentMethod: PaymentMethod.MobilityBudget)
        };

        // Act
        var result = await CreateService().ConfirmImportAsync(userId, selected, totalParsedCount: 1);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        (await verifyCtx.Transactions.SingleAsync(t => t.UserId == userId))
            .PaymentMethod.Should().Be(PaymentMethod.MobilityBudget);
    }

    [Fact]
    public async Task PreviewImportAsync_EmptyUserId_ReturnsFailure()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = await service.PreviewImportAsync("", "[]");

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_USER_ID");
    }

    [Fact]
    public async Task PreviewImportAsync_FlagsPartialAndTokenMatchedDescriptions_AcrossCsvAndBankJson()
    {
        // Arrange
        var userId = "json-user-fuzzy-" + Guid.NewGuid();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Transactions.AddRange(
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 26),
                    Amount = 42.50m,
                    Description = "Colruyt",
                    Type = TransactionType.Expense
                },
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 26),
                    Amount = 120.00m,
                    Description = "Elektrabel jaarafrekening",
                    Type = TransactionType.Expense
                },
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 26),
                    Amount = 15.00m,
                    Description = "Delhaize",
                    Type = TransactionType.Expense
                });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            [
              { "date": "2026-11-27", "amount": 42.50, "description": "BCMC COLRUYT HALLE 1234", "isIncoming": false },
              { "date": "2026-11-27", "amount": 120.00, "description": "SEPA DOMICILIERING ELEKTRABEL 2026", "isIncoming": false },
              { "date": "2026-11-26", "amount": 15.00, "description": "Carrefour Express", "isIncoming": false }
            ]
            """;

        var service = CreateService();

        // Act
        var result = await service.PreviewImportAsync(userId, json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var rows = result.Value!.Rows;
        rows.Should().HaveCount(3);

        rows[0].IsDuplicate.Should().BeTrue();  // Colruyt contained in BCMC COLRUYT HALLE 1234
        rows[1].IsDuplicate.Should().BeTrue();  // ELEKTRABEL shared meaningful token
        rows[2].IsDuplicate.Should().BeFalse(); // Delhaize vs Carrefour Express should NOT match
    }

    [Fact]
    public async Task PreviewImportAsync_AppliesCategoryRulesByPriority_AndIgnoresCashWhenRequested()
    {
        // Arrange
        var userId = "json-user-rules-" + Guid.NewGuid();
        var foodCat = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        var groceriesSub = new Category { UserId = userId, Name = "Groceries", ParentCategoryId = foodCat.Id, DisplayOrder = 1 };
        var entertainmentCat = new Category { UserId = userId, Name = "Entertainment", DisplayOrder = 2 };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.AddRange(foodCat, groceriesSub, entertainmentCat);
            ctx.CategoryRules.AddRange(
                new CategoryRule
                {
                    UserId = userId,
                    Name = "Colruyt Rule",
                    Priority = 1,
                    IsEnabled = true,
                    MatchField = RuleMatchField.Description,
                    MatchType = RuleMatchType.Contains,
                    Pattern = "COLRUYT",
                    CategoryId = foodCat.Id,
                    SubcategoryId = groceriesSub.Id
                },
                new CategoryRule
                {
                    UserId = userId,
                    Name = "Spotify Recipient Rule",
                    Priority = 2,
                    IsEnabled = true,
                    MatchField = RuleMatchField.Recipient,
                    MatchType = RuleMatchType.Equals,
                    Pattern = "Spotify AB",
                    CategoryId = entertainmentCat.Id
                });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            [
              { "date": "2026-11-27", "amount": 42.50, "description": "BCMC COLRUYT", "category": "CASH", "isIncoming": false },
              { "date": "2026-11-27", "amount": 10.99, "description": "Monthly sub", "recipient": "Spotify AB", "category": "CASH", "isIncoming": false },
              { "date": "2026-11-27", "amount": 5.00, "description": "Unknown Corner Shop", "category": "CASH", "isIncoming": false }
            ]
            """;

        var service = CreateService();

        // Act
        var result = await service.PreviewImportAsync(userId, json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var preview = result.Value!;
        preview.CategoriesToCreate.Should().NotContain("CASH");

        preview.Rows[0].Transaction.CategoryName.Should().Be("Food");
        preview.Rows[0].Transaction.SubcategoryName.Should().Be("Groceries");
        preview.Rows[0].MatchedRuleName.Should().Be("Colruyt Rule");

        preview.Rows[1].Transaction.CategoryName.Should().Be("Entertainment");
        preview.Rows[1].MatchedRuleName.Should().Be("Spotify Recipient Rule");

        preview.Rows[2].Transaction.CategoryName.Should().BeNull();
        preview.Rows[2].MatchedRuleName.Should().BeNull();
    }

    [Fact]
    public async Task PreviewImportAsync_MarkAsRefundRule_TurnsIncomingPaymentIntoRefundButNotOutgoing()
    {
        // Arrange
        var userId = "json-user-refund-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.Add(food);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = userId,
                Name = "Tikkie paybacks",
                Priority = 1,
                IsEnabled = true,
                MatchField = RuleMatchField.Description,
                MatchType = RuleMatchType.Contains,
                Pattern = "TIKKIE",
                CategoryId = food.Id,
                MarkAsRefund = true
            });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            [
              { "date": "2026-11-27", "amount": 25.00, "description": "TIKKIE Jan dinner", "isIncoming": true },
              { "date": "2026-11-27", "amount": 80.00, "description": "TIKKIE payment to Jan", "isIncoming": false }
            ]
            """;

        // Act
        var result = await CreateService().PreviewImportAsync(userId, json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var incoming = result.Value!.Rows.Single(r => r.Transaction.Description == "TIKKIE Jan dinner");
        incoming.Transaction.Type.Should().Be(TransactionType.Refund);
        incoming.Transaction.CategoryName.Should().Be("Food");
        incoming.MatchedRuleName.Should().Be("Tikkie paybacks");

        var outgoing = result.Value.Rows.Single(r => r.Transaction.Description == "TIKKIE payment to Jan");
        outgoing.Transaction.Type.Should().Be(TransactionType.Expense, "a rule never turns outgoing money into a refund");
        outgoing.Transaction.CategoryName.Should().Be("Food");
    }

    [Fact]
    public async Task ConfirmImportAsync_TransactionGroupName_ReusesExistingGroupIgnoringCaseAndCreatesMissingOne()
    {
        // Arrange
        var userId = "json-user-group-" + Guid.NewGuid();
        var existingGroup = new TransactionGroup { UserId = userId, Name = "Barcelona trip" };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.TransactionGroups.Add(existingGroup);
            await ctx.SaveChangesAsync();
        }

        var selected = new List<ParsedJsonTransaction>
        {
            new(1, new DateOnly(2026, 6, 3), 120m, "Tapas", TransactionType.Expense, TransactionGroupName: "barcelona TRIP"),
            new(2, new DateOnly(2026, 6, 5), 40m, "Payback Jan", TransactionType.Refund, TransactionGroupName: "Barcelona trip"),
            new(3, new DateOnly(2026, 7, 1), 60m, "Cinema", TransactionType.Expense, TransactionGroupName: "Movie night"),
            new(4, new DateOnly(2026, 7, 1), 2000m, "Salary", TransactionType.Income, TransactionGroupName: "Movie night"),
            new(5, new DateOnly(2026, 7, 2), 15m, "Bakery", TransactionType.Expense)
        };

        // Act
        var result = await CreateService().ConfirmImportAsync(userId, selected, totalParsedCount: 5);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var groups = await ctx.TransactionGroups.Where(g => g.UserId == userId).ToListAsync();
            groups.Should().HaveCount(2);
            groups.Should().ContainSingle(g => g.Name == "Movie night");

            var txs = await ctx.Transactions.Where(t => t.UserId == userId).ToListAsync();
            txs.Single(t => t.Description == "Tapas").TransactionGroupId.Should().Be(existingGroup.Id);
            txs.Single(t => t.Description == "Payback Jan").TransactionGroupId.Should().Be(existingGroup.Id);
            txs.Single(t => t.Description == "Cinema").TransactionGroupId.Should().Be(groups.Single(g => g.Name == "Movie night").Id);
            txs.Single(t => t.Description == "Salary").TransactionGroupId.Should().BeNull("income can't be in a transaction group");
            txs.Single(t => t.Description == "Bakery").TransactionGroupId.Should().BeNull();
        }
    }

    [Fact]
    public async Task PreviewAndConfirm_DuplicateRowWithOtherGroup_LeavesExistingTransactionInItsGroup()
    {
        // Arrange: the transaction already exists in "Weekend Ghent"; the file puts it in "Weekend Bruges".
        var userId = "json-user-dupgroup-" + Guid.NewGuid();
        var ghent = new TransactionGroup { UserId = userId, Name = "Weekend Ghent" };
        var existing = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 8, 10),
            Amount = 95m,
            Description = "Hotel",
            Type = TransactionType.Expense,
            TransactionGroup = ghent
        };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Transactions.Add(existing);
            await ctx.SaveChangesAsync();
        }

        const string json = """
            [
              { "date": "2026-08-10", "amount": 95.00, "description": "Hotel", "type": "Expense", "transactionGroup": "Weekend Bruges" },
              { "date": "2026-08-11", "amount": 30.00, "description": "Museum", "type": "Expense", "transactionGroup": "Weekend Ghent" }
            ]
            """;

        var service = CreateService();

        // Act: import what the preview selects by default.
        var preview = await service.PreviewImportAsync(userId, json);
        preview.IsSuccess.Should().BeTrue();
        preview.Value!.Rows.Single(r => r.Transaction.Description == "Hotel").IsDuplicate.Should().BeTrue();
        var selected = preview.Value.Rows.Where(r => r.SelectedByDefault).Select(r => r.Transaction).ToList();
        var result = await service.ConfirmImportAsync(userId, selected, totalParsedCount: 2);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var hotel = await ctx.Transactions.SingleAsync(t => t.UserId == userId && t.Description == "Hotel");
            hotel.Id.Should().Be(existing.Id);
            hotel.TransactionGroupId.Should().Be(ghent.Id);

            var museum = await ctx.Transactions.SingleAsync(t => t.UserId == userId && t.Description == "Museum");
            museum.TransactionGroupId.Should().Be(ghent.Id);

            (await ctx.TransactionGroups.AnyAsync(g => g.UserId == userId && g.Name == "Weekend Bruges"))
                .Should().BeFalse("a skipped duplicate must not create its group");
        }
    }
}
