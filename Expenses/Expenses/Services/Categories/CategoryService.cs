using System.Text.RegularExpressions;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Categories;

public partial class CategoryService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<CategoryService> logger) : ICategoryService
{
    [GeneratedRegex("^#(?:[0-9a-fA-F]{3}){1,2}$")]
    private static partial Regex HexColorRegex();
    public async Task<Result<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<CategoryDto>>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var categories = await context.Categories
                .AsNoTracking()
                .Where(c => c.UserId == userId && c.ParentCategoryId == null)
                .Include(c => c.Subcategories)
                .OrderBy(c => c.DisplayOrder)
                .ThenBy(c => c.Name)
                .ToListAsync(cancellationToken);

            var dtos = categories.Select(c => MapToDto(c)).ToList();
            return Result<IReadOnlyList<CategoryDto>>.Success(dtos);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to retrieve categories for user {UserId}", userId);
            return Result<IReadOnlyList<CategoryDto>>.Failure("An error occurred while retrieving categories.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CategoryDto>> GetCategoryByIdAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var category = await context.Categories
                .AsNoTracking()
                .Include(c => c.Subcategories)
                .Include(c => c.ParentCategory)
                .FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);

            if (category is null)
            {
                return Result<CategoryDto>.Failure("Category not found.", "CATEGORY_NOT_FOUND");
            }

            return Result<CategoryDto>.Success(MapToDto(category));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to retrieve category {CategoryId} for user {UserId}", id, userId);
            return Result<CategoryDto>.Failure("An error occurred while retrieving the category.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CategoryDto>> CreateCategoryAsync(
        string userId,
        CreateCategoryRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (request is null)
        {
            return Result<CategoryDto>.Failure("Request cannot be null.", "INVALID_REQUEST");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Result<CategoryDto>.Failure("Category name cannot be empty.", "INVALID_NAME");
        }

        var trimmedName = request.Name.Trim();
        if (trimmedName.Length > 100)
        {
            return Result<CategoryDto>.Failure("Category name cannot exceed 100 characters.", "MAX_LENGTH_EXCEEDED");
        }

        var trimmedColor = string.IsNullOrWhiteSpace(request.ColorCode) ? null : request.ColorCode.Trim();
        if (trimmedColor is not null && !HexColorRegex().IsMatch(trimmedColor))
        {
            return Result<CategoryDto>.Failure("Color must be a valid hex code (e.g. #FF5733).", "INVALID_COLOR_CODE");
        }

        var trimmedIcon = string.IsNullOrWhiteSpace(request.Icon) ? null : request.Icon.Trim();
        if (trimmedIcon is { Length: > 50 })
        {
            return Result<CategoryDto>.Failure("Icon cannot exceed 50 characters.", "MAX_LENGTH_EXCEEDED");
        }

        if (request.Necessity is { } necessity && !Enum.IsDefined(necessity))
        {
            return Result<CategoryDto>.Failure("Unknown essential/discretionary value.", "INVALID_NECESSITY");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            Category? parent = null;
            if (request.ParentCategoryId.HasValue)
            {
                parent = await context.Categories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.ParentCategoryId.Value && c.UserId == userId, cancellationToken);

                if (parent is null)
                {
                    return Result<CategoryDto>.Failure("Parent category not found.", "PARENT_NOT_FOUND");
                }

                if (parent.ParentCategoryId.HasValue)
                {
                    return Result<CategoryDto>.Failure("Cannot nest categories more than 2 levels deep.", "MAX_DEPTH_EXCEEDED");
                }
            }

            var category = new Category
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Name = trimmedName,
                ParentCategoryId = request.ParentCategoryId,
                ColorCode = trimmedColor,
                Icon = trimmedIcon,
                DisplayOrder = request.DisplayOrder,
                // A main category always carries a value; a subcategory without one inherits.
                Necessity = parent is null
                    ? request.Necessity ?? SpendingNecessityResolver.Default
                    : request.Necessity
            };

