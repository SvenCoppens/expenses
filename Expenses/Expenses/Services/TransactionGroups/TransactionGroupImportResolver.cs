using Expenses.Data;
using Expenses.Data.Configurations;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services.TransactionGroups;

/// <summary>
/// Finds or creates the transaction groups named in an import, in one batch: the user's groups are loaded once and
/// missing ones are added to the context (saved with the imported transactions).
/// </summary>
internal static class TransactionGroupImportResolver
{
    public static bool CanJoinGroup(TransactionType type) => type.AffectsSpending();

    public static string? NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        return trimmed.Length > TransactionGroupConfiguration.MaxNameLength
            ? trimmed[..TransactionGroupConfiguration.MaxNameLength]
            : trimmed;
    }

    /// <summary>The group an imported row joins: none for Income/Transfer rows or rows without a group name.</summary>
    public static TransactionGroup? Find(
        IReadOnlyDictionary<string, TransactionGroup> groups,
        TransactionType type,
        string? name)
    {
        var normalized = NormalizeName(name);
        return normalized is not null && CanJoinGroup(type) && groups.TryGetValue(normalized, out var group)
            ? group
            : null;
    }

    /// <returns>Groups by name (case-insensitive) and how many groups were created.</returns>
    public static async Task<(Dictionary<string, TransactionGroup> Groups, int CreatedCount)> ResolveAsync(
        ApplicationDbContext context,
        string userId,
        IEnumerable<string?> names,
        CancellationToken cancellationToken)
    {
        var wanted = names
            .Select(NormalizeName)
            .Where(n => n is not null)
            .Select(n => n!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var groups = new Dictionary<string, TransactionGroup>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0)
        {
            return (groups, 0);
        }

        var existing = await context.TransactionGroups
            .Where(g => g.UserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var group in existing)
        {
            groups.TryAdd(group.Name, group);
        }

        var created = 0;
        var utcNow = DateTime.UtcNow;
        foreach (var name in wanted.Where(n => !groups.ContainsKey(n)))
        {
            var group = new TransactionGroup
            {
                UserId = userId,
                Name = name,
                CreatedAtUtc = utcNow
            };
            context.TransactionGroups.Add(group);
            groups[name] = group;
            created++;
        }

        return (groups, created);
    }
}
