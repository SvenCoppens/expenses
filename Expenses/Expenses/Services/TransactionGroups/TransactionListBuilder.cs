using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.TransactionGroups;

/// <summary>
/// Builds the rows of the Transactions page in the Transaction groups view: a group is one row when any of its
/// members matches the filters, and it always counts with its full net.
/// </summary>
public static class TransactionListBuilder
{
    /// <param name="matchingTransactions">
    /// The transactions that match the active filters, in display order (the service sorts them).
    /// </param>
    /// <param name="transactionGroups">
    /// The groups those transactions belong to, with all their members (also the ones that don't match).
    /// </param>
    /// <remarks>
    /// Keeps the order of <paramref name="matchingTransactions"/>: a group row takes the place of its first
    /// matching member, so rows never jump around compared with the Items view.
    /// </remarks>
    public static IReadOnlyList<TransactionListItem> Build(
        IReadOnlyList<TransactionDto> matchingTransactions,
        IReadOnlyList<TransactionGroupDto> transactionGroups)
    {
        var groupsById = transactionGroups.ToDictionary(g => g.Id);
        var matchingIdsByGroup = matchingTransactions
            .Where(t => t.TransactionGroupId is { } id && groupsById.ContainsKey(id))
            .GroupBy(t => t.TransactionGroupId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Id).ToHashSet());

        var items = new List<TransactionListItem>(matchingTransactions.Count);
        var placedGroups = new HashSet<Guid>();

        foreach (var transaction in matchingTransactions)
        {
            if (transaction.TransactionGroupId is not { } groupId || !groupsById.TryGetValue(groupId, out var group))
            {
                items.Add(new TransactionListItem(transaction, null, [], AllMembersMatch: true));
                continue;
            }

            if (!placedGroups.Add(groupId))
            {
                continue;
            }

            // Use the group's own copies so every member row shows the same data, in the group's order.
            var matchingIds = matchingIdsByGroup[groupId];
            var matchingMembers = group.Members.Where(m => matchingIds.Contains(m.Id)).ToList();
            var allMatch = matchingMembers.Count == group.ItemCount;
            items.Add(new TransactionListItem(null, group, matchingMembers, allMatch));
        }

        return items;
    }

    /// <summary>
    /// Summary bar totals. A shown group counts with its full net; Items-view rows are passed in as single
    /// transactions, so both views share this calculation.
    /// </summary>
    public static TransactionListSummary Summarize(IReadOnlyList<TransactionListItem> items)
    {
        var totalIncome = 0m;
        var netExpenses = 0m;

        foreach (var item in items)
        {
            if (item.Group is { } group)
            {
                netExpenses += group.NetAmount;
            }
            else if (item.Transaction is { } transaction)
            {
                if (transaction.Type == TransactionType.Income)
                {
                    totalIncome += transaction.Amount;
                }

                netExpenses += transaction.Type.SpendAmount(transaction.Amount);
            }
        }

        return new TransactionListSummary(items.Count, totalIncome, netExpenses, totalIncome - netExpenses);
    }

    /// <summary>The Items view: every matching transaction is its own row.</summary>
    public static IReadOnlyList<TransactionListItem> BuildItems(IReadOnlyList<TransactionDto> matchingTransactions) =>
        matchingTransactions
            .Select(t => new TransactionListItem(t, null, [], AllMembersMatch: true))
            .ToList();
}