            context.Categories.Add(category);
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Created category {CategoryId} ({Name}) for user {UserId}", category.Id, category.Name, userId);

            return Result<CategoryDto>.Success(MapToDto(category, parent?.Necessity));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create category {Name} for user {UserId}", request.Name, userId);
            return Result<CategoryDto>.Failure("An error occurred while creating the category.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CategoryDto>> UpdateCategoryAsync(
        string userId,
        Guid id,
        UpdateCategoryRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (request is null)
        {
            return Result<CategoryDto>.Failure("Request cannot be null.", "INVALID_REQUEST");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Result<CategoryDto>.Failure("Category name cannot be empty.", "INVALID_NAME");
        }

        var trimmedName = request.Name.Trim();
        if (trimmedName.Length > 100)
        {
            return Result<CategoryDto>.Failure("Category name cannot exceed 100 characters.", "MAX_LENGTH_EXCEEDED");
        }

        var trimmedColor = string.IsNullOrWhiteSpace(request.ColorCode) ? null : request.ColorCode.Trim();
        if (trimmedColor is not null && !HexColorRegex().IsMatch(trimmedColor))
        {
            return Result<CategoryDto>.Failure("Color must be a valid hex code (e.g. #FF5733).", "INVALID_COLOR_CODE");
        }

        var trimmedIcon = string.IsNullOrWhiteSpace(request.Icon) ? null : request.Icon.Trim();
        if (trimmedIcon is { Length: > 50 })
        {
            return Result<CategoryDto>.Failure("Icon cannot exceed 50 characters.", "MAX_LENGTH_EXCEEDED");
        }

        if (request.ParentCategoryId.HasValue && request.ParentCategoryId.Value == id)
        {
            return Result<CategoryDto>.Failure("A category cannot be its own parent.", "INVALID_PARENT");
        }

        if (request.Necessity is { } necessity && !Enum.IsDefined(necessity))
        {
            return Result<CategoryDto>.Failure("Unknown essential/discretionary value.", "INVALID_NECESSITY");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var category = await context.Categories
                .Include(c => c.Subcategories)
                .FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);

            if (category is null)
            {
                return Result<CategoryDto>.Failure("Category not found.", "CATEGORY_NOT_FOUND");
            }

            // What the category resolves to before this update: a subcategory promoted to main keeps it.
            var currentParentNecessity = category.ParentCategoryId.HasValue
                ? await context.Categories
                    .AsNoTracking()
                    .Where(c => c.Id == category.ParentCategoryId.Value)
                    .Select(c => c.Necessity)
                    .FirstOrDefaultAsync(cancellationToken)
                : null;
            var effectiveBefore = SpendingNecessityResolver.Resolve(currentParentNecessity, category.Necessity);

            Category? parent = null;
            if (request.ParentCategoryId.HasValue)
            {
                if (category.Subcategories.Count > 0)
                {
                    return Result<CategoryDto>.Failure("Cannot nest categories more than 2 levels deep.", "MAX_DEPTH_EXCEEDED");
                }

                parent = await context.Categories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.ParentCategoryId.Value && c.UserId == userId, cancellationToken);

                if (parent is null)
                {
                    return Result<CategoryDto>.Failure("Parent category not found.", "PARENT_NOT_FOUND");
                }

                if (parent.ParentCategoryId.HasValue)
                {
                    return Result<CategoryDto>.Failure("Cannot nest categories more than 2 levels deep.", "MAX_DEPTH_EXCEEDED");
                }
            }

            category.Name = trimmedName;
            category.ParentCategoryId = request.ParentCategoryId;
            category.ColorCode = trimmedColor;
            category.Icon = trimmedIcon;
            category.DisplayOrder = request.DisplayOrder;
            category.Necessity = parent is null
                ? request.Necessity ?? effectiveBefore
                : request.Necessity;

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Updated category {CategoryId} for user {UserId}", category.Id, userId);

