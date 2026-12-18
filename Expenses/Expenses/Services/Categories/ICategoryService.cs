using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Categories;

public interface ICategoryService
{
    Task<Result<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(
        string userId,
        CancellationToken cancellationToken = default);

    Task<Result<CategoryDto>> GetCategoryByIdAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default);

    Task<Result<CategoryDto>> CreateCategoryAsync(
        string userId,
        CreateCategoryRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<CategoryDto>> UpdateCategoryAsync(
        string userId,
        Guid id,
        UpdateCategoryRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a subcategory under another main category and re-points every transaction and category rule
    /// that uses it, so they follow the subcategory. All changes are saved together.
    /// </summary>
    Task<Result<MoveSubcategoryResult>> MoveSubcategoryAsync(
        string userId,
        Guid subcategoryId,
        Guid newParentCategoryId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Turns a main category into a subcategory of another main category. Because categories are limited to
    /// two levels, its own subcategories are lifted up to become subcategories of the new parent as well.
    /// Transactions and category rules are re-pointed accordingly. All changes are saved together.
    /// </summary>
    Task<Result<MoveMainCategoryResult>> MoveMainCategoryUnderAsync(
        string userId,
        Guid categoryId,
        Guid newParentCategoryId,
        CancellationToken cancellationToken = default);

    Task<Result> DeleteCategoryAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a category (and its subcategories) that is still in use: affected transactions lose that
    /// category (deleting a subcategory keeps their main category). Rules for a deleted main category are removed.
    /// </summary>
    Task<Result<DeleteCategoryResult>> DeleteCategoryAndUncategorizeAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default);
}
