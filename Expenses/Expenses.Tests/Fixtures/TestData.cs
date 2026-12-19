using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Tests.Fixtures;

/// <summary>
/// Builds DTOs for tests with sensible defaults, so a test names only the fields it cares about. When a DTO gains a
/// field, only the builder here changes. Anything not covered by a parameter can still be set with <c>with { }</c>.
/// </summary>
public static class TestData
{
    /// <summary>A category as the category service returns it. Without <paramref name="parentId"/> it is a main category.</summary>
    public static CategoryDto Category(
        string name,
        Guid? id = null,
        Guid? parentId = null,
        string? color = null,
        string? icon = null,
        int displayOrder = 1,
        IReadOnlyList<CategoryDto>? subcategories = null,
        SpendingNecessity? necessity = null,
        SpendingNecessity effectiveNecessity = SpendingNecessity.Discretionary) =>
        new(
            Id: id ?? Guid.NewGuid(),
            Name: name,
            ParentCategoryId: parentId,
            ColorCode: color,
            Icon: icon,
            DisplayOrder: displayOrder,
            Subcategories: subcategories ?? [],
            Necessity: necessity,
            EffectiveNecessity: effectiveNecessity);

    /// <summary>A transaction as the transaction service returns it; uncategorized unless a category is given.</summary>
    public static TransactionDto Transaction(
        string description,
        decimal amount,
        DateOnly date,
        TransactionType type = TransactionType.Expense,
        Guid? id = null,
        Guid? categoryId = null,
        string? categoryName = null,
        Guid? subcategoryId = null,
        string? subcategoryName = null,
        string? notes = null,
        PaymentMethod paymentMethod = PaymentMethod.Bank) =>
        new(
            Id: id ?? Guid.NewGuid(),
            Date: date,
            Amount: amount,
            Description: description,
            Type: type,
            CategoryId: categoryId,
            CategoryName: categoryName,
            SubcategoryId: subcategoryId,
            SubcategoryName: subcategoryName,
            Notes: notes,
            CreatedAtUtc: DateTime.UtcNow,
            PaymentMethod: paymentMethod);
}
