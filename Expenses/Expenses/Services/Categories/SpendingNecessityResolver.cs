using Expenses.Models.Entities;
using Expenses.Models.Enums;

namespace Expenses.Services.Categories;

/// <summary>
/// The one place that decides whether spending is essential or discretionary: a subcategory's own value wins,
/// otherwise its main category's, otherwise (uncategorized, or a main category without a value) discretionary.
/// </summary>
public static class SpendingNecessityResolver
{
    public const SpendingNecessity Default = SpendingNecessity.Discretionary;

    public static SpendingNecessity Resolve(SpendingNecessity? mainCategory, SpendingNecessity? subcategory) =>
        subcategory ?? mainCategory ?? Default;

    public static SpendingNecessity Resolve(Category? mainCategory, Category? subcategory) =>
        Resolve(mainCategory?.Necessity, subcategory?.Necessity);

    /// <summary>
    /// The value to store on a subcategory that should keep resolving to <paramref name="effective"/> under a main
    /// category whose value is <paramref name="newParent"/>: null (inherit) when they match, otherwise an override.
    /// </summary>
    public static SpendingNecessity? AsSubcategoryValue(SpendingNecessity effective, SpendingNecessity? newParent) =>
        effective == Resolve(newParent, null) ? null : effective;
}
