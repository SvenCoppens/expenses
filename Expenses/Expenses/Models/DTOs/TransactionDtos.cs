using Expenses.Models.Enums;

namespace Expenses.Models.DTOs;

public sealed record TransactionDto(
    Guid Id,
    DateOnly Date,
    decimal Amount,
    string Description,
    TransactionType Type,
    Guid? CategoryId,
    string? CategoryName,
    Guid? SubcategoryId,
    string? SubcategoryName,
    string? Notes,
    DateTime CreatedAtUtc,
    PaymentMethod PaymentMethod = PaymentMethod.Bank,
    Guid? TransactionGroupId = null,
    string? TransactionGroupName = null,
    // Set only on a row that stands for a whole transaction group (dashboard, Transaction groups view):
    // the number of transactions in it. Amount and Type then hold the group's net.
    int? TransactionGroupItemCount = null
)
{
    public bool IsTransactionGroupRow => TransactionGroupItemCount.HasValue;
}

public sealed record CreateTransactionRequest(
    DateOnly Date,
    decimal Amount,
    string Description,
    TransactionType Type,
    Guid? CategoryId = null,
    Guid? SubcategoryId = null,
    string? Notes = null,
    PaymentMethod PaymentMethod = PaymentMethod.Bank
);

public sealed record UpdateTransactionRequest(
    DateOnly Date,
    decimal Amount,
    string Description,
    TransactionType Type,
    Guid? CategoryId = null,
    Guid? SubcategoryId = null,
    string? Notes = null,
    // Null keeps the transaction's current payment method (omitted vs explicitly set).
    PaymentMethod? PaymentMethod = null
);

public sealed record TransactionFilter(
    DateOnly? StartDate = null,
    DateOnly? EndDate = null,
    IReadOnlyList<Guid>? CategoryIds = null,
    TransactionType? Type = null,
    string? SearchTerm = null,
    IReadOnlyList<TransactionType>? Types = null,
    // When true, transactions without a category also match the category filter (OR-ed with CategoryIds).
    bool IncludeUncategorized = false,
    IReadOnlyList<PaymentMethod>? PaymentMethods = null,
    // Only the members of this transaction group.
    Guid? TransactionGroupId = null
);
