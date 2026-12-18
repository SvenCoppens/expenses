using Expenses.Models.Enums;

namespace Expenses.Services.TransactionGroups;

/// <summary>
/// Derived values of a transaction group. Shared by the group service, the Transactions list and the dashboard so
/// every view agrees on a group's net, date and category.
/// </summary>
public static class TransactionGroupCalculator
{
    public readonly record struct Member(
        Guid Id,
        DateOnly Date,
        decimal Amount,
        TransactionType Type,
        Guid? CategoryId,
        Guid? SubcategoryId,
        DateTime CreatedAtUtc);

    public readonly record struct EffectiveCategory(Guid? CategoryId, Guid? SubcategoryId);

    /// <summary>Expenses minus refunds.</summary>
    public static decimal NetAmount(IEnumerable<Member> members) =>
        members.Sum(m => m.Type.SpendAmount(m.Amount));

    /// <summary>The earliest expense's date; the earliest member's date when there are only refunds.</summary>
    public static DateOnly? GroupDate(IReadOnlyCollection<Member> members)
    {
        if (members.Count == 0)
        {
            return null;
        }

        var expenses = members.Where(m => m.Type == TransactionType.Expense).ToList();
        return expenses.Count > 0 ? expenses.Min(m => m.Date) : members.Min(m => m.Date);
    }

    /// <summary>
    /// The override when one is set; otherwise the category of the largest categorized expense
    /// (or the largest categorized member when the group has no categorized expense).
    /// </summary>
    public static EffectiveCategory ResolveCategory(
        Guid? overrideCategoryId,
        Guid? overrideSubcategoryId,
        IEnumerable<Member> members)
    {
        if (overrideCategoryId.HasValue)
        {
            return new EffectiveCategory(overrideCategoryId, overrideSubcategoryId);
        }

        var categorized = members.Where(m => m.CategoryId.HasValue).ToList();
        var source = categorized.Where(m => m.Type == TransactionType.Expense).ToList();
        if (source.Count == 0)
        {
            source = categorized;
        }

        var largest = source
            .OrderByDescending(m => m.Amount)
            .ThenBy(m => m.Date)
            .ThenBy(m => m.CreatedAtUtc)
            .Cast<Member?>()
            .FirstOrDefault();

        return largest is { } member
            ? new EffectiveCategory(member.CategoryId, member.SubcategoryId)
            : new EffectiveCategory(null, null);
    }
}
