using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record CategoryDto(
    Guid Id,
    string Name,
    Guid? ParentCategoryId,
    string? ColorCode,
    string? Icon,
    int DisplayOrder,
    IReadOnlyList<CategoryDto> Subcategories,
    // Stored value: never null on a main category; null on a subcategory = inherit from its main category.
    SpendingNecessity? Necessity = null,
    // What it resolves to (SpendingNecessityResolver).
    SpendingNecessity EffectiveNecessity = SpendingNecessity.Discretionary
);

public sealed record CreateCategoryRequest(
    string Name,
    Guid? ParentCategoryId = null,
    string? ColorCode = null,
    string? Icon = null,
    int DisplayOrder = 0,
    // Null: Discretionary for a main category, inherit for a subcategory.
    SpendingNecessity? Necessity = null
);

public sealed record MoveSubcategoryResult(
    CategoryDto Subcategory,
    string OldParentName,
    string NewParentName,
    int TransactionsMoved,
    int RulesMoved
);

public sealed record MoveMainCategoryResult(
    CategoryDto Category,
    string NewParentName,
    IReadOnlyList<string> LiftedSubcategoryNames,
    int TransactionsMoved,
    int RulesMoved
);

public sealed record DeleteCategoryResult(
    string CategoryName,
    int TransactionsUncategorized,
    int RulesDeleted
);

// Edits a category in place; moving it to another parent is MoveSubcategoryAsync / MoveMainCategoryUnderAsync,
// which also carry its transactions and rules along.
// Necessity is required on purpose: leaving it out must not silently reset a subcategory to "inherit".
// Null on a main category keeps its current value.
public sealed record UpdateCategoryRequest(
    string Name,
    SpendingNecessity? Necessity,
    string? ColorCode = null,
    string? Icon = null,
    int DisplayOrder = 0
);
