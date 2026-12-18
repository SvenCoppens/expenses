using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class CategoryServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;
    private readonly ILogger<CategoryService> _logger = NullLogger<CategoryService>.Instance;

    public CategoryServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private CategoryService CreateSut() => new(_fixture.Factory, _logger);

    private static string CreateUserId() => $"user_{Guid.NewGuid():N}";

    #region 1. Category Creation & Hierarchy Tests

    [Fact]
    public async Task CreateCategoryAsync_WithValidParentRequest_CreatesAndReturnsParentCategory()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var request = new CreateCategoryRequest(
            Name: "Food & Dining",
            ParentCategoryId: null,
            ColorCode: "#FF5733",
            Icon: "utensils",
            DisplayOrder: 1
        );

        // Act
        var result = await sut.CreateCategoryAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Id.Should().NotBeEmpty();
        result.Value.Name.Should().Be("Food & Dining");
        result.Value.ParentCategoryId.Should().BeNull();
        result.Value.ColorCode.Should().Be("#FF5733");
        result.Value.Icon.Should().Be("utensils");
        result.Value.DisplayOrder.Should().Be(1);
        result.Value.Subcategories.Should().BeEmpty();

        await using var context = await _fixture.CreateContextAsync();
        var entity = await context.Categories.FirstOrDefaultAsync(c => c.Id == result.Value.Id);
        entity.Should().NotBeNull();
        entity!.UserId.Should().Be(userId);
        entity.Name.Should().Be("Food & Dining");
        entity.ParentCategoryId.Should().BeNull();
    }

    [Fact]
    public async Task CreateCategoryAsync_WithValidSubcategoryRequest_CreatesAndReturnsSubcategoryUnderParent()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var parentResult = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Food & Dining"));
        parentResult.IsSuccess.Should().BeTrue();
        var parentId = parentResult.Value!.Id;

        var subcategoryRequest = new CreateCategoryRequest(
            Name: "Groceries",
            ParentCategoryId: parentId,
            ColorCode: "#33FF57",
            Icon: "shopping-cart",
            DisplayOrder: 2
        );

        // Act
        var result = await sut.CreateCategoryAsync(userId, subcategoryRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Id.Should().NotBeEmpty();
        result.Value.Name.Should().Be("Groceries");
        result.Value.ParentCategoryId.Should().Be(parentId);
        result.Value.ColorCode.Should().Be("#33FF57");
        result.Value.Icon.Should().Be("shopping-cart");
        result.Value.DisplayOrder.Should().Be(2);

        await using var context = await _fixture.CreateContextAsync();
        var subcategoryEntity = await context.Categories.FirstOrDefaultAsync(c => c.Id == result.Value.Id);
        subcategoryEntity.Should().NotBeNull();
        subcategoryEntity!.ParentCategoryId.Should().Be(parentId);
        subcategoryEntity.UserId.Should().Be(userId);
    }

    [Fact]
    public async Task CreateCategoryAsync_WhenParentCategoryDoesNotExist_ReturnsParentNotFoundFailure()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var nonExistentParentId = Guid.NewGuid();
        var request = new CreateCategoryRequest(
            Name: "Groceries",
            ParentCategoryId: nonExistentParentId
        );

        // Act
        var result = await sut.CreateCategoryAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("PARENT_NOT_FOUND");
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();

        await using var context = await _fixture.CreateContextAsync();
        var exists = await context.Categories.AnyAsync(c => c.Name == "Groceries" && c.UserId == userId);
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task CreateCategoryAsync_WhenParentIsAlreadySubcategory_FailsWithMaxDepthExceeded()
    {
        // Arrange (Depth 1: Parent -> Depth 2: Subcategory)
        var sut = CreateSut();
        var userId = CreateUserId();
        var parentResult = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Utilities"));
        var parentId = parentResult.Value!.Id;

        var subcategoryResult = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Electricity", ParentCategoryId: parentId));
        var subcategoryId = subcategoryResult.Value!.Id;

        // Act: Attempt to create a 3rd level child under "Electricity"
        var level3Request = new CreateCategoryRequest("Power Grid Fee", ParentCategoryId: subcategoryId);
        var result = await sut.CreateCategoryAsync(userId, level3Request);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MAX_DEPTH_EXCEEDED");
        result.ErrorMessage.Should().Contain("2 levels deep");

        await using var context = await _fixture.CreateContextAsync();
        var exists = await context.Categories.AnyAsync(c => c.Name == "Power Grid Fee" && c.UserId == userId);
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task CreateCategoryAsync_WithWhitespaceName_TrimsCategoryName()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var request = new CreateCategoryRequest(Name: "   Transportation   ");

        // Act
        var result = await sut.CreateCategoryAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("Transportation");

        await using var context = await _fixture.CreateContextAsync();
        var entity = await context.Categories.FirstOrDefaultAsync(c => c.Id == result.Value.Id);
        entity.Should().NotBeNull();
        entity!.Name.Should().Be("Transportation");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateCategoryAsync_WithEmptyOrWhitespaceName_ReturnsValidationFailure(string invalidName)
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var request = new CreateCategoryRequest(Name: invalidName);

        // Act
        var result = await sut.CreateCategoryAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    #endregion

    #region 2. Strict Per-User Isolation Tests

    [Fact]
    public async Task CreateCategoryAsync_WhenParentBelongsToDifferentUser_FailsWithParentNotFound()
    {
        // Arrange
        var sut = CreateSut();
        var userA = CreateUserId();
        var userB = CreateUserId();

        var userAParent = await sut.CreateCategoryAsync(userA, new CreateCategoryRequest("User A Food"));
        var userAParentId = userAParent.Value!.Id;

        // User B tries to use User A's parent
        var userBRequest = new CreateCategoryRequest("User B Subcategory", ParentCategoryId: userAParentId);

        // Act
        var result = await sut.CreateCategoryAsync(userB, userBRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("PARENT_NOT_FOUND");

        await using var context = await _fixture.CreateContextAsync();
        var exists = await context.Categories.AnyAsync(c => c.Name == "User B Subcategory" && c.UserId == userB);
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task GetCategoriesAsync_StrictlyIsolatesDataToSpecifiedUser()
    {
        // Arrange
        var sut = CreateSut();
        var userA = CreateUserId();
        var userB = CreateUserId();

        await sut.CreateCategoryAsync(userA, new CreateCategoryRequest("User A Category 1"));
        await sut.CreateCategoryAsync(userA, new CreateCategoryRequest("User A Category 2"));
        await sut.CreateCategoryAsync(userB, new CreateCategoryRequest("User B Secret Category"));

        // Act
        var resultA = await sut.GetCategoriesAsync(userA);
        var resultB = await sut.GetCategoriesAsync(userB);

        // Assert
        resultA.Should().NotBeNull();
        resultA.IsSuccess.Should().BeTrue();
        resultA.Value.Should().HaveCount(2);
        resultA.Value!.Select(c => c.Name).Should().Contain(["User A Category 1", "User A Category 2"]);
        resultA.Value.Select(c => c.Name).Should().NotContain("User B Secret Category");

        resultB.Should().NotBeNull();
        resultB.IsSuccess.Should().BeTrue();
        resultB.Value.Should().HaveCount(1);
        resultB.Value![0].Name.Should().Be("User B Secret Category");
    }

    [Fact]
    public async Task GetCategoryByIdAsync_WhenCategoryBelongsToDifferentUser_ReturnsNotFoundFailure()
    {
        // Arrange
        var sut = CreateSut();
        var userA = CreateUserId();
        var userB = CreateUserId();

        var userACategory = await sut.CreateCategoryAsync(userA, new CreateCategoryRequest("User A Category"));
        var categoryId = userACategory.Value!.Id;

        // Act: User B tries to fetch User A's category
        var result = await sut.GetCategoryByIdAsync(userB, categoryId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.Value.Should().BeNull();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task UpdateCategoryAsync_WhenCategoryBelongsToDifferentUser_ReturnsNotFoundFailureAndDoesNotMutate()
    {
        // Arrange
        var sut = CreateSut();
        var userA = CreateUserId();
        var userB = CreateUserId();

        var userACategory = await sut.CreateCategoryAsync(userA, new CreateCategoryRequest("Original User A Name"));
        var categoryId = userACategory.Value!.Id;

        var maliciousRequest = new UpdateCategoryRequest("Hacked Name", Necessity: null);

        // Act: User B tries to update User A's category
        var result = await sut.UpdateCategoryAsync(userB, categoryId, maliciousRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();

        await using var context = await _fixture.CreateContextAsync();
        var entity = await context.Categories.FirstOrDefaultAsync(c => c.Id == categoryId);
        entity.Should().NotBeNull();
        entity!.Name.Should().Be("Original User A Name");
        entity.UserId.Should().Be(userA);
    }

    [Fact]
    public async Task DeleteCategoryAsync_WhenCategoryBelongsToDifferentUser_ReturnsNotFoundFailureAndDoesNotDelete()
    {
        // Arrange
        var sut = CreateSut();
        var userA = CreateUserId();
        var userB = CreateUserId();

        var userACategory = await sut.CreateCategoryAsync(userA, new CreateCategoryRequest("User A Protected Category"));
        var categoryId = userACategory.Value!.Id;

        // Act: User B tries to delete User A's category
        var result = await sut.DeleteCategoryAsync(userB, categoryId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();

        await using var context = await _fixture.CreateContextAsync();
        var exists = await context.Categories.AnyAsync(c => c.Id == categoryId);
        exists.Should().BeTrue();
    }

    #endregion

    #region 3. Hierarchical Retrieval & Single Item Retrieval Tests

    [Fact]
    public async Task GetCategoriesAsync_WhenUserHasNoCategories_ReturnsEmptyList()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        // Act
        var result = await sut.GetCategoriesAsync(userId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task GetCategoriesAsync_ReturnsTwoTierHierarchicalTreeWithSubcategoriesNested()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        // Create 2 parent categories
        var food = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Food & Dining", DisplayOrder: 1));
        var housing = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Housing", DisplayOrder: 2));

        var foodId = food.Value!.Id;
        var housingId = housing.Value!.Id;

        // Create subcategories under Food
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Groceries", ParentCategoryId: foodId, DisplayOrder: 1));
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Restaurants", ParentCategoryId: foodId, DisplayOrder: 2));

        // Create subcategory under Housing
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Rent", ParentCategoryId: housingId, DisplayOrder: 1));

        // Act
        var result = await sut.GetCategoriesAsync(userId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.Should().HaveCount(2); // Only top-level parents at root

        var foodDto = result.Value!.First(c => c.Id == foodId);
        foodDto.Name.Should().Be("Food & Dining");
        foodDto.ParentCategoryId.Should().BeNull();
        foodDto.Subcategories.Should().HaveCount(2);
        foodDto.Subcategories.Select(s => s.Name).Should().ContainInOrder(["Groceries", "Restaurants"]);
        foodDto.Subcategories.Should().OnlyContain(s => s.ParentCategoryId == foodId);

        var housingDto = result.Value.First(c => c.Id == housingId);
        housingDto.Name.Should().Be("Housing");
        housingDto.ParentCategoryId.Should().BeNull();
        housingDto.Subcategories.Should().HaveCount(1);
        housingDto.Subcategories[0].Name.Should().Be("Rent");
        housingDto.Subcategories[0].ParentCategoryId.Should().Be(housingId);
    }

    [Fact]
    public async Task GetCategoriesAsync_OrdersCategoriesByDisplayOrderThenByName()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Zulu Category", DisplayOrder: 10));
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Beta Category", DisplayOrder: 5));
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Alpha Category", DisplayOrder: 5));

        // Act
        var result = await sut.GetCategoriesAsync(userId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.Should().HaveCount(3);

        var names = result.Value!.Select(c => c.Name).ToList();
        names[0].Should().Be("Alpha Category");
        names[1].Should().Be("Beta Category");
        names[2].Should().Be("Zulu Category");
    }

    [Fact]
    public async Task GetCategoryByIdAsync_WhenCategoryExists_ReturnsCategoryDtoWithSubcategories()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var parent = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Entertainment", ColorCode: "#123456", Icon: "film"));
        var parentId = parent.Value!.Id;

        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Cinema", ParentCategoryId: parentId));
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Streaming", ParentCategoryId: parentId));

        // Act
        var result = await sut.GetCategoryByIdAsync(userId, parentId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Id.Should().Be(parentId);
        result.Value.Name.Should().Be("Entertainment");
        result.Value.ColorCode.Should().Be("#123456");
        result.Value.Icon.Should().Be("film");
        result.Value.Subcategories.Should().HaveCount(2);
        result.Value.Subcategories.Select(s => s.Name).Should().Contain(["Cinema", "Streaming"]);
    }

    [Fact]
    public async Task GetCategoryByIdAsync_WhenCategoryDoesNotExist_ReturnsNotFoundFailure()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var nonExistentId = Guid.NewGuid();

        // Act
        var result = await sut.GetCategoryByIdAsync(userId, nonExistentId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.Value.Should().BeNull();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    #endregion

    #region 4. Update Category Tests

    [Fact]
    public async Task UpdateCategoryAsync_WithValidRequest_UpdatesCategoryPropertiesSuccessfully()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var created = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Health", ColorCode: "#111111", Icon: "medkit", DisplayOrder: 1));
        var categoryId = created.Value!.Id;

        var updateRequest = new UpdateCategoryRequest(
            Name: "Healthcare & Fitness",
            Necessity: null,
            ParentCategoryId: null,
            ColorCode: "#222222",
            Icon: "heart",
            DisplayOrder: 5
        );

        // Act
        var result = await sut.UpdateCategoryAsync(userId, categoryId, updateRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Id.Should().Be(categoryId);
        result.Value.Name.Should().Be("Healthcare & Fitness");
        result.Value.ColorCode.Should().Be("#222222");
        result.Value.Icon.Should().Be("heart");
        result.Value.DisplayOrder.Should().Be(5);

        await using var context = await _fixture.CreateContextAsync();
        var entity = await context.Categories.FirstOrDefaultAsync(c => c.Id == categoryId);
        entity.Should().NotBeNull();
        entity!.Name.Should().Be("Healthcare & Fitness");
        entity.ColorCode.Should().Be("#222222");
        entity.Icon.Should().Be("heart");
        entity.DisplayOrder.Should().Be(5);
    }

    [Fact]
    public async Task UpdateCategoryAsync_WhenCategoryDoesNotExist_ReturnsNotFoundFailure()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var nonExistentId = Guid.NewGuid();
        var request = new UpdateCategoryRequest("Updated Name", Necessity: null);

        // Act
        var result = await sut.UpdateCategoryAsync(userId, nonExistentId, request);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task UpdateCategoryAsync_WhenParentCategoryDoesNotExist_FailsWithParentNotFound()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var created = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Subcategory"));
        var categoryId = created.Value!.Id;

        var nonExistentParentId = Guid.NewGuid();
        var updateRequest = new UpdateCategoryRequest("Subcategory", Necessity: null, ParentCategoryId: nonExistentParentId);

        // Act
        var result = await sut.UpdateCategoryAsync(userId, categoryId, updateRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("PARENT_NOT_FOUND");
    }

    [Fact]
    public async Task UpdateCategoryAsync_WhenTargetParentIsAlreadySubcategory_FailsWithMaxDepthExceeded()
    {
        // Arrange: Parent (Depth 1) -> Subcategory1 (Depth 2), Category2 (Root)
        var sut = CreateSut();
        var userId = CreateUserId();

        var root = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Root"));
        var sub1 = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Sub1", ParentCategoryId: root.Value!.Id));
        var cat2 = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Cat2"));

        // Act: Attempt to update Cat2 to have Sub1 as parent (which would be depth 3)
        var updateRequest = new UpdateCategoryRequest("Cat2", Necessity: null, ParentCategoryId: sub1.Value!.Id);
        var result = await sut.UpdateCategoryAsync(userId, cat2.Value!.Id, updateRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MAX_DEPTH_EXCEEDED");
    }

    [Fact]
    public async Task UpdateCategoryAsync_WhenCategoryHasSubcategoriesAndAttemptingToSetParent_FailsWithMaxDepthExceeded()
    {
        // Arrange: ParentA has SubA. We also have ParentB.
        // Attempting to make ParentA a child of ParentB would make SubA a 3rd-level child.
        var sut = CreateSut();
        var userId = CreateUserId();

        var parentA = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Parent A"));
        var parentAId = parentA.Value!.Id;
        await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Sub A", ParentCategoryId: parentAId));

        var parentB = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Parent B"));
        var parentBId = parentB.Value!.Id;

        // Act: Attempt to set ParentB as parent of ParentA
        var updateRequest = new UpdateCategoryRequest("Parent A", Necessity: null, ParentCategoryId: parentBId);
        var result = await sut.UpdateCategoryAsync(userId, parentAId, updateRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MAX_DEPTH_EXCEEDED");
    }

    [Fact]
    public async Task UpdateCategoryAsync_WhenSettingSelfAsParent_ReturnsFailure()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var created = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Self Category"));
        var categoryId = created.Value!.Id;

        var selfParentRequest = new UpdateCategoryRequest("Self Category", Necessity: null, ParentCategoryId: categoryId);

        // Act
        var result = await sut.UpdateCategoryAsync(userId, categoryId, selfParentRequest);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    #endregion

    #region 5. Delete Category Tests

    [Fact]
    public async Task DeleteCategoryAsync_WhenCategoryExistsWithoutDependencies_DeletesSuccessfully()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var created = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Temporary Category"));
        var categoryId = created.Value!.Id;

        // Act
        var result = await sut.DeleteCategoryAsync(userId, categoryId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();

        await using var context = await _fixture.CreateContextAsync();
        var exists = await context.Categories.AnyAsync(c => c.Id == categoryId);
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task DeleteCategoryAsync_WhenParentCategoryDeleted_CascadesDeleteToSubcategories()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var parent = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Parent To Delete"));
        var parentId = parent.Value!.Id;

        var sub1 = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Child 1", ParentCategoryId: parentId));
        var sub2 = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Child 2", ParentCategoryId: parentId));

        var sub1Id = sub1.Value!.Id;
        var sub2Id = sub2.Value!.Id;

        // Act: Delete parent category
        var result = await sut.DeleteCategoryAsync(userId, parentId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeTrue();

        await using var context = await _fixture.CreateContextAsync();
        var parentExists = await context.Categories.AnyAsync(c => c.Id == parentId);
        var sub1Exists = await context.Categories.AnyAsync(c => c.Id == sub1Id);
        var sub2Exists = await context.Categories.AnyAsync(c => c.Id == sub2Id);

        parentExists.Should().BeFalse();
        sub1Exists.Should().BeFalse();
        sub2Exists.Should().BeFalse();
    }

    [Fact]
    public async Task DeleteCategoryAsync_WhenCategoryDoesNotExist_ReturnsNotFoundFailure()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();
        var nonExistentId = Guid.NewGuid();

        // Act
        var result = await sut.DeleteCategoryAsync(userId, nonExistentId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task DeleteCategoryAsync_WhenCategoryHasAssociatedTransactions_FailsAndPreservesCategory()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        var category = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Transactions Category"));
        var categoryId = category.Value!.Id;

        // Seed a transaction directly in the database linked to this category
        await using (var context = await _fixture.CreateContextAsync())
        {
            context.Transactions.Add(new Transaction
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CategoryId = categoryId,
                Amount = 89.99m,
                Description = "Restaurant Bill",
                Type = TransactionType.Expense,
                Date = DateOnly.FromDateTime(DateTime.UtcNow),
                CreatedAtUtc = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        // Act
        var result = await sut.DeleteCategoryAsync(userId, categoryId);

        // Assert
        result.Should().NotBeNull();
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();

        // Verify category is still present in the database
        await using (var verifyContext = await _fixture.CreateContextAsync())
        {
            var exists = await verifyContext.Categories.AnyAsync(c => c.Id == categoryId);
            exists.Should().BeTrue();
        }
    }

    #endregion

    #region Move Subcategory Tests

    private sealed record MoveSeed(string UserId, Category Food, Category Frieten, Category Groceries, Category FastFood);

    /// <summary>Food (Frieten, Groceries) and FastFood (Burgers); transactions and rules on Food/Frieten and Food/Groceries.</summary>
    private async Task<MoveSeed> SeedMoveScenarioAsync()
    {
        var userId = CreateUserId();
        var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
        var frieten = new Category { UserId = userId, Name = "Frieten", ParentCategoryId = food.Id, DisplayOrder = 1 };
        var groceries = new Category { UserId = userId, Name = "Groceries", ParentCategoryId = food.Id, DisplayOrder = 2 };
        var fastFood = new Category { UserId = userId, Name = "FastFood", DisplayOrder = 2 };
        var burgers = new Category { UserId = userId, Name = "Burgers", ParentCategoryId = fastFood.Id, DisplayOrder = 4 };

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
        ctx.Categories.AddRange(food, frieten, groceries, fastFood, burgers);
        ctx.Transactions.AddRange(
            new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 1), Amount = 6.50m, Description = "Frituur 1", Type = TransactionType.Expense, CategoryId = food.Id, SubcategoryId = frieten.Id },
            new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 2), Amount = 7.20m, Description = "Frituur 2", Type = TransactionType.Expense, CategoryId = food.Id, SubcategoryId = frieten.Id },
            new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 3), Amount = 40m, Description = "Colruyt", Type = TransactionType.Expense, CategoryId = food.Id, SubcategoryId = groceries.Id },
            new Transaction { UserId = userId, Date = new DateOnly(2026, 12, 4), Amount = 12m, Description = "Food only", Type = TransactionType.Expense, CategoryId = food.Id });
        ctx.CategoryRules.AddRange(
            new CategoryRule { UserId = userId, Name = "Frituur", Priority = 1, Conditions = TestRules.Include("Frituur"), CategoryId = food.Id, SubcategoryId = frieten.Id },
            new CategoryRule { UserId = userId, Name = "Colruyt", Priority = 2, Conditions = TestRules.Include("Colruyt"), CategoryId = food.Id, SubcategoryId = groceries.Id });
        await ctx.SaveChangesAsync();

        return new MoveSeed(userId, food, frieten, groceries, fastFood);
    }

    [Fact]
    public async Task MoveSubcategoryAsync_MovesSubcategoryWithItsTransactionsAndRules()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();
        var sut = CreateSut();

        // Act
        var result = await sut.MoveSubcategoryAsync(seed.UserId, seed.Frieten.Id, seed.FastFood.Id);

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.TransactionsMoved.Should().Be(2);
        result.Value.RulesMoved.Should().Be(1);
        result.Value.OldParentName.Should().Be("Food");
        result.Value.NewParentName.Should().Be("FastFood");
        result.Value.Subcategory.ParentCategoryId.Should().Be(seed.FastFood.Id);

        await using var verify = await _fixture.Factory.CreateDbContextAsync();
        var frieten = await verify.Categories.AsNoTracking().SingleAsync(c => c.Id == seed.Frieten.Id);
        frieten.ParentCategoryId.Should().Be(seed.FastFood.Id);
        frieten.DisplayOrder.Should().Be(5, "it is placed after the existing subcategories of the new parent");

        var transactions = await verify.Transactions.AsNoTracking().Where(t => t.UserId == seed.UserId).ToListAsync();
        transactions.Where(t => t.SubcategoryId == seed.Frieten.Id)
            .Should().HaveCount(2).And.OnlyContain(t => t.CategoryId == seed.FastFood.Id);
        transactions.Single(t => t.Description == "Colruyt").CategoryId.Should().Be(seed.Food.Id, "other subcategories are untouched");
        transactions.Single(t => t.Description == "Food only").CategoryId.Should().Be(seed.Food.Id);

        var rules = await verify.CategoryRules.AsNoTracking().Where(r => r.UserId == seed.UserId).ToListAsync();
        rules.Single(r => r.Name == "Frituur").CategoryId.Should().Be(seed.FastFood.Id);
        rules.Single(r => r.Name == "Frituur").SubcategoryId.Should().Be(seed.Frieten.Id);
        rules.Single(r => r.Name == "Colruyt").CategoryId.Should().Be(seed.Food.Id);
    }

    [Fact]
    public async Task MoveSubcategoryAsync_WhenTargetHasSubcategoryWithSameName_FailsAndChangesNothing()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(new Category { UserId = seed.UserId, Name = "frieten", ParentCategoryId = seed.FastFood.Id });
            await ctx.SaveChangesAsync();
        }

        // Act
        var result = await CreateSut().MoveSubcategoryAsync(seed.UserId, seed.Frieten.Id, seed.FastFood.Id);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("DUPLICATE_NAME");

        await using var verify = await _fixture.Factory.CreateDbContextAsync();
        (await verify.Categories.AsNoTracking().SingleAsync(c => c.Id == seed.Frieten.Id)).ParentCategoryId.Should().Be(seed.Food.Id);
        (await verify.Transactions.AsNoTracking().Where(t => t.SubcategoryId == seed.Frieten.Id).Select(t => t.CategoryId).ToListAsync())
            .Should().OnlyContain(id => id == seed.Food.Id);
    }

    [Fact]
    public async Task MoveSubcategoryAsync_InvalidRequests_ReturnFailure()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();
        var sut = CreateSut();

        // Act & Assert
        (await sut.MoveSubcategoryAsync(seed.UserId, seed.Food.Id, seed.FastFood.Id)).ErrorCode.Should().Be("NOT_A_SUBCATEGORY");
        (await sut.MoveSubcategoryAsync(seed.UserId, seed.Frieten.Id, seed.Groceries.Id)).ErrorCode.Should().Be("MAX_DEPTH_EXCEEDED");
        (await sut.MoveSubcategoryAsync(seed.UserId, seed.Frieten.Id, seed.Food.Id)).ErrorCode.Should().Be("SAME_PARENT");
        (await sut.MoveSubcategoryAsync(seed.UserId, seed.Frieten.Id, Guid.NewGuid())).ErrorCode.Should().Be("PARENT_NOT_FOUND");
        (await sut.MoveSubcategoryAsync(seed.UserId, Guid.NewGuid(), seed.FastFood.Id)).ErrorCode.Should().Be("CATEGORY_NOT_FOUND");
    }

    [Fact]
    public async Task MoveMainCategoryUnderAsync_MakesItASubcategoryAndLiftsItsSubcategories()
    {
        // Arrange: move Food (Frieten, Groceries) under FastFood (Burgers)
        var seed = await SeedMoveScenarioAsync();

        // Act
        var result = await CreateSut().MoveMainCategoryUnderAsync(seed.UserId, seed.Food.Id, seed.FastFood.Id);

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.NewParentName.Should().Be("FastFood");
        result.Value.LiftedSubcategoryNames.Should().Equal("Frieten", "Groceries");
        result.Value.TransactionsMoved.Should().Be(4);
        result.Value.RulesMoved.Should().Be(2);

        await using var verify = await _fixture.Factory.CreateDbContextAsync();
        var categories = await verify.Categories.AsNoTracking().Where(c => c.UserId == seed.UserId).ToListAsync();
        categories.Where(c => c.ParentCategoryId == null).Select(c => c.Name).Should().Equal("FastFood");
        categories.Where(c => c.ParentCategoryId == seed.FastFood.Id).OrderBy(c => c.DisplayOrder).Select(c => (c.Name, c.DisplayOrder))
            .Should().Equal(("Burgers", 4), ("Food", 5), ("Frieten", 6), ("Groceries", 7));

        var transactions = await verify.Transactions.AsNoTracking().Where(t => t.UserId == seed.UserId).ToListAsync();
        transactions.Should().OnlyContain(t => t.CategoryId == seed.FastFood.Id);
        transactions.Where(t => t.Description.StartsWith("Frituur")).Should().OnlyContain(t => t.SubcategoryId == seed.Frieten.Id);
        transactions.Single(t => t.Description == "Colruyt").SubcategoryId.Should().Be(seed.Groceries.Id);
        transactions.Single(t => t.Description == "Food only").SubcategoryId.Should().Be(seed.Food.Id, "a transaction with only the old main category now uses it as subcategory");

        var rules = await verify.CategoryRules.AsNoTracking().Where(r => r.UserId == seed.UserId).ToListAsync();
        rules.Should().OnlyContain(r => r.CategoryId == seed.FastFood.Id);
        rules.Single(r => r.Name == "Frituur").SubcategoryId.Should().Be(seed.Frieten.Id);
        rules.Single(r => r.Name == "Colruyt").SubcategoryId.Should().Be(seed.Groceries.Id);
    }

    [Fact]
    public async Task MoveMainCategoryUnderAsync_RuleOnMainCategoryOnly_GetsItAsSubcategory()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.CategoryRules.Add(new CategoryRule { UserId = seed.UserId, Name = "Any food", Priority = 3, Conditions = TestRules.Include("food"), CategoryId = seed.Food.Id });
            await ctx.SaveChangesAsync();
        }

        // Act
        var result = await CreateSut().MoveMainCategoryUnderAsync(seed.UserId, seed.Food.Id, seed.FastFood.Id);

        // Assert
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        await using var verify = await _fixture.Factory.CreateDbContextAsync();
        var rule = await verify.CategoryRules.AsNoTracking().SingleAsync(r => r.UserId == seed.UserId && r.Name == "Any food");
        rule.CategoryId.Should().Be(seed.FastFood.Id);
        rule.SubcategoryId.Should().Be(seed.Food.Id);
    }

    [Theory]
    [InlineData("Food")]      // the moved category itself clashes
    [InlineData("groceries")] // one of its lifted subcategories clashes (case-insensitive)
    public async Task MoveMainCategoryUnderAsync_NameClashUnderTarget_FailsAndChangesNothing(string clashingName)
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(new Category { UserId = seed.UserId, Name = clashingName, ParentCategoryId = seed.FastFood.Id });
            await ctx.SaveChangesAsync();
        }

        // Act
        var result = await CreateSut().MoveMainCategoryUnderAsync(seed.UserId, seed.Food.Id, seed.FastFood.Id);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("DUPLICATE_NAME");

        await using var verify = await _fixture.Factory.CreateDbContextAsync();
        (await verify.Categories.AsNoTracking().SingleAsync(c => c.Id == seed.Food.Id)).ParentCategoryId.Should().BeNull();
        (await verify.Categories.AsNoTracking().SingleAsync(c => c.Id == seed.Frieten.Id)).ParentCategoryId.Should().Be(seed.Food.Id);
        (await verify.Transactions.AsNoTracking().Where(t => t.UserId == seed.UserId).Select(t => t.CategoryId).ToListAsync())
            .Should().OnlyContain(id => id == seed.Food.Id);
    }

    [Fact]
    public async Task MoveMainCategoryUnderAsync_InvalidRequests_ReturnFailure()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();
        var sut = CreateSut();

        // Act & Assert
        (await sut.MoveMainCategoryUnderAsync(seed.UserId, seed.Food.Id, seed.Food.Id)).ErrorCode.Should().Be("INVALID_PARENT");
        (await sut.MoveMainCategoryUnderAsync(seed.UserId, seed.Frieten.Id, seed.FastFood.Id)).ErrorCode.Should().Be("NOT_A_MAIN_CATEGORY");
        (await sut.MoveMainCategoryUnderAsync(seed.UserId, seed.FastFood.Id, seed.Groceries.Id)).ErrorCode.Should().Be("MAX_DEPTH_EXCEEDED");
        (await sut.MoveMainCategoryUnderAsync(seed.UserId, seed.Food.Id, Guid.NewGuid())).ErrorCode.Should().Be("PARENT_NOT_FOUND");
        (await sut.MoveMainCategoryUnderAsync(CreateUserId(), seed.Food.Id, seed.FastFood.Id)).ErrorCode.Should().Be("CATEGORY_NOT_FOUND");
    }

    [Fact]
    public async Task MoveSubcategoryAsync_OtherUsersCategories_AreNotFound()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();

        // Act
        var result = await CreateSut().MoveSubcategoryAsync(CreateUserId(), seed.Frieten.Id, seed.FastFood.Id);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CATEGORY_NOT_FOUND");
    }

    #endregion

    #region Delete And Uncategorize Tests

    [Fact]
    public async Task DeleteCategoryAndUncategorizeAsync_MainCategory_UncategorizesTransactionsAndRemovesRules()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();

        // Act
        var result = await CreateSut().DeleteCategoryAndUncategorizeAsync(seed.UserId, seed.Food.Id);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.CategoryName.Should().Be("Food");
        result.Value.TransactionsUncategorized.Should().Be(4);
        result.Value.RulesDeleted.Should().Be(2);

        await using var ctx = await _fixture.CreateContextAsync();
        var transactions = await ctx.Transactions.Where(t => t.UserId == seed.UserId).ToListAsync();
        transactions.Should().HaveCount(4).And.OnlyContain(t => t.CategoryId == null && t.SubcategoryId == null);
        (await ctx.Categories.Where(c => c.UserId == seed.UserId).Select(c => c.Name).ToListAsync())
            .Should().BeEquivalentTo("FastFood", "Burgers");
        (await ctx.CategoryRules.CountAsync(r => r.UserId == seed.UserId)).Should().Be(0);
    }

    [Fact]
    public async Task DeleteCategoryAndUncategorizeAsync_Subcategory_KeepsMainCategoryOnTransactionsAndRules()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();

        // Act
        var result = await CreateSut().DeleteCategoryAndUncategorizeAsync(seed.UserId, seed.Frieten.Id);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.TransactionsUncategorized.Should().Be(2);
        result.Value.RulesDeleted.Should().Be(0);

        await using var ctx = await _fixture.CreateContextAsync();
        var frituur = await ctx.Transactions.Where(t => t.UserId == seed.UserId && t.Description.StartsWith("Frituur")).ToListAsync();
        frituur.Should().HaveCount(2).And.OnlyContain(t => t.CategoryId == seed.Food.Id && t.SubcategoryId == null);
        var colruyt = await ctx.Transactions.SingleAsync(t => t.UserId == seed.UserId && t.Description == "Colruyt");
        colruyt.SubcategoryId.Should().Be(seed.Groceries.Id);

        var frituurRule = await ctx.CategoryRules.SingleAsync(r => r.UserId == seed.UserId && r.Name == "Frituur");
        frituurRule.CategoryId.Should().Be(seed.Food.Id);
        frituurRule.SubcategoryId.Should().BeNull();
    }

    [Fact]
    public async Task DeleteCategoryAndUncategorizeAsync_OtherUsersCategory_IsNotFound()
    {
        // Arrange
        var seed = await SeedMoveScenarioAsync();

        // Act
        var result = await CreateSut().DeleteCategoryAndUncategorizeAsync(CreateUserId(), seed.Food.Id);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("CATEGORY_NOT_FOUND");
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.Categories.AnyAsync(c => c.Id == seed.Food.Id)).Should().BeTrue();
    }

    #endregion

    #region Essential vs. Discretionary Tests

    private async Task<SpendingNecessity?> GetStoredNecessityAsync(Guid categoryId)
    {
        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        return await ctx.Categories.Where(c => c.Id == categoryId).Select(c => c.Necessity).SingleAsync();
    }

    /// <summary>
    /// Housing (Essential) with Rent (inherit) and Furniture (Discretionary override); Leisure (Discretionary) with Gym (inherit).
    /// </summary>
    private async Task<(string UserId, Category Housing, Category Rent, Category Furniture, Category Leisure, Category Gym)> SeedNecessityScenarioAsync()
    {
        var userId = CreateUserId();
        var housing = new Category { UserId = userId, Name = "Housing", DisplayOrder = 1, Necessity = SpendingNecessity.Essential };
        var rent = new Category { UserId = userId, Name = "Rent", ParentCategoryId = housing.Id, DisplayOrder = 1 };
        var furniture = new Category { UserId = userId, Name = "Furniture", ParentCategoryId = housing.Id, DisplayOrder = 2, Necessity = SpendingNecessity.Discretionary };
        var leisure = new Category { UserId = userId, Name = "Leisure", DisplayOrder = 2, Necessity = SpendingNecessity.Discretionary };
        var gym = new Category { UserId = userId, Name = "Gym", ParentCategoryId = leisure.Id, DisplayOrder = 1 };

        await using var ctx = await _fixture.Factory.CreateDbContextAsync();
        ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
        ctx.Categories.AddRange(housing, rent, furniture, leisure, gym);
        await ctx.SaveChangesAsync();

        return (userId, housing, rent, furniture, leisure, gym);
    }

    [Fact]
    public async Task CreateCategoryAsync_WithoutNecessity_MainIsDiscretionaryAndSubcategoryInherits()
    {
        // Arrange
        var sut = CreateSut();
        var userId = CreateUserId();

        // Act
        var main = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Energy", Necessity: SpendingNecessity.Essential));
        var plainMain = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Hobbies"));
        var sub = await sut.CreateCategoryAsync(userId, new CreateCategoryRequest("Electricity", ParentCategoryId: main.Value!.Id));

        // Assert
        plainMain.Value!.Necessity.Should().Be(SpendingNecessity.Discretionary);
        plainMain.Value.EffectiveNecessity.Should().Be(SpendingNecessity.Discretionary);
        sub.Value!.Necessity.Should().BeNull();
        sub.Value.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        (await GetStoredNecessityAsync(plainMain.Value.Id)).Should().Be(SpendingNecessity.Discretionary);
        (await GetStoredNecessityAsync(sub.Value.Id)).Should().BeNull();
    }

    [Fact]
    public async Task CreateCategoryAsync_WithUnknownNecessity_ReturnsFailure()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        var result = await sut.CreateCategoryAsync(CreateUserId(), new CreateCategoryRequest("X", Necessity: (SpendingNecessity)5));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_NECESSITY");
    }

    [Fact]
    public async Task GetCategoriesAsync_ReturnsRawAndEffectiveNecessity()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();

        // Act
        var result = await CreateSut().GetCategoriesAsync(seed.UserId);

        // Assert
        var housing = result.Value!.Single(c => c.Id == seed.Housing.Id);
        housing.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        var rent = housing.Subcategories.Single(s => s.Id == seed.Rent.Id);
        rent.Necessity.Should().BeNull();
        rent.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        var furniture = housing.Subcategories.Single(s => s.Id == seed.Furniture.Id);
        furniture.Necessity.Should().Be(SpendingNecessity.Discretionary);
        furniture.EffectiveNecessity.Should().Be(SpendingNecessity.Discretionary);
    }

    [Fact]
    public async Task UpdateCategoryAsync_MainWithNullNecessity_KeepsItsValue()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();

        // Act
        var result = await CreateSut().UpdateCategoryAsync(seed.UserId, seed.Housing.Id, new UpdateCategoryRequest("Housing", Necessity: null));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Necessity.Should().Be(SpendingNecessity.Essential);
        (await GetStoredNecessityAsync(seed.Housing.Id)).Should().Be(SpendingNecessity.Essential);
    }

    [Fact]
    public async Task UpdateCategoryAsync_SubcategoryValues_OverrideAndInherit()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();
        var sut = CreateSut();

        // Act
        var toInherit = await sut.UpdateCategoryAsync(seed.UserId, seed.Furniture.Id,
            new UpdateCategoryRequest("Furniture", Necessity: null, ParentCategoryId: seed.Housing.Id));
        var toOverride = await sut.UpdateCategoryAsync(seed.UserId, seed.Gym.Id,
            new UpdateCategoryRequest("Gym", Necessity: SpendingNecessity.Essential, ParentCategoryId: seed.Leisure.Id));

        // Assert
        toInherit.Value!.Necessity.Should().BeNull();
        toInherit.Value.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        toOverride.Value!.Necessity.Should().Be(SpendingNecessity.Essential);
        toOverride.Value.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        (await GetStoredNecessityAsync(seed.Furniture.Id)).Should().BeNull();
        (await GetStoredNecessityAsync(seed.Gym.Id)).Should().Be(SpendingNecessity.Essential);
    }

    [Fact]
    public async Task UpdateCategoryAsync_PromotingInheritingSubcategoryToMain_KeepsItsEffectiveValue()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();

        // Act: Rent (inherits Essential) becomes a main category.
        var result = await CreateSut().UpdateCategoryAsync(seed.UserId, seed.Rent.Id,
            new UpdateCategoryRequest("Rent", Necessity: null, ParentCategoryId: null));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Necessity.Should().Be(SpendingNecessity.Essential);
        (await GetStoredNecessityAsync(seed.Rent.Id)).Should().Be(SpendingNecessity.Essential);
    }

    [Fact]
    public async Task UpdateCategoryAsync_WithUnknownNecessity_ReturnsFailure()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();

        // Act
        var result = await CreateSut().UpdateCategoryAsync(seed.UserId, seed.Housing.Id,
            new UpdateCategoryRequest("Housing", Necessity: (SpendingNecessity)9));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_NECESSITY");
    }

    [Fact]
    public async Task MoveSubcategoryAsync_OverrideStaysAndInheritFollowsNewParent()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();
        var sut = CreateSut();

        // Act
        var movedOverride = await sut.MoveSubcategoryAsync(seed.UserId, seed.Furniture.Id, seed.Leisure.Id);
        var movedInherit = await sut.MoveSubcategoryAsync(seed.UserId, seed.Rent.Id, seed.Leisure.Id);

        // Assert
        movedOverride.Value!.Subcategory.Necessity.Should().Be(SpendingNecessity.Discretionary);
        (await GetStoredNecessityAsync(seed.Furniture.Id)).Should().Be(SpendingNecessity.Discretionary);
        movedInherit.Value!.Subcategory.Necessity.Should().BeNull();
        movedInherit.Value.Subcategory.EffectiveNecessity.Should().Be(SpendingNecessity.Discretionary);
        (await GetStoredNecessityAsync(seed.Rent.Id)).Should().BeNull();
    }

    [Fact]
    public async Task MoveMainCategoryUnderAsync_DifferentValue_MovedCategoryAndLiftedSubcategoriesKeepTheirEffectiveValue()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();

        // Act: Housing (Essential) moves under Leisure (Discretionary).
        var result = await CreateSut().MoveMainCategoryUnderAsync(seed.UserId, seed.Housing.Id, seed.Leisure.Id);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Category.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        (await GetStoredNecessityAsync(seed.Housing.Id)).Should().Be(SpendingNecessity.Essential);   // override
        (await GetStoredNecessityAsync(seed.Rent.Id)).Should().Be(SpendingNecessity.Essential);      // was inherit, now override
        (await GetStoredNecessityAsync(seed.Furniture.Id)).Should().BeNull();                        // equals new parent: inherit
    }

    [Fact]
    public async Task MoveMainCategoryUnderAsync_SameValue_BecomesInherit()
    {
        // Arrange
        var seed = await SeedNecessityScenarioAsync();
        var sut = CreateSut();
        var other = await sut.CreateCategoryAsync(seed.UserId, new CreateCategoryRequest("Utilities", Necessity: SpendingNecessity.Essential));

        // Act: Utilities (Essential) moves under Housing (Essential).
        var result = await sut.MoveMainCategoryUnderAsync(seed.UserId, other.Value!.Id, seed.Housing.Id);

        // Assert
        result.IsSuccess.Should().BeTrue();
        (await GetStoredNecessityAsync(other.Value.Id)).Should().BeNull();
        result.Value!.Category.EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
    }

    #endregion
}
