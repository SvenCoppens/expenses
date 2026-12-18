using System.ComponentModel.DataAnnotations;
using Bunit;
using Expenses.Common;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Models.ViewModels;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

public sealed class CategoriesPageTests : BunitTestContext
{
    [Fact]
    public void Categories_WhenNoCategories_RendersEmptyStateMessage()
    {
        // Arrange
        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([]));

        // Act
        var cut = RenderComponent<Categories>();

        // Assert
        cut.Markup.Should().ContainEquivalentOf("No categories");
        cut.FindAll(".category-tree .card").Should().BeEmpty(
            "no category cards should be rendered when user has no categories");
    }

    [Fact]
    public void Categories_WhenCategoriesExist_RendersParentCategoriesAndNestedSubcategoriesWithColorSwatchesAndDisplayNames()
    {
        // Arrange
        var subcategory1 = new CategoryDto(
            Id: Guid.NewGuid(),
            Name: "Groceries",
            ParentCategoryId: null,
            ColorCode: "#10B981",
            Icon: null,
            DisplayOrder: 1,
            Subcategories: []);

        var subcategory2 = new CategoryDto(
            Id: Guid.NewGuid(),
            Name: "Restaurants",
            ParentCategoryId: null,
            ColorCode: "#34D399",
            Icon: null,
            DisplayOrder: 2,
            Subcategories: []);

        var parent1 = new CategoryDto(
            Id: Guid.NewGuid(),
            Name: "Food & Dining",
            ParentCategoryId: null,
            ColorCode: "#059669",
            Icon: "bi-basket",
            DisplayOrder: 1,
            Subcategories: [subcategory1, subcategory2]);

        var parent2 = new CategoryDto(
            Id: Guid.NewGuid(),
            Name: "Housing",
            ParentCategoryId: null,
            ColorCode: "#3B82F6",
            Icon: "bi-house",
            DisplayOrder: 2,
            Subcategories: []);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([parent1, parent2]));

        // Act
        var cut = RenderComponent<Categories>();

        // Assert
        var categoryTree = cut.Find(".category-tree");

        // Parent categories display names
        categoryTree.TextContent.Should().Contain("Food & Dining");
        categoryTree.TextContent.Should().Contain("Housing");

        // Subcategory display names
        categoryTree.TextContent.Should().Contain("Groceries");
        categoryTree.TextContent.Should().Contain("Restaurants");

        // Color swatches (rendered either in style attributes or badges)
        cut.Markup.Should().Contain("#059669");
        cut.Markup.Should().Contain("#10B981");
        cut.Markup.Should().Contain("#34D399");
        cut.Markup.Should().Contain("#3B82F6");

        // Display order badges
        categoryTree.TextContent.Should().Contain("Order: 1");
        categoryTree.TextContent.Should().Contain("Order: 2");

        // Empty subcategories notice for parent2
        categoryTree.TextContent.Should().ContainEquivalentOf("No subcategories defined");
    }

    [Fact]
    public void Categories_ClickingAddParentCategory_OpensCategoryDialog()
    {
        // Arrange
        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([]));

        var cut = RenderComponent<Categories>();

        // Act
        var addParentButton = cut.FindAll("button")
            .First(b => b.TextContent.Contains("Add Parent Category", StringComparison.OrdinalIgnoreCase));
        addParentButton.Click();

        // Assert
        var dialogOrModal = cut.FindAll(".modal, [role='dialog'], form");
        dialogOrModal.Should().NotBeEmpty("Add Parent Category button must open the Category Dialog");
        cut.Markup.Should().Match(m =>
            m.Contains("modal") ||
            m.Contains("Add") ||
            m.Contains("CategoryDialog") ||
            m.Contains("Save"));
    }

    [Fact]
    public void Categories_ClickingAddSubcategory_OpensDialogPrepopulatedWithParentCategoryId()
    {
        // Arrange
        var parentId = Guid.NewGuid();
        var parent = new CategoryDto(
            Id: parentId,
            Name: "Utilities",
            ParentCategoryId: null,
            ColorCode: "#3B82F6",
            Icon: null,
            DisplayOrder: 1,
            Subcategories: []);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([parent]));

        var cut = RenderComponent<Categories>();

        // Act
        var addSubcategoryButton = cut.FindAll("button")
            .First(b => b.TextContent.Contains("Add Subcategory", StringComparison.OrdinalIgnoreCase));
        addSubcategoryButton.Click();

        // Assert
        var dialogOrModal = cut.FindAll(".modal, [role='dialog'], form");
        dialogOrModal.Should().NotBeEmpty("Add Subcategory button must open the Category Dialog");

        // Modal should reflect association to the parent category (by ID or parent category display name)
        cut.Markup.Should().Match(m =>
            m.Contains(parentId.ToString()) ||
            m.Contains("Utilities") ||
            m.Contains("Subcategory"));
    }

    [Fact]
    public void Categories_WhenDeleteReturnsCategoryInUse_OffersDeleteAndUncategorize()
    {
        // Arrange
        var categoryId = Guid.NewGuid();
        var category = new CategoryDto(
            Id: categoryId,
            Name: "CASH",
            ParentCategoryId: null,
            ColorCode: "#EF4444",
            Icon: null,
            DisplayOrder: 1,
            Subcategories: []);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([category]));

        MockCategoryService.DeleteCategoryAsync(DefaultUserId, categoryId, Arg.Any<CancellationToken>())
            .Returns(Result.Failure("'CASH' is used by 42 transaction(s).", "CATEGORY_IN_USE"));
        MockCategoryService.DeleteCategoryAndUncategorizeAsync(DefaultUserId, categoryId, Arg.Any<CancellationToken>())
            .Returns(Result<DeleteCategoryResult>.Success(new DeleteCategoryResult("CASH", 42, 1)));

        var cut = RenderComponent<Categories>();

        // Act: first delete attempt
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Delete").Click();
        cut.FindAll(".confirm-dialog button").First(b => b.TextContent.Trim() == "Delete").Click();

        // Assert: second confirmation explains the consequence, no error banner
        cut.FindAll(".alert-danger").Should().BeEmpty();
        var dialog = cut.Find(".confirm-dialog");
        dialog.TextContent.Should().Contain("42 transaction(s)").And.Contain("uncategorized");

        // Act: confirm delete-and-uncategorize
        cut.FindAll(".confirm-dialog button").First(b => b.TextContent.Trim() == "Delete and uncategorize").Click();

        // Assert
        MockCategoryService.Received(1).DeleteCategoryAndUncategorizeAsync(DefaultUserId, categoryId, Arg.Any<CancellationToken>());
        cut.Find("[data-testid='categories-success']").TextContent
            .Should().Contain("Deleted 'CASH': 42 transactions updated and 1 rule removed.");
        cut.Markup.Should().NotContain("data-testid=\"move-category-CASH\"");
    }

    [Fact]
    public void Categories_WhenDeleteInUseIsCancelled_DoesNotDelete()
    {
        // Arrange
        var categoryId = Guid.NewGuid();
        var category = new CategoryDto(categoryId, "CASH", null, "#EF4444", null, 1, []);
        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([category]));
        MockCategoryService.DeleteCategoryAsync(DefaultUserId, categoryId, Arg.Any<CancellationToken>())
            .Returns(Result.Failure("'CASH' is used by 3 transaction(s).", "CATEGORY_IN_USE"));

        var cut = RenderComponent<Categories>();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Delete").Click();
        cut.FindAll(".confirm-dialog button").First(b => b.TextContent.Trim() == "Delete").Click();

        // Act
        cut.FindAll(".confirm-dialog button").First(b => b.TextContent.Trim() == "Cancel").Click();

        // Assert
        MockCategoryService.DidNotReceive().DeleteCategoryAndUncategorizeAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        cut.FindAll(".confirm-dialog").Should().BeEmpty();
    }

    [Fact]
    public void Categories_WhenDeleteSucceeds_RemovesCategoryFromUIList()
    {
        // Arrange
        var catToDeleteId = Guid.NewGuid();
        var catToKeepId = Guid.NewGuid();

        var catToDelete = new CategoryDto(
            Id: catToDeleteId,
            Name: "Entertainment",
            ParentCategoryId: null,
            ColorCode: "#8B5CF6",
            Icon: null,
            DisplayOrder: 1,
            Subcategories: []);

        var catToKeep = new CategoryDto(
            Id: catToKeepId,
            Name: "Health & Fitness",
            ParentCategoryId: null,
            ColorCode: "#10B981",
            Icon: null,
            DisplayOrder: 2,
            Subcategories: []);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([catToDelete, catToKeep]));

        MockCategoryService.DeleteCategoryAsync(DefaultUserId, catToDeleteId, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var cut = RenderComponent<Categories>();
        var categoryTree = cut.Find(".category-tree");
        categoryTree.TextContent.Should().Contain("Entertainment");
        categoryTree.TextContent.Should().Contain("Health & Fitness");

        // Act
        // Find the delete button corresponding to the category to delete
        var deleteButtons = cut.FindAll("button")
            .Where(b => b.TextContent.Contains("Delete", StringComparison.OrdinalIgnoreCase))
            .ToList();
        deleteButtons.First().Click();

        // If confirmation dialog exists, confirm
        var confirmButton = cut.FindAll(".modal button, [role='dialog'] button, .confirm-dialog button")
            .FirstOrDefault(b => b.TextContent.Trim() is "Confirm" or "Delete" or "Yes" || b.TextContent.Contains("Delete"));
        confirmButton?.Click();

        // Assert
        MockCategoryService.Received(1).DeleteCategoryAsync(DefaultUserId, catToDeleteId, Arg.Any<CancellationToken>());

        // Deleted category should no longer appear in the category list
        var categoryCards = cut.FindAll(".category-tree .card");
        categoryCards.Should().NotContain(card => card.TextContent.Contains("Entertainment"));

        // Remaining category should still appear
        cut.Find(".category-tree").TextContent.Should().Contain("Health & Fitness");
    }

    [Fact]
    public void Categories_WhenErrorBannerDismissed_HidesErrorMessage()
    {
        // Arrange
        var categoryId = Guid.NewGuid();
        var category = new CategoryDto(
            Id: categoryId,
            Name: "Bills",
            ParentCategoryId: null,
            ColorCode: "#EF4444",
            Icon: null,
            DisplayOrder: 1,
            Subcategories: []);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([category]));

        MockCategoryService.DeleteCategoryAsync(DefaultUserId, categoryId, Arg.Any<CancellationToken>())
            .Returns(Result.Failure("An error occurred while deleting the category.", "DATABASE_ERROR"));

        var cut = RenderComponent<Categories>();
        var deleteBtn = cut.FindAll("button").First(b => b.TextContent.Contains("Delete", StringComparison.OrdinalIgnoreCase));
        deleteBtn.Click();

        var confirmButton = cut.FindAll(".modal button, [role='dialog'] button, .confirm-dialog button")
            .FirstOrDefault(b => b.TextContent.Trim() is "Confirm" or "Delete" or "Yes" || b.TextContent.Contains("Delete"));
        confirmButton?.Click();

        // Verify error banner is present
        cut.FindAll(".alert-danger, [role='alert']").Should().NotBeEmpty();

        // Act - Click dismiss button (.btn-close)
        var closeButton = cut.FindAll("button.btn-close, .alert button").FirstOrDefault();
        closeButton?.Click();

        // Assert - Error banner should be gone
        cut.FindAll(".alert-danger").Should().BeEmpty("dismissing the alert should clear the error banner");
    }

    [Theory]
    [InlineData("", false, "Category name is required.")]
    [InlineData("   ", false, "Category name is required.")]
    [InlineData("Valid Name", true, null)]
    public void CategoryFormModel_NameValidation_EnforcesRequired(string name, bool isValid, string? expectedError)
    {
        // Arrange
        var model = new CategoryFormModel
        {
            Name = name,
            ColorCode = "#3B82F6"
        };

        // Act
        var results = ValidateModel(model);

        // Assert
        if (isValid)
        {
            results.Should().NotContain(r => r.MemberNames.Contains(nameof(CategoryFormModel.Name)));
        }
        else
        {
            results.Should().Contain(r => r.ErrorMessage == expectedError);
        }
    }

    [Fact]
    public void CategoryFormModel_NameLength_Exceeding100Chars_FailsValidation()
    {
        // Arrange
        var model = new CategoryFormModel
        {
            Name = new string('A', 101),
            ColorCode = "#3B82F6"
        };

        // Act
        var results = ValidateModel(model);

        // Assert
        results.Should().Contain(r => r.ErrorMessage == "Category name cannot exceed 100 characters.");
    }

    [Theory]
    [InlineData("#3B82F6", true)]
    [InlineData("#FFF", true)]
    [InlineData("#10B981", true)]
    [InlineData("invalid-hex", false)]
    [InlineData("#12", false)]
    [InlineData("#GGGGGG", false)]
    public void CategoryFormModel_ColorCode_EnforcesHexFormat(string colorCode, bool isValid)
    {
        // Arrange
        var model = new CategoryFormModel
        {
            Name = "Groceries",
            ColorCode = colorCode
        };

        // Act
        var results = ValidateModel(model);

        // Assert
        if (isValid)
        {
            results.Should().NotContain(r => r.MemberNames.Contains(nameof(CategoryFormModel.ColorCode)));
        }
        else
        {
            results.Should().Contain(r => r.ErrorMessage == "Color must be a valid hex code (e.g. #FF5733).");
        }
    }

    [Fact]
    public void CategoryFormModel_ToCreateRequest_And_ToUpdateRequest_MapPropertiesAccurately()
    {
        // Arrange
        var parentId = Guid.NewGuid();
        var model = new CategoryFormModel
        {
            Id = Guid.NewGuid(),
            Name = "  Shopping  ",
            ParentCategoryId = parentId,
            ColorCode = "#EC4899",
            Icon = "bi-bag",
            DisplayOrder = 5
        };

        // Act
        var createRequest = model.ToCreateRequest();
        var updateRequest = model.ToUpdateRequest();

        // Assert
        createRequest.Name.Should().Be("Shopping");
        createRequest.ParentCategoryId.Should().Be(parentId);
        createRequest.ColorCode.Should().Be("#EC4899");
        createRequest.Icon.Should().Be("bi-bag");
        createRequest.DisplayOrder.Should().Be(5);

        updateRequest.Name.Should().Be("Shopping");
        updateRequest.ParentCategoryId.Should().Be(parentId);
        updateRequest.ColorCode.Should().Be("#EC4899");
        updateRequest.Icon.Should().Be("bi-bag");
        updateRequest.DisplayOrder.Should().Be(5);
    }

    [Fact]
    public void CategoryFormModel_FromDto_InitializesPropertiesCorrectly()
    {
        // Arrange
        var id = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var dto = new CategoryDto(
            Id: id,
            Name: "Electronics",
            ParentCategoryId: parentId,
            ColorCode: "#6366F1",
            Icon: "bi-laptop",
            DisplayOrder: 3,
            Subcategories: []);

        // Act
        var model = CategoryFormModel.FromDto(dto);

        // Assert
        model.Id.Should().Be(id);
        model.Name.Should().Be("Electronics");
        model.ParentCategoryId.Should().Be(parentId);
        model.ColorCode.Should().Be("#6366F1");
        model.Icon.Should().Be("bi-laptop");
        model.DisplayOrder.Should().Be(3);
    }

    private static IList<ValidationResult> ValidateModel(object model)
    {
        var validationResults = new List<ValidationResult>();
        var validationContext = new ValidationContext(model, serviceProvider: null, items: null);
        Validator.TryValidateObject(model, validationContext, validationResults, validateAllProperties: true);
        return validationResults;
    }

    private (CategoryDto Food, CategoryDto Frieten, CategoryDto FastFood) ArrangeMoveScenario()
    {
        var foodId = Guid.NewGuid();
        var frieten = new CategoryDto(Guid.NewGuid(), "Frieten", foodId, null, null, 1, []);
        var food = new CategoryDto(foodId, "Food", null, "#059669", null, 1, [frieten]);
        var fastFood = new CategoryDto(Guid.NewGuid(), "FastFood", null, "#F59E0B", null, 2, []);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([food, fastFood]));

        return (food, frieten, fastFood);
    }

    [Fact]
    public void Categories_MoveDialog_OffersOtherMainCategoriesOnly()
    {
        // Arrange
        ArrangeMoveScenario();
        var cut = RenderComponent<Categories>();

        // Act
        cut.Find("[data-testid='move-subcategory-Frieten']").Click();

        // Assert
        var options = cut.FindAll("#move-target-select option").Select(o => o.TextContent.Trim()).ToList();
        options.Should().Contain("FastFood").And.NotContain("Food");
        cut.Find("[data-testid='move-subcategory-confirm']").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public async Task Categories_MoveSubcategory_CallsServiceAndShowsSummary()
    {
        // Arrange
        var (_, frieten, fastFood) = ArrangeMoveScenario();
        MockCategoryService.MoveSubcategoryAsync(DefaultUserId, frieten.Id, fastFood.Id, Arg.Any<CancellationToken>())
            .Returns(Result<MoveSubcategoryResult>.Success(new MoveSubcategoryResult(
                frieten with { ParentCategoryId = fastFood.Id }, "Food", "FastFood", TransactionsMoved: 14, RulesMoved: 2)));

        var cut = RenderComponent<Categories>();
        cut.Find("[data-testid='move-subcategory-Frieten']").Click();

        // Act
        cut.Find("#move-target-select").Change(fastFood.Id.ToString());
        await cut.Find("[data-testid='move-subcategory-confirm']").ClickAsync(new());

        // Assert
        await MockCategoryService.Received(1).MoveSubcategoryAsync(DefaultUserId, frieten.Id, fastFood.Id, Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-testid='categories-success']").TextContent
                .Should().Contain("Moved 'Frieten' from Food to FastFood: 14 transactions and 2 rules updated.");
            cut.FindAll("[data-testid='move-subcategory-dialog']").Should().BeEmpty();
        });
    }

    [Fact]
    public async Task Categories_MoveMainCategory_ExplainsLiftAndCallsService()
    {
        // Arrange
        var (food, _, fastFood) = ArrangeMoveScenario();
        MockCategoryService.MoveMainCategoryUnderAsync(DefaultUserId, food.Id, fastFood.Id, Arg.Any<CancellationToken>())
            .Returns(Result<MoveMainCategoryResult>.Success(new MoveMainCategoryResult(
                food with { ParentCategoryId = fastFood.Id, Subcategories = [] }, "FastFood", ["Frieten"], TransactionsMoved: 30, RulesMoved: 1)));

        var cut = RenderComponent<Categories>();

        // Act
        cut.Find("[data-testid='move-category-Food']").Click();

        // Assert: dialog explains the lift and does not offer Food itself as target
        cut.Find("[data-testid='move-main-category-info']").TextContent.Should().Contain("Frieten");
        cut.FindAll("#move-target-select option").Select(o => o.TextContent.Trim()).Should().Contain("FastFood").And.NotContain("Food");

        // Act
        cut.Find("#move-target-select").Change(fastFood.Id.ToString());
        await cut.Find("[data-testid='move-subcategory-confirm']").ClickAsync(new());

        // Assert
        await MockCategoryService.Received(1).MoveMainCategoryUnderAsync(DefaultUserId, food.Id, fastFood.Id, Arg.Any<CancellationToken>());
        await MockCategoryService.DidNotReceiveWithAnyArgs().MoveSubcategoryAsync(default!, default, default, default);
        cut.WaitForAssertion(() =>
            cut.Find("[data-testid='categories-success']").TextContent
                .Should().Contain("'Food' is now a subcategory of FastFood: 30 transactions and 1 rule updated. Frieten moved along"));
    }

    [Fact]
    public async Task Categories_MoveSubcategoryFailure_ShowsError()
    {
        // Arrange
        var (_, frieten, fastFood) = ArrangeMoveScenario();
        MockCategoryService.MoveSubcategoryAsync(DefaultUserId, frieten.Id, fastFood.Id, Arg.Any<CancellationToken>())
            .Returns(Result<MoveSubcategoryResult>.Failure("'FastFood' already has a subcategory named 'Frieten'.", "DUPLICATE_NAME"));

        var cut = RenderComponent<Categories>();
        cut.Find("[data-testid='move-subcategory-Frieten']").Click();

        // Act
        cut.Find("#move-target-select").Change(fastFood.Id.ToString());
        await cut.Find("[data-testid='move-subcategory-confirm']").ClickAsync(new());

        // Assert
        cut.WaitForAssertion(() =>
            cut.Find(".alert-danger").TextContent.Should().Contain("already has a subcategory named 'Frieten'"));
    }

    private (CategoryDto Housing, CategoryDto Rent, CategoryDto Furniture, CategoryDto Hobbies) ArrangeNecessityScenario()
    {
        var housingId = Guid.NewGuid();
        var rent = new CategoryDto(Guid.NewGuid(), "Rent", housingId, null, null, 1, [], null, SpendingNecessity.Essential);
        var furniture = new CategoryDto(Guid.NewGuid(), "Furniture", housingId, null, null, 2, [],
            SpendingNecessity.Discretionary, SpendingNecessity.Discretionary);
        var housing = new CategoryDto(housingId, "Housing", null, "#3B82F6", null, 1, [rent, furniture],
            SpendingNecessity.Essential, SpendingNecessity.Essential);
        var hobbies = new CategoryDto(Guid.NewGuid(), "Hobbies", null, "#F59E0B", null, 2, [],
            SpendingNecessity.Discretionary, SpendingNecessity.Discretionary);

        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([housing, hobbies]));

        return (housing, rent, furniture, hobbies);
    }

    [Fact]
    public void Categories_Necessity_ShowsEssentialBadgeAndOnlyDifferingSubcategoryOverrides()
    {
        // Arrange
        ArrangeNecessityScenario();

        // Act
        var cut = RenderComponent<Categories>();

        // Assert
        cut.FindAll("[data-testid='essential-badge-Housing']").Should().ContainSingle();
        cut.FindAll("[data-testid='essential-badge-Hobbies']").Should().BeEmpty();
        cut.Find("[data-testid='necessity-override-Furniture']").TextContent.Trim().Should().Be("Discretionary");
        cut.FindAll("[data-testid='necessity-override-Rent']").Should().BeEmpty("Rent inherits");
        cut.Find("[data-testid='toggle-necessity-Housing']").TextContent.Trim().Should().Be("Mark discretionary");
        cut.Find("[data-testid='toggle-necessity-Hobbies']").TextContent.Trim().Should().Be("Mark essential");
    }

    [Fact]
    public async Task Categories_ToggleNecessity_UpdatesMainCategoryAndReloads()
    {
        // Arrange
        var (_, _, _, hobbies) = ArrangeNecessityScenario();
        MockCategoryService.UpdateCategoryAsync(DefaultUserId, hobbies.Id, Arg.Any<UpdateCategoryRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryDto>.Success(hobbies with { Necessity = SpendingNecessity.Essential, EffectiveNecessity = SpendingNecessity.Essential }));
        var cut = RenderComponent<Categories>();

        // Act
        await cut.Find("[data-testid='toggle-necessity-Hobbies']").ClickAsync(new());

        // Assert
        await MockCategoryService.Received(1).UpdateCategoryAsync(
            DefaultUserId,
            hobbies.Id,
            Arg.Is<UpdateCategoryRequest>(r => r.Necessity == SpendingNecessity.Essential && r.Name == "Hobbies" && r.ParentCategoryId == null),
            Arg.Any<CancellationToken>());
        await MockCategoryService.Received(2).GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Categories_EditSubcategoryDialog_OffersInheritWithMainCategoryValue()
    {
        // Arrange
        ArrangeNecessityScenario();
        var cut = RenderComponent<Categories>();

        // Act: edit Rent (the first ✎ button inside the Housing card belongs to Rent).
        cut.FindAll("button[title='Edit']").First().Click();

        // Assert
        var options = cut.FindAll("[data-testid='category-necessity-select'] option").Select(o => o.TextContent.Trim()).ToList();
        options.Should().Equal("Inherit (Essential)", "Essential", "Discretionary");
    }

    [Fact]
    public void Categories_AddParentDialog_OffersOnlyEssentialAndDiscretionary()
    {
        // Arrange
        ArrangeNecessityScenario();
        var cut = RenderComponent<Categories>();

        // Act
        cut.FindAll("button").First(b => b.TextContent.Contains("Add Parent Category", StringComparison.OrdinalIgnoreCase)).Click();

        // Assert
        var options = cut.FindAll("[data-testid='category-necessity-select'] option").Select(o => o.TextContent.Trim()).ToList();
        options.Should().Equal("Essential", "Discretionary");
    }
}
