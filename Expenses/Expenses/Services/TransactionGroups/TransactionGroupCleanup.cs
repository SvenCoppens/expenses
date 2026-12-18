using Expenses.Data;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services.TransactionGroups;

/// <summary>A transaction group without members is deleted automatically.</summary>
internal static class TransactionGroupCleanup
{
    public static async Task<int> DeleteEmptyGroupsAsync(
        ApplicationDbContext context,
        string userId,
        IReadOnlyCollection<Guid> groupIds,
        CancellationToken cancellationToken)
    {
        if (groupIds.Count == 0)
        {
            return 0;
        }

        return await context.TransactionGroups
            .Where(g => g.UserId == userId && groupIds.Contains(g.Id) && !g.Transactions.Any())
            .ExecuteDeleteAsync(cancellationToken);
    }
}
