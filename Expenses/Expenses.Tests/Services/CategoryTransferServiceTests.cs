using System.Text;
using System.Text.Json;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class CategoryTransferServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public CategoryTransferServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private CategoryTransferService CreateService() =>
        new(_fixture.Factory, NullLogger<CategoryTransferService>.Instance);

    private async Task<string> CreateUserAsync(string prefix)
    {
        var userId = $"{prefix}-{Guid.NewGuid()}";
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
        await ctx.SaveChangesAsync();
        return userId;
    }

    /// <summary>Seeds Food (Groceries, Restaurants), Transport and two rules: Colruyt -> Food/Groceries (#1), NMBS -> Transport (#2).</summary>
    private async Task SeedSourceDataAsync(string userId)
    {
        var food = new Category { UserId = userId, Name = "Food", ColorCode = "#ff0000", Icon = "bi-cart", DisplayOrder = 1 };
        var groceries = new Category { UserId = userId, Name = "Groceries", ParentCategoryId = food.Id, DisplayOrder = 1 };
        var restaurants = new Category { UserId = userId, Name = "Restaurants", ParentCategoryId = food.Id, DisplayOrder = 2 };
        var transport = new Category { UserId = userId, Name = "Transport", DisplayOrder = 2 };

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        ctx.Categories.AddRange(food, groceries, restaurants, transport);
        ctx.CategoryRules.AddRange(
            new CategoryRule
            {
                UserId = userId, Name = "Colruyt", Priority = 1,
                Conditions = TestRules.Include(RuleMatchField.Recipient, RuleMatchType.Contains, "Colruyt"), CategoryId = food.Id, SubcategoryId = groceries.Id,
                TransactionTypeFilter = TransactionType.Expense, MinAmount = 1.50m, MaxAmount = 500m
            },
            new CategoryRule
            {
                UserId = userId, Name = "Train", Priority = 2, IsEnabled = false,
                Conditions = TestRules.Include(RuleMatchField.Description, RuleMatchType.Regex, "^NMBS.*"), CategoryId = transport.Id
            });
        await ctx.SaveChangesAsync();
    }

    private static MemoryStream ToStream(byte[] bytes) => new(bytes);

    private static MemoryStream ToStream(string json) => new(Encoding.UTF8.GetBytes(json));

    [Fact]
    public async Task ExportAsync_WritesNestedCategoriesAndRulesByNameInPriorityOrder()
    {
        // Arrange
        var userId = await CreateUserAsync("export");
        await SeedSourceDataAsync(userId);

        // Act
        var result = await CreateService().ExportAsync(userId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.CategoryCount.Should().Be(2);
        result.Value.SubcategoryCount.Should().Be(2);
        result.Value.RuleCount.Should().Be(2);
        result.Value.FileName.Should().EndWith(".json");

        var json = Encoding.UTF8.GetString(result.Value.Content);
        json.Should().Contain("\"field\": \"Recipient\"", "enums are written as readable strings");
        json.Should().NotContain(userId, "the file must not leak user ids");

        var document = JsonSerializer.Deserialize<CategoryTransferDocument>(result.Value.Content, CategoryTransferService.SerializerOptions)!;
        document.FormatVersion.Should().Be(CategoryTransferService.CurrentFormatVersion);
        document.Categories.Select(c => c.Name).Should().Equal("Food", "Transport");
        document.Categories[0].Subcategories.Select(s => s.Name).Should().Equal("Groceries", "Restaurants");
        document.Categories[0].ColorCode.Should().Be("#ff0000");
        document.Rules.Select(r => r.Name).Should().Equal("Colruyt", "Train");
        document.Rules[0].CategoryName.Should().Be("Food");
        document.Rules[0].SubcategoryName.Should().Be("Groceries");
        document.Rules[0].MinAmount.Should().Be(1.50m);
        document.Rules[1].IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task ImportAsync_IntoEmptyUser_RecreatesCategoriesAndRules()
    {
        // Arrange
        var sourceUser = await CreateUserAsync("source");
        var targetUser = await CreateUserAsync("target");
        await SeedSourceDataAsync(sourceUser);
        var service = CreateService();
        var export = await service.ExportAsync(sourceUser);

        // Act
        var result = await service.ImportAsync(targetUser, ToStream(export.Value!.Content));

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Should().Be(new CategoryTransferImportSummary(
            CategoriesCreated: 2, SubcategoriesCreated: 2, CategoriesMatched: 0, RulesCreated: 2, RulesSkipped: 0));

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        var categories = await ctx.Categories.AsNoTracking().Where(c => c.UserId == targetUser).ToListAsync();
        var food = categories.Single(c => c.Name == "Food" && c.ParentCategoryId == null);
        var groceries = categories.Single(c => c.Name == "Groceries");
        groceries.ParentCategoryId.Should().Be(food.Id);
        food.ColorCode.Should().Be("#ff0000");
        food.Icon.Should().Be("bi-cart");

        var rules = await ctx.CategoryRules.AsNoTracking().Where(r => r.UserId == targetUser).OrderBy(r => r.Priority).ToListAsync();
        rules.Select(r => (r.Name, r.Priority)).Should().Equal(("Colruyt", 1), ("Train", 2));
        rules[0].CategoryId.Should().Be(food.Id);
        rules[0].SubcategoryId.Should().Be(groceries.Id);
        rules[0].TransactionTypeFilter.Should().Be(TransactionType.Expense);
        rules[0].MaxAmount.Should().Be(500m);
        rules[1].Conditions.Should().Equal(new RuleCondition(RuleMatchField.Description, RuleMatchType.Regex, "^NMBS.*"));
        rules[1].IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task ExportThenImport_RuleWithRefundTypeFilter_RoundTrips()
    {
        // Arrange
        var sourceUser = await CreateUserAsync("refund-source");
        var targetUser = await CreateUserAsync("refund-target");
        var food = new Category { UserId = sourceUser, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(food);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = sourceUser, Name = "Friend payback", Priority = 1,
                Conditions = TestRules.Include(RuleMatchField.Recipient, RuleMatchType.Contains, "Jan Peeters"), CategoryId = food.Id,
                TransactionTypeFilter = TransactionType.Refund
            });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();

        // Act
        var export = await service.ExportAsync(sourceUser);
        var import = await service.ImportAsync(targetUser, ToStream(export.Value!.Content));

        // Assert
        Encoding.UTF8.GetString(export.Value.Content).Should().Contain("\"Refund\"");
        import.IsSuccess.Should().BeTrue(import.ErrorMessage);

        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var rule = await verifyCtx.CategoryRules.AsNoTracking().SingleAsync(r => r.UserId == targetUser);
        rule.TransactionTypeFilter.Should().Be(TransactionType.Refund);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // an export made before the "Mark as refund" action existed
    public async Task ExportThenImport_MarkAsRefundRule_RoundTripsAndOlderFileDefaultsToFalse(bool removePropertyFromFile)
    {
        // Arrange
        var sourceUser = await CreateUserAsync("markrefund-source");
        var targetUser = await CreateUserAsync("markrefund-target");
        var food = new Category { UserId = sourceUser, Name = "Food", DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(food);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = sourceUser, Name = "Tikkie paybacks", Priority = 1,
                Conditions = TestRules.Include("TIKKIE"), CategoryId = food.Id,
                TransactionTypeFilter = TransactionType.Income, MarkAsRefund = true
            });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var export = await service.ExportAsync(sourceUser);
        export.IsSuccess.Should().BeTrue();
        var json = Encoding.UTF8.GetString(export.Value!.Content);
        json.Should().ContainEquivalentOf("markAsRefund");

        if (removePropertyFromFile)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            RemovePropertyEverywhere(root, "markAsRefund");
            json = root.ToJsonString();
            json.Should().NotContainEquivalentOf("markAsRefund");
        }

        // Act
        var import = await service.ImportAsync(targetUser, ToStream(json));

        // Assert
        import.IsSuccess.Should().BeTrue(import.ErrorMessage);
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var rule = await verifyCtx.CategoryRules.AsNoTracking().SingleAsync(r => r.UserId == targetUser);
        rule.MarkAsRefund.Should().Be(!removePropertyFromFile);
    }

    private static void RemovePropertyEverywhere(System.Text.Json.Nodes.JsonNode? node, string propertyName)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).Where(k => string.Equals(k, propertyName, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    obj.Remove(key);
                }

                foreach (var child in obj.Select(p => p.Value).ToList())
                {
                    RemovePropertyEverywhere(child, propertyName);
                }

                break;
            case System.Text.Json.Nodes.JsonArray array:
                foreach (var child in array)
                {
                    RemovePropertyEverywhere(child, propertyName);
                }

                break;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // an export made before essential/discretionary existed
    public async Task ExportThenImport_Necessity_RoundTripsAndOlderFileDefaultsToDiscretionaryAndInherit(bool removePropertyFromFile)
    {
        // Arrange: Housing (Essential) with Rent (inherit) and Furniture (Discretionary override).
        var sourceUser = await CreateUserAsync("necessity-source");
        var targetUser = await CreateUserAsync("necessity-target");
        var housing = new Category { UserId = sourceUser, Name = "Housing", DisplayOrder = 1, Necessity = SpendingNecessity.Essential };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.AddRange(
                housing,
                new Category { UserId = sourceUser, Name = "Rent", ParentCategoryId = housing.Id, DisplayOrder = 1 },
                new Category { UserId = sourceUser, Name = "Furniture", ParentCategoryId = housing.Id, DisplayOrder = 2, Necessity = SpendingNecessity.Discretionary });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var export = await service.ExportAsync(sourceUser);
        var json = Encoding.UTF8.GetString(export.Value!.Content);
        json.Should().Contain("\"necessity\": \"Essential\"");

        if (removePropertyFromFile)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            RemovePropertyEverywhere(root, "necessity");
            json = root.ToJsonString();
        }

        // Act
        var import = await service.ImportAsync(targetUser, ToStream(json));

        // Assert
        import.IsSuccess.Should().BeTrue(import.ErrorMessage);
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var imported = await verifyCtx.Categories.AsNoTracking().Where(c => c.UserId == targetUser).ToDictionaryAsync(c => c.Name);
        imported["Rent"].Necessity.Should().BeNull();
        if (removePropertyFromFile)
        {
            imported["Housing"].Necessity.Should().Be(SpendingNecessity.Discretionary);
            imported["Furniture"].Necessity.Should().BeNull();
        }
        else
        {
            imported["Housing"].Necessity.Should().Be(SpendingNecessity.Essential);
            imported["Furniture"].Necessity.Should().Be(SpendingNecessity.Discretionary);
        }
    }

    [Fact]
    public async Task ImportAsync_MatchedCategory_KeepsItsOwnNecessity()
    {
        // Arrange: the target already has Housing as Discretionary; the file says Essential.
        var targetUser = await CreateUserAsync("necessity-match");
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(new Category { UserId = targetUser, Name = "Housing", DisplayOrder = 1, Necessity = SpendingNecessity.Discretionary });
            await ctx.SaveChangesAsync();
        }

        var json = """
            {
              "formatVersion": 2,
              "exportedAtUtc": "2026-12-18T00:00:00Z",
              "categories": [ { "name": "Housing", "displayOrder": 1, "subcategories": [], "necessity": "Essential" } ],
              "rules": []
            }
            """;

        // Act
        var result = await CreateService().ImportAsync(targetUser, ToStream(json));

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.CategoriesMatched.Should().Be(1);
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var housing = await verifyCtx.Categories.AsNoTracking().SingleAsync(c => c.UserId == targetUser);
        housing.Necessity.Should().Be(SpendingNecessity.Discretionary);
    }

    [Fact]
    public async Task ImportAsync_IntoExistingData_MergesByNameAndSkipsDuplicateRules()
    {
        // Arrange: target already has "food" (different case) with its own rule, and an unrelated rule at priority 1
        var sourceUser = await CreateUserAsync("source");
        var targetUser = await CreateUserAsync("target");
        await SeedSourceDataAsync(sourceUser);

        var existingFood = new Category { UserId = targetUser, Name = "food", ColorCode = "#00ff00", DisplayOrder = 5 };
        var existingGroceries = new Category { UserId = targetUser, Name = "groceries", ParentCategoryId = existingFood.Id, DisplayOrder = 1 };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.AddRange(existingFood, existingGroceries);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = targetUser, Name = "My own Colruyt rule", Priority = 1,
                Conditions = TestRules.Include(RuleMatchField.Recipient, RuleMatchType.Contains, "colruyt"), CategoryId = existingFood.Id, SubcategoryId = existingGroceries.Id,
                TransactionTypeFilter = TransactionType.Expense, MinAmount = 1.5m, MaxAmount = 500.00m
            });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();
        var export = await service.ExportAsync(sourceUser);

        // Act
        var result = await service.ImportAsync(targetUser, ToStream(export.Value!.Content));

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Should().Be(new CategoryTransferImportSummary(
            CategoriesCreated: 1, SubcategoriesCreated: 1, CategoriesMatched: 1, RulesCreated: 1, RulesSkipped: 1));

        await using var verify = await _fixture.Factory.CreateDbContextAsync();
        var categories = await verify.Categories.AsNoTracking().Where(c => c.UserId == targetUser).ToListAsync();
        categories.Should().HaveCount(4); // food, groceries (existing) + restaurants, transport (new)
        categories.Count(c => c.Name.Equals("Food", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        categories.Single(c => c.Id == existingFood.Id).ColorCode.Should().Be("#00ff00", "existing categories are not overwritten");
        categories.Single(c => c.Name == "Restaurants").ParentCategoryId.Should().Be(existingFood.Id);
        categories.Single(c => c.Name == "Transport").DisplayOrder.Should().Be(6, "new categories go after existing ones");

        var rules = await verify.CategoryRules.AsNoTracking().Where(r => r.UserId == targetUser).OrderBy(r => r.Priority).ToListAsync();
        rules.Select(r => (r.Name, r.Priority)).Should().Equal(("My own Colruyt rule", 1), ("Train", 2));
    }

    [Fact]
    public async Task ImportAsync_SameFileTwice_IsIdempotent()
    {
        // Arrange
        var sourceUser = await CreateUserAsync("source");
        var targetUser = await CreateUserAsync("target");
        await SeedSourceDataAsync(sourceUser);
        var service = CreateService();
        var content = (await service.ExportAsync(sourceUser)).Value!.Content;
        await service.ImportAsync(targetUser, ToStream(content));

        // Act
        var second = await service.ImportAsync(targetUser, ToStream(content));

        // Assert
        second.IsSuccess.Should().BeTrue();
        second.Value.Should().Be(new CategoryTransferImportSummary(0, 0, 2, 0, 2));
    }

    [Fact]
    public async Task ImportAsync_RuleWithUnknownCategory_FailsAndSavesNothing()
    {
        // Arrange
        var userId = await CreateUserAsync("unknown-cat");
        const string json = """
            {
              "formatVersion": 2,
              "exportedAtUtc": "2026-12-18T10:00:00Z",
              "categories": [ { "name": "Food", "displayOrder": 1, "subcategories": [] } ],
              "rules": [ { "name": "Bus", "isEnabled": true,
                           "conditions": [ { "field": "Description", "matchType": "Contains", "pattern": "De Lijn" } ],
                           "categoryName": "Transport" } ]
            }
            """;

        // Act
        var result = await CreateService().ImportAsync(userId, ToStream(json));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("UNKNOWN_CATEGORY");
        result.ErrorMessage.Should().Contain("Transport");

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        (await ctx.Categories.CountAsync(c => c.UserId == userId)).Should().Be(0, "a failed import must not save anything");
    }

    [Fact]
    public async Task ImportAsync_RuleReferencingExistingCategoryNotInFile_Succeeds()
    {
        // Arrange
        var userId = await CreateUserAsync("existing-only");
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(new Category { UserId = userId, Name = "Transport", DisplayOrder = 1 });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            { "formatVersion": 2, "categories": [],
              "rules": [ { "name": "Bus", "isEnabled": true,
                           "conditions": [ { "field": "Description", "matchType": "Contains", "pattern": "De Lijn" } ],
                           "categoryName": "transport" } ] }
            """;

        // Act
        var result = await CreateService().ImportAsync(userId, ToStream(json));

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.RulesCreated.Should().Be(1);
    }

    [Theory]
    [InlineData("not json at all", "INVALID_JSON")]
    [InlineData("""{ "categories": [] }""", "INVALID_FORMAT")]
    [InlineData("""{ "formatVersion": 99, "categories": [] }""", "UNSUPPORTED_VERSION")]
    [InlineData("""{ "formatVersion": 1, "categories": [] }""", "UNSUPPORTED_VERSION")] // old single-pattern format
    [InlineData("""{ "formatVersion": 2, "categories": [ { "name": "  " } ] }""", "INVALID_CATEGORY")]
    [InlineData("""{ "formatVersion": 2, "rules": [ { "conditions": [ { "pattern": "(", "matchType": "Regex", "field": "Description" } ], "categoryName": "X" } ] }""", "INVALID_REGEX")]
    [InlineData("""{ "formatVersion": 2, "rules": [ { "conditions": [ { "pattern": "x", "matchType": "Fuzzy", "field": "Description" } ], "categoryName": "X" } ] }""", "INVALID_JSON")]
    [InlineData("""{ "formatVersion": 2, "rules": [ { "conditions": [ { "pattern": "x", "matchType": 42, "field": "Description" } ], "categoryName": "X" } ] }""", "INVALID_CONDITION")]
    [InlineData("""{ "formatVersion": 2, "rules": [ { "categoryName": "X" } ] }""", "NO_INCLUDE_CONDITION")]
    [InlineData("""{ "formatVersion": 2, "rules": [ { "conditions": [ { "pattern": "x", "isExclude": true } ], "categoryName": "X" } ] }""", "NO_INCLUDE_CONDITION")]
    [InlineData("""{ "formatVersion": 2, "rules": [ { "conditions": [ { "pattern": "x" } ], "minAmount": 10, "maxAmount": 5, "categoryName": "X" } ] }""", "INVALID_AMOUNT_RANGE")]
    public async Task ImportAsync_InvalidDocument_ReturnsFailure(string json, string expectedCode)
    {
        // Arrange
        var userId = await CreateUserAsync("invalid");

        // Act
        var result = await CreateService().ImportAsync(userId, ToStream(json));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(expectedCode);
    }

    [Fact]
    public async Task ExportThenImport_IncludeAndExcludeConditions_RoundTripInOrder()
    {
        // Arrange
        var sourceUser = await CreateUserAsync("conditions-source");
        var targetUser = await CreateUserAsync("conditions-target");
        var food = new Category { UserId = sourceUser, Name = "Food", DisplayOrder = 1 };
        List<RuleCondition> conditions =
        [
            new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
            new(RuleMatchField.Recipient, RuleMatchType.Regex, "^Bancontact"),
            new(RuleMatchField.Notes, RuleMatchType.Contains, "terugbetaling", IsExclude: true)
        ];
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(food);
            ctx.CategoryRules.Add(new CategoryRule { UserId = sourceUser, Name = "Kreme", Priority = 1, Conditions = conditions, CategoryId = food.Id });
            await ctx.SaveChangesAsync();
        }

        var service = CreateService();

        // Act
        var export = await service.ExportAsync(sourceUser);
        var import = await service.ImportAsync(targetUser, ToStream(export.Value!.Content));

        // Assert
        Encoding.UTF8.GetString(export.Value.Content).Should().Contain("\"isExclude\": true");
        import.IsSuccess.Should().BeTrue(import.ErrorMessage);
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var rule = await verifyCtx.CategoryRules.AsNoTracking().SingleAsync(r => r.UserId == targetUser);
        rule.Conditions.Should().Equal(conditions);
    }

    [Fact]
    public async Task ImportAsync_SameConditionsInAnotherOrder_IsSkippedAsDuplicate()
    {
        // Arrange: the target has Bcmc + Bancontact; the file has Bancontact + Bcmc (other case and spacing)
        var userId = await CreateUserAsync("conditions-order");
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
            ctx.Categories.Add(food);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = userId, Name = "Kreme", Priority = 1, CategoryId = food.Id,
                Conditions =
                [
                    new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"),
                    new(RuleMatchField.Description, RuleMatchType.Contains, "Bancontact Kreme")
                ]
            });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            { "formatVersion": 2, "categories": [],
              "rules": [ { "name": "Kreme again", "isEnabled": true, "categoryName": "Food",
                           "conditions": [ { "field": "Description", "matchType": "Contains", "pattern": "BANCONTACT   kreme" },
                                           { "field": "Description", "matchType": "Contains", "pattern": "bcmc" } ] } ] }
            """;

        // Act
        var result = await CreateService().ImportAsync(userId, ToStream(json));

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.RulesCreated.Should().Be(0);
        result.Value.RulesSkipped.Should().Be(1);
    }

    [Fact]
    public async Task ImportAsync_SamePatternAsExcludeInsteadOfInclude_IsNotADuplicate()
    {
        // Arrange
        var userId = await CreateUserAsync("conditions-exclude-differs");
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
            ctx.Categories.Add(food);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = userId, Name = "Kreme", Priority = 1, CategoryId = food.Id,
                Conditions = [new(RuleMatchField.Description, RuleMatchType.Contains, "Bcmc"), new(RuleMatchField.Notes, RuleMatchType.Contains, "refund")]
            });
            await ctx.SaveChangesAsync();
        }

        const string json = """
            { "formatVersion": 2, "categories": [],
              "rules": [ { "name": "Kreme", "isEnabled": true, "categoryName": "Food",
                           "conditions": [ { "field": "Description", "matchType": "Contains", "pattern": "Bcmc" },
                                           { "field": "Notes", "matchType": "Contains", "pattern": "refund", "isExclude": true } ] } ] }
            """;

        // Act
        var result = await CreateService().ImportAsync(userId, ToStream(json));

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.RulesCreated.Should().Be(1);
    }

    [Fact]
    public async Task ImportAsync_FileTooLarge_ReturnsFailure()
    {
        // Arrange
        var userId = await CreateUserAsync("too-large");
        var bytes = new byte[CategoryTransferService.MaxImportBytes + 1];

        // Act
        var result = await CreateService().ImportAsync(userId, ToStream(bytes));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("FILE_TOO_LARGE");
    }
}
