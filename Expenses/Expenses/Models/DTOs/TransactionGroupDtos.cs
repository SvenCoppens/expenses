namespace Expenses.Models.DTOs;

/// <summary>
/// A transaction group with its derived values. <see cref="Members"/> is empty when the caller only asked for
/// summaries.
/// </summary>
public sealed record TransactionGroupDto(
    Guid Id,
    string Name,
    string? Notes,
    // Date of the earliest expense (or the earliest member when there are only refunds).
    DateOnly? GroupDate,
    DateOnly? FirstDate,
    DateOnly? LastDate,
    int ItemCount,
    // Expenses minus refunds: positive = net cost, negative = more paid back than spent.
    decimal NetAmount,
    Guid? EffectiveCategoryId,
    string? EffectiveCategoryName,
    Guid? EffectiveSubcategoryId,
    string? EffectiveSubcategoryName,
    // The user's override; null when the category is derived from the largest expense.
    Guid? CategoryOverrideId,
    Guid? SubcategoryOverrideId,
    IReadOnlyList<TransactionDto> Members
);

public sealed record CreateTransactionGroupRequest(
    string Name,
    IReadOnlyList<Guid> TransactionIds,
    // Income members are only accepted (and turned into refunds) when the user confirmed it.
    bool ConvertIncomeToRefund = false,
    string? Notes = null,
    Guid? CategoryId = null,
    Guid? SubcategoryId = null
);

public sealed record UpdateTransactionGroupRequest(
    string Name,
    string? Notes = null,
    // Null clears the override: the category is derived from the largest expense again.
    Guid? CategoryId = null,
    Guid? SubcategoryId = null
);

public sealed record TransactionGroupMembershipResult(
    Guid TransactionGroupId,
    int AddedCount,
    int MovedFromOtherGroupCount,
    int ConvertedToRefundCount,
    int DeletedEmptyGroupCount
);

/// <summary>A row on the Transactions page: a single transaction or a whole transaction group.</summary>
public sealed record TransactionListItem(
    TransactionDto? Transaction,
    TransactionGroupDto? Group,
    // Group rows only: the members that match the active filters (all members when nothing filters them out).
    IReadOnlyList<TransactionDto> MatchingMembers,
    bool AllMembersMatch)
{
    public bool IsGroup => Group is not null;
}

public sealed record TransactionListSummary(
    int ItemCount,
    decimal TotalIncome,
    // Expenses minus refunds.
    decimal NetExpenses,
    decimal NetBalance
);
