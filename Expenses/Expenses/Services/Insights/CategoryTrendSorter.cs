using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Insights;

/// <summary>Orders the rows of the Trends table (and their subcategory rows the same way).</summary>
public static class CategoryTrendSorter
{
    public static IReadOnlyList<CategoryTrendRowDto> Sort(IEnumerable<CategoryTrendRowDto> rows, CategoryTrendSort sort)
    {
        var ordered = sort switch
        {
            CategoryTrendSort.SelectedMonthTotal => rows
                .OrderByDescending(r => r.SelectedAmount)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            CategoryTrendSort.Name => rows
                .OrderBy(r => r.Kind == TrendRowKind.Uncategorized)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            // Rows without a baseline can't show an increase: they go last.
            _ => rows
                .OrderBy(r => r.DeltaAmount is null)
                .ThenByDescending(r => r.DeltaAmount ?? 0m)
                .ThenByDescending(r => r.SelectedAmount)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
        };

        return ordered
            .Select(r => r.Subcategories.Count > 1 ? r with { Subcategories = Sort(r.Subcategories, sort) } : r)
            .ToList();
    }
}
