using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Services.Transactions;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class CategoryAssignmentValidatorTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public CategoryAssignmentValidatorTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private sealed record Seed(string UserId, Category Food, Category Groceries, Category Travel, Category Hotels);

    private async Task<Seed> SeedAsync()
    {
        var userId = "assignment-" + Guid.NewGuid();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        var groceries = new Category { UserId = userId, Name = "Groceries", ParentCategory = food, DisplayOrder = 1 };
        var travel = new Category { UserId = userId, Name = "Travel", DisplayOrder = 2 };
        var hotels = new Category { UserId = userId, Name = "Hotels", ParentCategory = travel, DisplayOrder = 1 };

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
        ctx.Categories.AddRange(food, groceries, travel, hotels);
        await ctx.SaveChangesAsync();

        return new Seed(userId, food, groceries, travel, hotels);
    }

    [Fact]
    public async Task ValidateAsync_AcceptsNoCategory_AMainCategory_AndAMainCategoryWithItsSubcategory()
    {
        // Arrange
        var seed = await SeedAsync();
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();

        // Act
        var none = await CategoryAssignmentValidator.ValidateAsync(ctx, seed.UserId, null, null, CancellationToken.None);
        var main = await CategoryAssignmentValidator.ValidateAsync(ctx, seed.UserId, seed.Food.Id, null, CancellationToken.None);
        var both = await CategoryAssignmentValidator.ValidateAsync(ctx, seed.UserId, seed.Food.Id, seed.Groceries.Id, CancellationToken.None);

        // Assert
        none.IsSuccess.Should().BeTrue();
        none.Value!.Category.Should().BeNull();
        main.Value!.Category!.Name.Should().Be("Food");
        main.Value.Subcategory.Should().BeNull();
        both.Value!.Category!.Name.Should().Be("Food");
        both.Value.Subcategory!.Name.Should().Be("Groceries");
    }

    [Fact]
    public async Task ValidateAsync_RejectsInvalidChoices_WithTheSharedErrorCodes()
    {
        // Arrange
        var seed = await SeedAsync();
        var otherUser = await SeedAsync();
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();

        async Task<string?> CodeFor(Guid? categoryId, Guid? subcategoryId) =>
            (await CategoryAssignmentValidator.ValidateAsync(ctx, seed.UserId, categoryId, subcategoryId, CancellationToken.None)).ErrorCode;

        // Act & Assert
        (await CodeFor(null, seed.Groceries.Id)).Should().Be("INVALID_CATEGORY_HIERARCHY");
        (await CodeFor(Guid.NewGuid(), null)).Should().Be("CATEGORY_NOT_FOUND");
        (await CodeFor(otherUser.Food.Id, null)).Should().Be("CATEGORY_NOT_FOUND", "another user's category is reported as missing");
        (await CodeFor(seed.Groceries.Id, null)).Should().Be("NOT_A_MAIN_CATEGORY");
        (await CodeFor(seed.Food.Id, seed.Hotels.Id)).Should().Be("INVALID_SUBCATEGORY", "Hotels is under Travel");
        (await CodeFor(seed.Food.Id, seed.Food.Id)).Should().Be("INVALID_SUBCATEGORY");
        (await CodeFor(seed.Food.Id, Guid.NewGuid())).Should().Be("INVALID_SUBCATEGORY");
        (await CodeFor(seed.Food.Id, otherUser.Groceries.Id)).Should().Be("INVALID_SUBCATEGORY");
    }

    [Fact]
    public async Task TransactionService_RejectsASubcategoryAsMainCategory_OnCreateAndUpdate()
    {
        // Arrange: transactions used to accept any category of the user here, also a subcategory.
        var seed = await SeedAsync();
        var service = new TransactionService(_fixture.Factory, NullLogger<TransactionService>.Instance);

        var created = await service.CreateTransactionAsync(seed.UserId, new CreateTransactionRequest(
            new DateOnly(2026, 12, 1), 12m, "Colruyt", TransactionType.Expense, seed.Food.Id, seed.Groceries.Id));

        // Act
        var badCreate = await service.CreateTransactionAsync(seed.UserId, new CreateTransactionRequest(
            new DateOnly(2026, 12, 1), 12m, "Colruyt", TransactionType.Expense, seed.Groceries.Id));
        var badUpdate = await service.UpdateTransactionAsync(seed.UserId, created.Value!.Id, new UpdateTransactionRequest(
            new DateOnly(2026, 12, 1), 12m, "Colruyt", TransactionType.Expense, seed.Groceries.Id));

        // Assert
        created.IsSuccess.Should().BeTrue();
        created.Value.CategoryName.Should().Be("Food");
        created.Value.SubcategoryName.Should().Be("Groceries");
        badCreate.ErrorCode.Should().Be("NOT_A_MAIN_CATEGORY");
        badUpdate.ErrorCode.Should().Be("NOT_A_MAIN_CATEGORY");
    }
}
