using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services;
using Expenses.Services.Csv;
using Expenses.Services.Json;
using Expenses.Services.Rules;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

/// <summary>
/// The helpers every import shares: <see cref="ImportCategoryResolver"/>, <see cref="ImportDuplicateDetector"/>,
/// <see cref="ImportText"/> and <see cref="CategoryRuleQueries"/>.
/// </summary>
public class ImportHelpersTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public ImportHelpersTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private async Task<string> CreateUserAsync(string prefix, params Category[] categories)
    {
        var userId = prefix + Guid.NewGuid();
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
        foreach (var category in categories)
        {
            category.UserId = userId;
            ctx.Categories.Add(category);
        }

        await ctx.SaveChangesAsync();
        return userId;
    }

    [Fact]
    public async Task Resolve_ReusesExistingCategoriesIgnoringCaseAndSpaces_AndCreatesMissingOnesOnce()
    {
        // Arrange
        var food = new Category { Name = "Food", DisplayOrder = 3, Necessity = SpendingNecessity.Essential };
        var groceries = new Category { Name = "Groceries", ParentCategory = food, DisplayOrder = 1 };
        var userId = await CreateUserAsync("resolver-reuse-", food, groceries);

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        var resolver = await ImportCategoryResolver.LoadAsync(ctx, userId, CancellationToken.None);

        // Act
        var existing = resolver.Resolve("  food ", "GROCERIES");
        var newSub = resolver.Resolve("Food", "Bakery");
        var newSubAgain = resolver.Resolve("FOOD", "bakery");
        var newMain = resolver.Resolve("Travel", null);
        var none = resolver.Resolve("   ", "Ignored");
        await ctx.SaveChangesAsync();

        // Assert
        existing.Should().Be(((Guid?)food.Id, (Guid?)groceries.Id));
        newSub.CategoryId.Should().Be(food.Id);
        newSubAgain.Should().Be(newSub);
        none.Should().Be(((Guid?)null, (Guid?)null));
        resolver.CreatedCount.Should().Be(2, "Bakery and Travel are new");

        var saved = await ctx.Categories.AsNoTracking().Where(c => c.UserId == userId).ToListAsync();
        saved.Should().HaveCount(4);
        var bakery = saved.Single(c => c.Id == newSub.SubcategoryId);
        bakery.Necessity.Should().BeNull("a created subcategory inherits from its main category");
        bakery.DisplayOrder.Should().Be(2, "it goes after the existing subcategories");
        var travel = saved.Single(c => c.Id == newMain.CategoryId);
        travel.ParentCategoryId.Should().BeNull();
        travel.DisplayOrder.Should().Be(4, "it goes after the existing main categories");
        travel.Necessity.Should().Be(SpendingNecessity.Discretionary);
    }

    [Fact]
    public async Task FindNewMainCategoryNamesAsync_ReturnsOnlyUnknownNames_NormalizedAndOnce()
    {
        // Arrange
        var userId = await CreateUserAsync("resolver-preview-", new Category { Name = "Food", DisplayOrder = 1 });
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();

        // Act
        var names = await ImportCategoryResolver.FindNewMainCategoryNamesAsync(
            ctx, userId, ["food", " Travel ", null, "travel", "Salary", ""], CancellationToken.None);

        // Assert
        names.Should().Equal("Travel", "Salary");
    }

    [Fact]
    public async Task CsvConfirmImport_CategoryNameLongerThanTheColumn_StillCategorizesTheTransaction()
    {
        // Arrange: the old import created a cut-off category but looked it up by the full name, so the row stayed
        // uncategorized.
        var userId = await CreateUserAsync("resolver-long-name-");
        var longName = new string('C', 120);
        var service = new CsvImportService(_fixture.Factory, new CsvTransactionParser(), NullLogger<CsvImportService>.Instance);

        // Act
        var result = await service.ConfirmImportAsync(userId,
        [
            new ParsedCsvTransaction(1, new DateOnly(2026, 12, 1), 10m, "Long category", TransactionType.Expense, longName, longName)
        ]);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.CreatedCategoriesCount.Should().Be(2);

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        var transaction = await ctx.Transactions.Include(t => t.Category).Include(t => t.Subcategory)
            .SingleAsync(t => t.UserId == userId);
        transaction.Category!.Name.Should().Be(new string('C', 100));
        transaction.Subcategory!.Name.Should().Be(new string('C', 100));
    }

    [Fact]
    public async Task JsonConfirmImport_KeepsNotesUpToTheColumnLimit()
    {
        // Arrange: JSON notes used to be cut at 500 characters although the column holds 1000.
        var userId = await CreateUserAsync("import-notes-");
        var service = new JsonImportService(_fixture.Factory, new JsonTransactionParser(), NullLogger<JsonImportService>.Instance);

        // Act
        var result = await service.ConfirmImportAsync(userId,
        [
            new ParsedJsonTransaction(1, new DateOnly(2026, 12, 1), 10m, "With notes", TransactionType.Expense, Notes: new string('N', 1200))
        ]);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        var transaction = await ctx.Transactions.SingleAsync(t => t.UserId == userId);
        transaction.Notes.Should().HaveLength(1000);
    }

    [Fact]
    public async Task DuplicateDetectorLoadAsync_LoadsOnlyTheUsersTransactionsWithinTheWindow()
    {
        // Arrange
        var userId = await CreateUserAsync("dup-window-");
        var otherUser = await CreateUserAsync("dup-window-other-");
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Transactions.AddRange(
                new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 9), Amount = 20m, Description = "Colruyt", Type = TransactionType.Expense },
                new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 7), Amount = 30m, Description = "Delhaize", Type = TransactionType.Expense },
                new Transaction { UserId = otherUser, Date = new DateOnly(2026, 12, 10), Amount = 40m, Description = "Aldi", Type = TransactionType.Expense });
            await ctx.SaveChangesAsync();
        }

        await using var context = await _fixture.Factory.CreateDbContextAsync();

        // Act
        var detector = await ImportDuplicateDetector.LoadAsync(context, userId, [new DateOnly(2026, 12, 10)], CancellationToken.None);
        var empty = await ImportDuplicateDetector.LoadAsync(context, userId, [], CancellationToken.None);

        // Assert
        var match = detector.FindMatch(new DateOnly(2026, 12, 10), 20m, "COLRUYT GENT");
        match.Should().NotBeNull("one day apart, same amount, same merchant");
        ImportDuplicateDetector.DescribeMatch(match!).Should().StartWith("Matches existing transaction on 2026-12-09 (Colruyt");
        detector.FindMatch(new DateOnly(2026, 12, 8), 30m, "Delhaize").Should().BeNull("three days before the import is outside the loaded window");
        detector.FindMatch(new DateOnly(2026, 12, 10), 40m, "Aldi").Should().BeNull("another user's transaction");
        empty.FindMatch(new DateOnly(2026, 12, 9), 20m, "Colruyt").Should().BeNull();
    }

    [Fact]
    public async Task LoadEnabledAsync_ReturnsOnlyEnabledRulesInPriorityOrder_WithCategoryNames()
    {
        // Arrange
        var food = new Category { Name = "Food", DisplayOrder = 1 };
        var bakery = new Category { Name = "Bakery", ParentCategory = food, DisplayOrder = 1 };
        var userId = await CreateUserAsync("rule-queries-", food, bakery);
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.CategoryRules.AddRange(
                new CategoryRule { UserId = userId, Name = "Second", Priority = 2, CategoryId = food.Id, Conditions = TestRules.Include("B") },
                new CategoryRule { UserId = userId, Name = "Off", Priority = 1, IsEnabled = false, CategoryId = food.Id, Conditions = TestRules.Include("C") },
                new CategoryRule { UserId = userId, Name = "First", Priority = 0, CategoryId = food.Id, SubcategoryId = bakery.Id, Conditions = TestRules.Include("A") });
            await ctx.SaveChangesAsync();
        }

        await using var context = await _fixture.Factory.CreateDbContextAsync();

        // Act
        var rules = await CategoryRuleQueries.LoadEnabledAsync(context, userId, CancellationToken.None);

        // Assert
        rules.Select(r => r.Name).Should().Equal("First", "Second");
        rules[0].CategoryName.Should().Be("Food");
        rules[0].SubcategoryName.Should().Be("Bakery");
        rules[0].Conditions.Should().ContainSingle().Which.Pattern.Should().Be("A");
    }

    [Theory]
    [InlineData("  short  ", "short")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void ImportText_Notes_TrimsAndTreatsBlankAsNull(string input, string? expected)
    {
        ImportText.Notes(input).Should().Be(expected);
    }
}
