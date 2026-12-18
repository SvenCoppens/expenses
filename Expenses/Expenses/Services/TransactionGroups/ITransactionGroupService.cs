using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.TransactionGroups;

public interface ITransactionGroupService
{
    /// <summary>All of the user's transaction groups, with their members and derived values.</summary>
    Task<Result<IReadOnlyList<TransactionGroupDto>>> GetTransactionGroupsAsync(
        string userId,
        CancellationToken cancellationToken = default);

    /// <summary>The given groups (unknown or foreign ids are skipped), with all their members.</summary>
    Task<Result<IReadOnlyList<TransactionGroupDto>>> GetTransactionGroupsByIdsAsync(
        string userId,
        IReadOnlyCollection<Guid> transactionGroupIds,
        CancellationToken cancellationToken = default);

    Task<Result<TransactionGroupDto>> GetTransactionGroupAsync(
        string userId,
        Guid transactionGroupId,
        CancellationToken cancellationToken = default);

    /// <summary>Creates a group and adds the given transactions to it (moving them out of any other group).</summary>
    Task<Result<TransactionGroupMembershipResult>> CreateTransactionGroupAsync(
        string userId,
        CreateTransactionGroupRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds transactions to a group. Transfers are rejected; Income is rejected unless
    /// <paramref name="convertIncomeToRefund"/> is true, in which case it becomes a Refund.
    /// </summary>
    Task<Result<TransactionGroupMembershipResult>> AddTransactionsAsync(
        string userId,
        Guid transactionGroupId,
        IReadOnlyList<Guid> transactionIds,
        bool convertIncomeToRefund = false,
        CancellationToken cancellationToken = default);

    /// <summary>Takes the transactions out of their group. Groups left empty are deleted.</summary>
    Task<Result<int>> RemoveTransactionsAsync(
        string userId,
        IReadOnlyList<Guid> transactionIds,
        CancellationToken cancellationToken = default);

    /// <summary>Renames the group and sets or clears its category override and notes.</summary>
    Task<Result<TransactionGroupDto>> UpdateTransactionGroupAsync(
        string userId,
        Guid transactionGroupId,
        UpdateTransactionGroupRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Dissolves the group. Its transactions are kept.</summary>
    Task<Result> DeleteTransactionGroupAsync(
        string userId,
        Guid transactionGroupId,
        CancellationToken cancellationToken = default);
}
