using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;

namespace Expenses.Services.Insights;

/// <summary>
/// Net spend (expenses minus refunds) per calendar month, main category and subcategory. The input are the entries
/// of <see cref="SpendingEntryBuilder"/>, so the "Transaction groups | Items" view is already applied: a group
/// counts on its group date in its effective category, items on their own date. Used by the dashboard's monthly
/// figures and by Insights, so both report the same numbers for a month.
/// </summary>
public static class MonthlySpendingCalculator
{
    /// <param name="Net">Expenses minus refunds; negative when refunds exceed expenses (not clamped).</param>
    /// <param name="EntryCount">Number of entries (expenses and refunds) behind the amount.</param>
    public sealed record Cell(
        int Year,
        int Month,
        Guid? CategoryId,
        Guid? SubcategoryId,
        SpendingNecessity Necessity,
        decimal Net,
        int EntryCount)
    {
        /// <summary>The amount to show: the net clamped at 0.</summary>
        public decimal Shown => Math.Max(0m, Net);

        /// <summary>How much refunds exceeded expenses (0 when they didn't).</summary>
        public decimal RefundSurplus => Math.Max(0m, -Net);
    }

    /// <summary>One cell per (month, category, subcategory) with spending entries; income and transfers are ignored.</summary>
    public static IReadOnlyList<Cell> Calculate(IEnumerable<Transaction> entries) =>
        entries
            .Where(t => t.Type.AffectsSpending())
            .GroupBy(t => new { t.Date.Year, t.Date.Month, t.CategoryId, SubcategoryId = t.CategoryId.HasValue ? t.SubcategoryId : null })
            .Select(g => new Cell(
                g.Key.Year,
                g.Key.Month,
                g.Key.CategoryId,
                g.Key.SubcategoryId,
                // Every entry of a cell has the same main category and subcategory.
                NecessityOf(g.First()),
                g.Sum(t => t.Type.SpendAmount(t.Amount)),
                g.Count()))
            .OrderBy(c => c.Year)
            .ThenBy(c => c.Month)
            .ToList();

    /// <summary>Uncategorized spending is discretionary; otherwise the entry's (sub)category decides.</summary>
    public static SpendingNecessity NecessityOf(Transaction t) =>
        t.CategoryId.HasValue
            ? SpendingNecessityResolver.Resolve(t.Category, t.Subcategory)
            : SpendingNecessityResolver.Default;

    /// <summary>A month as a single number (year * 12 + month - 1), so month ranges are simple integer ranges.</summary>
    public static int MonthKey(int year, int month) => (year * 12) + month - 1;

    public static int MonthKey(DateOnly date) => MonthKey(date.Year, date.Month);

    public static DateOnly FirstDayOf(int monthKey) => new(monthKey / 12, (monthKey % 12) + 1, 1);
}
