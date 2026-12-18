namespace Expenses.Models.Enums;

/// <summary>What a row of the Insights Trends table stands for.</summary>
public enum TrendRowKind
{
    Category = 0,
    Subcategory = 1,
    Uncategorized = 2,
    Total = 3,
    Essential = 4,
    Discretionary = 5
}
