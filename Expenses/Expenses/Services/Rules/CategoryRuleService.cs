using System.Text.RegularExpressions;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Rules;

public class CategoryRuleService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<CategoryRuleService> logger) : ICategoryRuleService
{
    public const int MaxConditions = 20;
    public const int MaxPatternLength = 500;
    private const int MaxRuleNameLength = 150;

    public async Task<Result<IReadOnlyList<CategoryRuleDto>>> GetRulesAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<CategoryRuleDto>>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var rules = await context.CategoryRules
                .AsNoTracking()
                .Where(r => r.UserId == userId)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.CreatedAtUtc)
                .Select(r => new CategoryRuleDto(
                    r.Id,
                    r.Name,
                    r.Priority,
                    r.IsEnabled,
                    r.Conditions,
                    r.TransactionTypeFilter,
                    r.MinAmount,
                    r.MaxAmount,
                    r.CategoryId,
                    r.Category != null ? r.Category.Name : string.Empty,
                    r.SubcategoryId,
                    r.Subcategory != null ? r.Subcategory.Name : null,
                    r.MarkAsRefund))
                .ToListAsync(cancellationToken);

            return Result<IReadOnlyList<CategoryRuleDto>>.Success(rules);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error loading category rules for user {UserId}", userId);
            return Result<IReadOnlyList<CategoryRuleDto>>.Failure("Failed to load category rules.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CategoryRuleDto>> CreateRuleAsync(
        string userId,
        CreateCategoryRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryRuleDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        var validationError = ValidateRuleInput(
            request.Name,
            request.Conditions,
            request.MinAmount,
            request.MaxAmount,
            request.MarkAsRefund,
            request.TransactionTypeFilter);

        if (validationError is not null)
        {
            return Result<CategoryRuleDto>.Failure(validationError.Value.Message, validationError.Value.Code);
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var categoryValidation = await ValidateCategoriesAsync(context, userId, request.CategoryId, request.SubcategoryId, cancellationToken);
            if (!categoryValidation.IsSuccess || categoryValidation.Value is null)
            {
                return Result<CategoryRuleDto>.Failure(categoryValidation.ErrorMessage!, categoryValidation.ErrorCode!);
            }

            var conditions = NormalizeConditions(request.Conditions);

            var existingCount = await context.CategoryRules
                .Where(r => r.UserId == userId)
                .CountAsync(cancellationToken);

            var targetPriority = request.Priority.HasValue
                ? Math.Clamp(request.Priority.Value, 1, existingCount + 1)
                : existingCount + 1;

            if (targetPriority <= existingCount)
            {
                var rulesToShift = await context.CategoryRules
                    .Where(r => r.UserId == userId && r.Priority >= targetPriority)
                    .ToListAsync(cancellationToken);

                foreach (var r in rulesToShift)
                {
                    r.Priority++;
                }
            }

            var entity = new CategoryRule
            {
                UserId = userId,
                Name = BuildRuleName(request.Name, conditions),
                Priority = targetPriority,
                IsEnabled = request.IsEnabled,
                Conditions = conditions,
                TransactionTypeFilter = request.TransactionTypeFilter,
                MinAmount = request.MinAmount,
                MaxAmount = request.MaxAmount,
                CategoryId = request.CategoryId,
                SubcategoryId = request.SubcategoryId,
                MarkAsRefund = request.MarkAsRefund,
                CreatedAtUtc = DateTime.UtcNow
            };

            context.CategoryRules.Add(entity);
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Created category rule {RuleId} ({RuleName}) for user {UserId}", entity.Id, entity.Name, userId);

            return Result<CategoryRuleDto>.Success(new CategoryRuleDto(
                entity.Id,
                entity.Name,
                entity.Priority,
                entity.IsEnabled,
                entity.Conditions,
                entity.TransactionTypeFilter,
                entity.MinAmount,
                entity.MaxAmount,
                entity.CategoryId,
                categoryValidation.Value.Value.CategoryName,
                entity.SubcategoryId,
                categoryValidation.Value.Value.SubcategoryName,
                entity.MarkAsRefund));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error creating category rule for user {UserId}", userId);
            return Result<CategoryRuleDto>.Failure("Failed to create category rule.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CategoryRuleDto>> UpdateRuleAsync(
        string userId,
        UpdateCategoryRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryRuleDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        var validationError = ValidateRuleInput(
            request.Name,
            request.Conditions,
            request.MinAmount,
            request.MaxAmount,
            request.MarkAsRefund,
            request.TransactionTypeFilter);

        if (validationError is not null)
        {
            return Result<CategoryRuleDto>.Failure(validationError.Value.Message, validationError.Value.Code);
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var entity = await context.CategoryRules
                .FirstOrDefaultAsync(r => r.Id == request.Id && r.UserId == userId, cancellationToken);

            if (entity is null)
            {
                return Result<CategoryRuleDto>.Failure("Category rule not found.", "NOT_FOUND");
            }

            var categoryValidation = await ValidateCategoriesAsync(context, userId, request.CategoryId, request.SubcategoryId, cancellationToken);
            if (!categoryValidation.IsSuccess || categoryValidation.Value is null)
            {
                return Result<CategoryRuleDto>.Failure(categoryValidation.ErrorMessage!, categoryValidation.ErrorCode!);
            }

            var conditions = NormalizeConditions(request.Conditions);

            entity.Name = BuildRuleName(request.Name, conditions);
            entity.Conditions = conditions;
            entity.TransactionTypeFilter = request.TransactionTypeFilter;
            entity.MinAmount = request.MinAmount;
            entity.MaxAmount = request.MaxAmount;
            entity.CategoryId = request.CategoryId;
            entity.SubcategoryId = request.SubcategoryId;
            entity.IsEnabled = request.IsEnabled;
            entity.MarkAsRefund = request.MarkAsRefund;

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Updated category rule {RuleId} for user {UserId}", entity.Id, userId);

            return Result<CategoryRuleDto>.Success(new CategoryRuleDto(
                entity.Id,
                entity.Name,
                entity.Priority,
                entity.IsEnabled,
                entity.Conditions,
                entity.TransactionTypeFilter,
                entity.MinAmount,
                entity.MaxAmount,
                entity.CategoryId,
                categoryValidation.Value.Value.CategoryName,
                entity.SubcategoryId,
                categoryValidation.Value.Value.SubcategoryName,
                entity.MarkAsRefund));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error updating category rule {RuleId} for user {UserId}", request.Id, userId);
            return Result<CategoryRuleDto>.Failure("Failed to update category rule.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<bool>> DeleteRuleAsync(
        string userId,
        Guid ruleId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<bool>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var rules = await context.CategoryRules
                .Where(r => r.UserId == userId)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var target = rules.FirstOrDefault(r => r.Id == ruleId);
            if (target is null)
            {
                return Result<bool>.Failure("Category rule not found.", "NOT_FOUND");
            }

            context.CategoryRules.Remove(target);
            rules.Remove(target);

            for (var i = 0; i < rules.Count; i++)
            {
                rules[i].Priority = i + 1;
            }

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Deleted category rule {RuleId} for user {UserId}", ruleId, userId);
            return Result<bool>.Success(true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deleting category rule {RuleId} for user {UserId}", ruleId, userId);
            return Result<bool>.Failure("Failed to delete category rule.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<bool>> MoveRuleAsync(
        string userId,
        Guid ruleId,
        bool moveUp,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<bool>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var rules = await context.CategoryRules
                .Where(r => r.UserId == userId)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var index = rules.FindIndex(r => r.Id == ruleId);
            if (index < 0)
            {
                return Result<bool>.Failure("Category rule not found.", "NOT_FOUND");
            }

            var swapIndex = moveUp ? index - 1 : index + 1;
            if (swapIndex >= 0 && swapIndex < rules.Count)
            {
                (rules[index], rules[swapIndex]) = (rules[swapIndex], rules[index]);
            }

            for (var i = 0; i < rules.Count; i++)
            {
                rules[i].Priority = i + 1;
            }

            await context.SaveChangesAsync(cancellationToken);
            return Result<bool>.Success(true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error reordering category rule {RuleId} for user {UserId}", ruleId, userId);
            return Result<bool>.Failure("Failed to reorder category rule.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<bool>> ToggleRuleAsync(
        string userId,
        Guid ruleId,
        bool isEnabled,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<bool>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var entity = await context.CategoryRules
                .FirstOrDefaultAsync(r => r.Id == ruleId && r.UserId == userId, cancellationToken);

            if (entity is null)
            {
                return Result<bool>.Failure("Category rule not found.", "NOT_FOUND");
            }

            entity.IsEnabled = isEnabled;
            await context.SaveChangesAsync(cancellationToken);
            return Result<bool>.Success(true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error toggling category rule {RuleId} for user {UserId}", ruleId, userId);
            return Result<bool>.Failure("Failed to toggle category rule.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<int>> ApplyRulesToExistingTransactionsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<int>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var rules = await context.CategoryRules
                .AsNoTracking()
                .Where(r => r.UserId == userId && r.IsEnabled)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.CreatedAtUtc)
                .Select(r => new CategoryRuleDto(
                    r.Id,
                    r.Name,
                    r.Priority,
                    r.IsEnabled,
                    r.Conditions,
                    r.TransactionTypeFilter,
                    r.MinAmount,
                    r.MaxAmount,
                    r.CategoryId,
                    r.Category != null ? r.Category.Name : string.Empty,
                    r.SubcategoryId,
                    r.Subcategory != null ? r.Subcategory.Name : null,
                    r.MarkAsRefund))
                .ToListAsync(cancellationToken);

            if (rules.Count == 0)
            {
                return Result<int>.Success(0);
            }

            var candidates = await context.Transactions
                .Where(t => t.UserId == userId && t.CategoryId == null)
                .ToListAsync(cancellationToken);

            var updatedCount = 0;
            foreach (var tx in candidates)
            {
                var match = CategoryRuleEvaluator.Evaluate(
                    rules,
                    new RuleMatchCandidate(tx.Description, null, tx.Notes, tx.Type, tx.Amount));

                if (match is not null)
                {
                    tx.CategoryId = match.CategoryId;
                    tx.SubcategoryId = match.SubcategoryId;
                    tx.Type = match.ResolveType(tx.Type);
                    updatedCount++;
                }
            }

            if (updatedCount > 0)
            {
                await context.SaveChangesAsync(cancellationToken);
            }

            logger.LogInformation("Applied category rules to {UpdatedCount} existing transactions for user {UserId}", updatedCount, userId);
            return Result<int>.Success(updatedCount);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error applying category rules to existing transactions for user {UserId}", userId);
            return Result<int>.Failure("Failed to apply rules to existing transactions.", "DATABASE_ERROR");
        }
    }

    internal static (string Message, string Code)? ValidateRuleInput(
        string name,
        IReadOnlyList<RuleCondition>? conditions,
        decimal? minAmount,
        decimal? maxAmount,
        bool markAsRefund = false,
        TransactionType? transactionTypeFilter = null)
    {
        // Only incoming money can be marked as a refund: never turn an outflow into one.
        if (markAsRefund && transactionTypeFilter.HasValue && transactionTypeFilter.Value != TransactionType.Income)
        {
            return ("A rule that marks payments as refund can only filter on Income (or any type).", "INVALID_REFUND_RULE");
        }

        if (conditions is null || conditions.Count == 0)
        {
            return ("A rule needs at least one include condition.", "NO_INCLUDE_CONDITION");
        }

        if (conditions.Count > MaxConditions)
        {
            return ($"A rule can have at most {MaxConditions} conditions.", "TOO_MANY_CONDITIONS");
        }

        for (var i = 0; i < conditions.Count; i++)
        {
            var conditionError = ValidateCondition(conditions[i], i + 1);
            if (conditionError is not null)
            {
                return conditionError;
            }
        }

        if (conditions.All(c => c.IsExclude))
        {
            return ("A rule needs at least one include condition.", "NO_INCLUDE_CONDITION");
        }

        if (!string.IsNullOrWhiteSpace(name) && name.Trim().Length > 150)
        {
            return ("Rule name cannot exceed 150 characters.", "NAME_TOO_LONG");
        }

        if (minAmount.HasValue && minAmount.Value < 0)
        {
            return ("Minimum amount cannot be negative.", "INVALID_AMOUNT_RANGE");
        }

        if (maxAmount.HasValue && maxAmount.Value < 0)
        {
            return ("Maximum amount cannot be negative.", "INVALID_AMOUNT_RANGE");
        }

        if (minAmount.HasValue && maxAmount.HasValue && minAmount.Value > maxAmount.Value)
        {
            return ("Minimum amount cannot be greater than maximum amount.", "INVALID_AMOUNT_RANGE");
        }

        return null;
    }

    private static (string Message, string Code)? ValidateCondition(RuleCondition? condition, int position)
    {
        if (condition is null)
        {
            return ($"Condition {position} is empty.", "INVALID_CONDITION");
        }

        if (!Enum.IsDefined(condition.Field) || !Enum.IsDefined(condition.MatchType))
        {
            return ($"Condition {position} has an unknown field or match type.", "INVALID_CONDITION");
        }

        if (string.IsNullOrWhiteSpace(condition.Pattern))
        {
            return ($"Condition {position}: the pattern is required.", "INVALID_PATTERN");
        }

        if (condition.Pattern.Trim().Length > MaxPatternLength)
        {
            return ($"Condition {position}: the pattern cannot exceed {MaxPatternLength} characters.", "PATTERN_TOO_LONG");
        }

        if (condition.MatchType == RuleMatchType.Regex)
        {
            try
            {
                _ = new Regex(condition.Pattern.Trim(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException ex)
            {
                return ($"Condition {position}: invalid regular expression: {ex.Message}", "INVALID_REGEX");
            }
        }

        return null;
    }

    /// <summary>
    /// Trims every pattern. Call only after <see cref="ValidateRuleInput"/> succeeded.
    /// </summary>
    internal static List<RuleCondition> NormalizeConditions(IReadOnlyList<RuleCondition> conditions) =>
        conditions.Select(c => c with { Pattern = c.Pattern.Trim() }).ToList();

    /// <summary>
    /// The trimmed name, or the first include pattern when the name is blank; at most 150 characters.
    /// </summary>
    internal static string BuildRuleName(string? name, IReadOnlyList<RuleCondition> conditions)
    {
        var trimmedName = string.IsNullOrWhiteSpace(name)
            ? conditions.FirstOrDefault(c => !c.IsExclude)?.Pattern.Trim() ?? string.Empty
            : name.Trim();

        return trimmedName.Length > MaxRuleNameLength ? trimmedName[..MaxRuleNameLength] : trimmedName;
    }

    private static async Task<Result<(string CategoryName, string? SubcategoryName)?>> ValidateCategoriesAsync(
        ApplicationDbContext context,
        string userId,
        Guid categoryId,
        Guid? subcategoryId,
        CancellationToken cancellationToken)
    {
        var category = await context.Categories
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == categoryId && c.UserId == userId && c.ParentCategoryId == null, cancellationToken);

        if (category is null)
        {
            return Result<(string CategoryName, string? SubcategoryName)?>.Failure("Selected parent category was not found.", "INVALID_CATEGORY");
        }

        string? subcategoryName = null;
        if (subcategoryId.HasValue)
        {
            var sub = await context.Categories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == subcategoryId.Value && c.UserId == userId, cancellationToken);

            if (sub is null || sub.ParentCategoryId != categoryId)
            {
                return Result<(string CategoryName, string? SubcategoryName)?>.Failure(
                    "Selected subcategory does not belong to the selected parent category.",
                    "INVALID_SUBCATEGORY");
            }

            subcategoryName = sub.Name;
        }

        return Result<(string CategoryName, string? SubcategoryName)?>.Success((category.Name, subcategoryName));
    }
}
