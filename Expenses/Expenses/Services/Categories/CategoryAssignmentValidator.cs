using Expenses.Common;
using Expenses.Data;
using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services.Categories;

/// <summary>A valid category choice: no category, a main category, or a main category with one of its subcategories.</summary>
internal sealed record CategoryAssignment(Category? Category, Category? Subcategory);

/// <summary>
/// The one check for "this category and subcategory may be assigned": used for transactions, rules and transaction
/// group overrides, so all of them accept and reject the same choices with the same error codes.
/// </summary>
internal static class CategoryAssignmentValidator
{
    public const string HierarchyErrorCode = "INVALID_CATEGORY_HIERARCHY";
    public const string CategoryNotFoundErrorCode = "CATEGORY_NOT_FOUND";
    public const string NotAMainCategoryErrorCode = "NOT_A_MAIN_CATEGORY";
    public const string InvalidSubcategoryErrorCode = "INVALID_SUBCATEGORY";

    /// <summary>
    /// Both ids must belong to the user; the category must be a main category and the subcategory one of its
    /// subcategories. A subcategory without a category is invalid. One query.
    /// </summary>
    public static async Task<Result<CategoryAssignment>> ValidateAsync(
        ApplicationDbContext context,
        string userId,
        Guid? categoryId,
        Guid? subcategoryId,
        CancellationToken cancellationToken)
    {
        if (!categoryId.HasValue)
        {
            return subcategoryId.HasValue
                ? Result<CategoryAssignment>.Failure("Subcategory cannot be specified without a parent category.", HierarchyErrorCode)
                : Result<CategoryAssignment>.Success(new CategoryAssignment(null, null));
        }

        List<Guid> ids = subcategoryId.HasValue ? [categoryId.Value, subcategoryId.Value] : [categoryId.Value];
        var found = await context.Categories
            .AsNoTracking()
            .Where(c => c.UserId == userId && ids.Contains(c.Id))
            .ToListAsync(cancellationToken);

        var category = found.FirstOrDefault(c => c.Id == categoryId.Value);
        if (category is null)
        {
            return Result<CategoryAssignment>.Failure("Category not found.", CategoryNotFoundErrorCode);
        }

        if (category.ParentCategoryId.HasValue)
        {
            return Result<CategoryAssignment>.Failure(
                $"'{category.Name}' is a subcategory. Choose its main category and pick '{category.Name}' as the subcategory.",
                NotAMainCategoryErrorCode);
        }

        if (!subcategoryId.HasValue)
        {
            return Result<CategoryAssignment>.Success(new CategoryAssignment(category, null));
        }

        var subcategory = found.FirstOrDefault(c => c.Id == subcategoryId.Value && c.ParentCategoryId == category.Id);
        return subcategory is null
            ? Result<CategoryAssignment>.Failure("Subcategory does not belong to the specified parent category.", InvalidSubcategoryErrorCode)
            : Result<CategoryAssignment>.Success(new CategoryAssignment(category, subcategory));
    }
}
