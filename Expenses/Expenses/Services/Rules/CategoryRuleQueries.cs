using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services.Rules;

/// <summary>
/// The one place that turns stored rules into <see cref="CategoryRuleDto"/>s. Every service that evaluates rules
/// (imports, enrichments, "apply to existing") loads them here, so a change to the rule shape stays in this file.
/// </summary>
internal static class CategoryRuleQueries
{
    /// <summary>Projects rules to DTOs in SQL, with their category and subcategory names.</summary>
    public static IQueryable<CategoryRuleDto> SelectDtos(this IQueryable<CategoryRule> rules) =>
        rules.Select(r => new CategoryRuleDto(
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
            r.MarkAsRefund));

    /// <summary>The DTO of a rule entity that is already loaded, with the names of its (sub)category.</summary>
    public static CategoryRuleDto ToDto(CategoryRule rule, string categoryName, string? subcategoryName) =>
        new(
            rule.Id,
            rule.Name,
            rule.Priority,
            rule.IsEnabled,
            rule.Conditions,
            rule.TransactionTypeFilter,
            rule.MinAmount,
            rule.MaxAmount,
            rule.CategoryId,
            categoryName,
            rule.SubcategoryId,
            subcategoryName,
            rule.MarkAsRefund);

    /// <summary>All rules of the user in evaluation order (priority, then creation time).</summary>
    public static IQueryable<CategoryRule> ForUserInOrder(this IQueryable<CategoryRule> rules, string userId) =>
        rules
            .Where(r => r.UserId == userId)
            .OrderBy(r => r.Priority)
            .ThenBy(r => r.CreatedAtUtc);

    /// <summary>The user's enabled rules in evaluation order, ready for <see cref="CategoryRuleEvaluator"/>.</summary>
    public static Task<List<CategoryRuleDto>> LoadEnabledAsync(
        ApplicationDbContext context,
        string userId,
        CancellationToken cancellationToken) =>
        context.CategoryRules
            .AsNoTracking()
            .ForUserInOrder(userId)
            .Where(r => r.IsEnabled)
            .SelectDtos()
            .ToListAsync(cancellationToken);
}
