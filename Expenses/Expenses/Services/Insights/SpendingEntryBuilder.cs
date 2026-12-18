using Expenses.Data;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.TransactionGroups;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services.Insights;

/// <summary>
/// Turns the transactions of a period into the entries that analytics count, applying the
/// "Transaction groups | Items" view. Shared by the dashboard and Insights so both count groups the same way.
/// </summary>
public static class SpendingEntryBuilder
{
    /// <param name="Entries">What analytics count: transactions, and in the Transaction groups view one synthesized row per group.</param>
    /// <param name="Counted">The real transactions behind the entries.</param>
    /// <param name="GroupsBeyondPeriodCount">Groups with members both inside and outside the period.</param>
    /// <param name="GroupItemCounts">Member count per synthesized group entry.</param>
    public sealed record SpendingEntries(
        List<Transaction> Entries,
        List<Transaction> Counted,
        int GroupsBeyondPeriodCount,
        IReadOnlyDictionary<Guid, int> GroupItemCounts);

    /// <summary>
    /// Items view: every transaction in the period is an entry. Transaction groups view: a group is in the period
    /// when its group date is; it then counts with all its members (also those dated outside the period) as one
    /// synthesized entry on the group date, in its effective category. Members of groups dated outside the period
    /// don't count. Loads the members of the period's groups with one extra query.
    /// </summary>
    /// <param name="loadCategories">Also load the effective categories of synthesized entries (needed for names and colours).</param>
    public static async Task<SpendingEntries> BuildAsync(
        ApplicationDbContext context,
        string userId,
        List<Transaction> inPeriod,
        DateOnly? startDate,
        DateOnly? endDate,
        DashboardViewMode viewMode,
        bool loadCategories,
        CancellationToken cancellationToken)
    {
        var groupIds = inPeriod
            .Where(t => t.TransactionGroupId.HasValue)
            .Select(t => t.TransactionGroupId!.Value)
            .Distinct()
            .ToList();

        if (groupIds.Count == 0)
        {
            return new SpendingEntries(inPeriod, inPeriod, 0, new Dictionary<Guid, int>());
        }

        bool InPeriod(DateOnly date) =>
            (!startDate.HasValue || date >= startDate.Value) && (!endDate.HasValue || date <= endDate.Value);

        var membersQuery = context.Transactions
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.TransactionGroupId.HasValue && groupIds.Contains(t.TransactionGroupId.Value));
        if (loadCategories)
        {
            membersQuery = membersQuery.Include(t => t.Category).Include(t => t.Subcategory);
        }

        var members = await membersQuery.ToListAsync(cancellationToken);
        var membersByGroup = members.GroupBy(t => t.TransactionGroupId!.Value).ToDictionary(g => g.Key, g => g.ToList());

        var groupsBeyondPeriod = membersByGroup.Values.Count(m => m.Any(t => !InPeriod(t.Date)));

        if (viewMode == DashboardViewMode.Items)
        {
            return new SpendingEntries(inPeriod, inPeriod, groupsBeyondPeriod, new Dictionary<Guid, int>());
        }

        var groups = await context.TransactionGroups
            .AsNoTracking()
            .Where(g => g.UserId == userId && groupIds.Contains(g.Id))
            .ToListAsync(cancellationToken);

        var entries = inPeriod
            .Where(t => !t.TransactionGroupId.HasValue || !membersByGroup.ContainsKey(t.TransactionGroupId.Value))
            .ToList();
        var counted = new List<Transaction>(entries);
        var itemCounts = new Dictionary<Guid, int>();
        var synthesized = new List<(Transaction Entry, Guid? CategoryId, Guid? SubcategoryId)>();

        foreach (var group in groups)
        {
            if (!membersByGroup.TryGetValue(group.Id, out var groupMembers))
            {
                continue;
            }

            var calculatorMembers = groupMembers.Select(ToCalculatorMember).ToList();
            var groupDate = TransactionGroupCalculator.GroupDate(calculatorMembers);
            if (groupDate is null || !InPeriod(groupDate.Value))
            {
                continue;
            }

            counted.AddRange(groupMembers);

            var net = TransactionGroupCalculator.NetAmount(calculatorMembers);
            var effective = TransactionGroupCalculator.ResolveCategory(group.CategoryId, group.SubcategoryId, calculatorMembers);

            var entry = new Transaction
            {
                Id = group.Id,
                UserId = userId,
                Date = groupDate.Value,
                // A group that got more back than it cost counts as a refund in its category (clamped there).
                Type = net >= 0m ? TransactionType.Expense : TransactionType.Refund,
                Amount = Math.Abs(net),
                Description = group.Name,
                Notes = group.Notes,
                CategoryId = effective.CategoryId,
                SubcategoryId = effective.CategoryId.HasValue ? effective.SubcategoryId : null,
                TransactionGroupId = group.Id,
                TransactionGroup = group,
                CreatedAtUtc = group.CreatedAtUtc
            };

            itemCounts[group.Id] = groupMembers.Count;
            synthesized.Add((entry, entry.CategoryId, entry.SubcategoryId));
            entries.Add(entry);
        }

        if (loadCategories)
        {
            // Effective categories need their name and color: one query for all of them.
            var categoryIds = synthesized
                .SelectMany(s => new[] { s.CategoryId, s.SubcategoryId })
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

            var categories = categoryIds.Count == 0
                ? new Dictionary<Guid, Category>()
                : await context.Categories
                    .AsNoTracking()
                    .Where(c => c.UserId == userId && categoryIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, cancellationToken);

            foreach (var (entry, categoryId, subcategoryId) in synthesized)
            {
                entry.Category = categoryId.HasValue ? categories.GetValueOrDefault(categoryId.Value) : null;
                entry.Subcategory = subcategoryId.HasValue ? categories.GetValueOrDefault(subcategoryId.Value) : null;
            }
        }

        var ordered = entries
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.CreatedAtUtc)
            .ToList();

        return new SpendingEntries(ordered, counted, groupsBeyondPeriod, itemCounts);
    }

    private static TransactionGroupCalculator.Member ToCalculatorMember(Transaction t) =>
        new(t.Id, t.Date, t.Amount, t.Type, t.CategoryId, t.SubcategoryId, t.CreatedAtUtc);
}