            return Result<CategoryDto>.Success(MapToDto(category, parent?.Necessity));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update category {CategoryId} for user {UserId}", id, userId);
            return Result<CategoryDto>.Failure("An error occurred while updating the category.", "DATABASE_ERROR");
        }
    }

    public async Task<Result> DeleteCategoryAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var category = await context.Categories
                .Include(c => c.Subcategories)
                .FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);

            if (category is null)
            {
                return Result.Failure("Category not found.", "CATEGORY_NOT_FOUND");
            }

            var allCategoryIds = new List<Guid> { id };
            allCategoryIds.AddRange(category.Subcategories.Select(s => s.Id));

            var transactionCount = await context.Transactions
                .CountAsync(t => (t.CategoryId.HasValue && allCategoryIds.Contains(t.CategoryId.Value)) ||
                                 (t.SubcategoryId.HasValue && allCategoryIds.Contains(t.SubcategoryId.Value)),
                            cancellationToken);

            if (transactionCount > 0)
            {
                return Result.Failure(
                    $"'{category.Name}' is used by {transactionCount} transaction(s).",
                    "CATEGORY_IN_USE");
            }

            context.Categories.Remove(category);
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Deleted category {CategoryId} for user {UserId}", id, userId);

            return Result.Success();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to delete category {CategoryId} for user {UserId}", id, userId);
            return Result.Failure("An error occurred while deleting the category.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<DeleteCategoryResult>> DeleteCategoryAndUncategorizeAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<DeleteCategoryResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var category = await context.Categories
                .Include(c => c.Subcategories)
                .FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);

            if (category is null)
            {
                return Result<DeleteCategoryResult>.Failure("Category not found.", "CATEGORY_NOT_FOUND");
            }

            var allCategoryIds = new List<Guid> { id };
            allCategoryIds.AddRange(category.Subcategories.Select(s => s.Id));

            var transactions = await context.Transactions
                .Where(t => t.UserId == userId &&
                            ((t.CategoryId.HasValue && allCategoryIds.Contains(t.CategoryId.Value)) ||
                             (t.SubcategoryId.HasValue && allCategoryIds.Contains(t.SubcategoryId.Value))))
                .ToListAsync(cancellationToken);

            foreach (var transaction in transactions)
            {
                if (transaction.CategoryId.HasValue && allCategoryIds.Contains(transaction.CategoryId.Value))
                {
                    // The main category goes away: the transaction becomes fully uncategorized.
                    transaction.CategoryId = null;
                    transaction.SubcategoryId = null;
                }
                else
                {
                    // Only the subcategory goes away: keep the main category.
                    transaction.SubcategoryId = null;
                }
            }

            // Rules pointing at a deleted main category are removed by cascade; rules pointing at a deleted
            // subcategory keep their main category (SubcategoryId is set to null by the database).
            var rulesDeleted = await context.CategoryRules
                .CountAsync(r => r.UserId == userId && allCategoryIds.Contains(r.CategoryId), cancellationToken);

            context.Categories.Remove(category);
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Deleted category {CategoryId} for user {UserId}; {TransactionCount} transactions uncategorized, {RuleCount} rules removed",
                id, userId, transactions.Count, rulesDeleted);

            return Result<DeleteCategoryResult>.Success(
                new DeleteCategoryResult(category.Name, transactions.Count, rulesDeleted));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to delete category {CategoryId} for user {UserId}", id, userId);
            return Result<DeleteCategoryResult>.Failure("An error occurred while deleting the category.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<MoveSubcategoryResult>> MoveSubcategoryAsync(
        string userId,
        Guid subcategoryId,
        Guid newParentCategoryId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<MoveSubcategoryResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var involvedCategories = await context.Categories
                .Where(c => c.UserId == userId && (c.Id == subcategoryId || c.Id == newParentCategoryId))
                .ToListAsync(cancellationToken);

            var subcategory = involvedCategories.FirstOrDefault(c => c.Id == subcategoryId);
            if (subcategory is null)
            {
                return Result<MoveSubcategoryResult>.Failure("Subcategory not found.", "CATEGORY_NOT_FOUND");
            }

            if (!subcategory.ParentCategoryId.HasValue)
            {
                return Result<MoveSubcategoryResult>.Failure(
                    "Only subcategories can be moved to another main category.", "NOT_A_SUBCATEGORY");
            }

            var newParent = involvedCategories.FirstOrDefault(c => c.Id == newParentCategoryId);
            if (newParent is null)
            {
                return Result<MoveSubcategoryResult>.Failure("Target category not found.", "PARENT_NOT_FOUND");
            }

            if (newParent.ParentCategoryId.HasValue)
            {
                return Result<MoveSubcategoryResult>.Failure(
                    "A subcategory can only be moved under a main category.", "MAX_DEPTH_EXCEEDED");
            }

            var oldParentId = subcategory.ParentCategoryId.Value;
            if (oldParentId == newParent.Id)
            {
                return Result<MoveSubcategoryResult>.Failure(
                    $"'{subcategory.Name}' is already under '{newParent.Name}'.", "SAME_PARENT");
            }

            var targetSiblings = await context.Categories
                .AsNoTracking()
                .Where(c => c.UserId == userId && c.ParentCategoryId == newParent.Id)
                .Select(c => new { c.Name, c.DisplayOrder })
                .ToListAsync(cancellationToken);

            if (targetSiblings.Any(s => string.Equals(s.Name.Trim(), subcategory.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return Result<MoveSubcategoryResult>.Failure(
                    $"'{newParent.Name}' already has a subcategory named '{subcategory.Name}'.", "DUPLICATE_NAME");
            }

            var oldParentName = await context.Categories
                .AsNoTracking()
                .Where(c => c.Id == oldParentId)
                .Select(c => c.Name)
                .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

            // Transactions and rules store the main category next to the subcategory, so both must follow the move.
            var transactions = await context.Transactions
                .Where(t => t.UserId == userId && t.SubcategoryId == subcategory.Id)
                .ToListAsync(cancellationToken);

            var rules = await context.CategoryRules
                .Where(r => r.UserId == userId && r.SubcategoryId == subcategory.Id)
                .ToListAsync(cancellationToken);

            var transactionGroups = await context.TransactionGroups
                .Where(g => g.UserId == userId && g.SubcategoryId == subcategory.Id)
                .ToListAsync(cancellationToken);

            foreach (var transactionGroup in transactionGroups)
            {
                transactionGroup.CategoryId = newParent.Id;
            }

            subcategory.ParentCategoryId = newParent.Id;
            subcategory.DisplayOrder = targetSiblings.Select(s => s.DisplayOrder).DefaultIfEmpty(0).Max() + 1;

            foreach (var transaction in transactions)
            {
                transaction.CategoryId = newParent.Id;
            }

            foreach (var rule in rules)
            {
                rule.CategoryId = newParent.Id;
            }

            // One SaveChanges call => one database transaction: the move is all-or-nothing.
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Moved subcategory {CategoryId} from {OldParentId} to {NewParentId} for user {UserId}: {TransactionCount} transactions, {RuleCount} rules updated",
                subcategory.Id, oldParentId, newParent.Id, userId, transactions.Count, rules.Count);

            // An override stays an override; "inherit" now inherits from the new parent (no change needed).
            return Result<MoveSubcategoryResult>.Success(new MoveSubcategoryResult(
                MapToDto(subcategory, newParent.Necessity),
                oldParentName,
                newParent.Name,
                transactions.Count,
                rules.Count));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to move subcategory {CategoryId} for user {UserId}", subcategoryId, userId);
            return Result<MoveSubcategoryResult>.Failure("An error occurred while moving the subcategory.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<MoveMainCategoryResult>> MoveMainCategoryUnderAsync(
        string userId,
        Guid categoryId,
        Guid newParentCategoryId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<MoveMainCategoryResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (categoryId == newParentCategoryId)
        {
            return Result<MoveMainCategoryResult>.Failure("A category cannot be moved under itself.", "INVALID_PARENT");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            // Load the category, the target and both their subcategories in one query (no Include, so changing
            // ParentCategoryId below doesn't fight with navigation fix-up).
            var involved = await context.Categories
                .Where(c => c.UserId == userId &&
                            (c.Id == categoryId || c.Id == newParentCategoryId ||
                             c.ParentCategoryId == categoryId || c.ParentCategoryId == newParentCategoryId))
                .ToListAsync(cancellationToken);

            var category = involved.FirstOrDefault(c => c.Id == categoryId);
            if (category is null)
            {
                return Result<MoveMainCategoryResult>.Failure("Category not found.", "CATEGORY_NOT_FOUND");
            }

            if (category.ParentCategoryId.HasValue)
            {
                return Result<MoveMainCategoryResult>.Failure(
                    "This is already a subcategory. Use the subcategory move instead.", "NOT_A_MAIN_CATEGORY");
            }

            var newParent = involved.FirstOrDefault(c => c.Id == newParentCategoryId);
            if (newParent is null)
            {
                return Result<MoveMainCategoryResult>.Failure("Target category not found.", "PARENT_NOT_FOUND");
            }

            if (newParent.ParentCategoryId.HasValue)
            {
                return Result<MoveMainCategoryResult>.Failure(
                    "A category can only be moved under a main category.", "MAX_DEPTH_EXCEEDED");
            }

            var liftedSubcategories = involved
                .Where(c => c.ParentCategoryId == category.Id)
                .OrderBy(c => c.DisplayOrder)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var targetSubcategories = involved.Where(c => c.ParentCategoryId == newParent.Id).ToList();

            // Every category that ends up under the new parent must have a unique name there.
            var takenNames = new HashSet<string>(targetSubcategories.Select(c => c.Name.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (var incoming in liftedSubcategories.Prepend(category))
            {
                if (!takenNames.Add(incoming.Name.Trim()))
                {
                    return Result<MoveMainCategoryResult>.Failure(
                        $"'{newParent.Name}' would end up with two subcategories named '{incoming.Name}'. Rename one of them first.",
                        "DUPLICATE_NAME");
                }
            }

            var liftedIds = liftedSubcategories.Select(c => c.Id).ToList();

            var transactions = await context.Transactions
                .Where(t => t.UserId == userId &&
                            (t.CategoryId == category.Id ||
                             (t.SubcategoryId.HasValue && liftedIds.Contains(t.SubcategoryId.Value))))
                .ToListAsync(cancellationToken);

            var rules = await context.CategoryRules
                .Where(r => r.UserId == userId &&
                            (r.CategoryId == category.Id ||
                             (r.SubcategoryId.HasValue && liftedIds.Contains(r.SubcategoryId.Value))))
                .ToListAsync(cancellationToken);

            // The moved category and its lifted subcategories keep what they resolve to: "inherit" where that
            // equals the new parent's value, otherwise an override.
            var movedNecessity = category.Necessity;
            foreach (var sub in liftedSubcategories)
            {
                sub.Necessity = SpendingNecessityResolver.AsSubcategoryValue(
                    SpendingNecessityResolver.Resolve(movedNecessity, sub.Necessity), newParent.Necessity);
            }

            category.Necessity = SpendingNecessityResolver.AsSubcategoryValue(
                SpendingNecessityResolver.Resolve(movedNecessity, null), newParent.Necessity);

            var nextDisplayOrder = targetSubcategories.Select(c => c.DisplayOrder).DefaultIfEmpty(0).Max() + 1;
            category.ParentCategoryId = newParent.Id;
            category.DisplayOrder = nextDisplayOrder++;
            foreach (var sub in liftedSubcategories)
            {
                sub.ParentCategoryId = newParent.Id;
                sub.DisplayOrder = nextDisplayOrder++;
            }

            foreach (var transaction in transactions)
            {
                // Food/Snacks/Chips becomes Food/Chips; anything that was only "Snacks" becomes Food/Snacks.
                if (transaction.SubcategoryId is null || !liftedIds.Contains(transaction.SubcategoryId.Value))
                {
                    transaction.SubcategoryId = category.Id;
                }

                transaction.CategoryId = newParent.Id;
            }

            foreach (var rule in rules)
            {
                if (rule.SubcategoryId is null || !liftedIds.Contains(rule.SubcategoryId.Value))
                {
                    rule.SubcategoryId = category.Id;
                }

                rule.CategoryId = newParent.Id;
            }

            // Transaction groups with a category override follow the same move.
            var transactionGroups = await context.TransactionGroups
                .Where(g => g.UserId == userId &&
                            (g.CategoryId == category.Id ||
                             (g.SubcategoryId.HasValue && liftedIds.Contains(g.SubcategoryId.Value))))
                .ToListAsync(cancellationToken);

            foreach (var transactionGroup in transactionGroups)
            {
                if (transactionGroup.SubcategoryId is null || !liftedIds.Contains(transactionGroup.SubcategoryId.Value))
                {
                    transactionGroup.SubcategoryId = category.Id;
                }

                transactionGroup.CategoryId = newParent.Id;
            }

            // One SaveChanges call => one database transaction: the move is all-or-nothing.
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Moved main category {CategoryId} under {NewParentId} for user {UserId}: {SubcategoryCount} subcategories lifted, {TransactionCount} transactions, {RuleCount} rules updated",
                category.Id, newParent.Id, userId, liftedSubcategories.Count, transactions.Count, rules.Count);

            return Result<MoveMainCategoryResult>.Success(new MoveMainCategoryResult(
                MapToDto(category, newParent.Necessity),
                newParent.Name,
                liftedSubcategories.Select(c => c.Name).ToList(),
                transactions.Count,
                rules.Count));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to move category {CategoryId} under {NewParentId} for user {UserId}", categoryId, newParentCategoryId, userId);
            return Result<MoveMainCategoryResult>.Failure("An error occurred while moving the category.", "DATABASE_ERROR");
        }
    }

    /// <param name="parentNecessity">
    /// The main category's value when <paramref name="category"/> is a subcategory; falls back to the loaded
    /// <see cref="Category.ParentCategory"/>.
    /// </param>
    private static CategoryDto MapToDto(Category category, SpendingNecessity? parentNecessity = null)
    {
        var ownParentNecessity = category.ParentCategoryId.HasValue
            ? parentNecessity ?? category.ParentCategory?.Necessity
            : null;

        return new CategoryDto(
            category.Id,
            category.Name,
            category.ParentCategoryId,
            category.ColorCode,
            category.Icon,
            category.DisplayOrder,
            category.Subcategories is { Count: > 0 }
                ? category.Subcategories
                    .OrderBy(s => s.DisplayOrder)
                    .ThenBy(s => s.Name)
                    .Select(s => new CategoryDto(
                        s.Id,
                        s.Name,
                        s.ParentCategoryId,
                        s.ColorCode,
                        s.Icon,
                        s.DisplayOrder,
                        [],
                        s.Necessity,
                        SpendingNecessityResolver.Resolve(category.Necessity, s.Necessity)))
                    .ToList()
                : [],
            category.Necessity,
            category.ParentCategoryId.HasValue
                ? SpendingNecessityResolver.Resolve(ownParentNecessity, category.Necessity)
                : SpendingNecessityResolver.Resolve(category.Necessity, null));
    }
}
