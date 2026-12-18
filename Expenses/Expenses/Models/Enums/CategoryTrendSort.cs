namespace Expenses.Models.Enums;

/// <summary>Row order of the Insights Trends table.</summary>
public enum CategoryTrendSort
{
    /// <summary>Largest increase vs. the category's normal spending (euros) first; rows without a baseline last.</summary>
    IncreaseVsBaseline = 0,

    /// <summary>Highest spending in the selected month first.</summary>
    SelectedMonthTotal = 1,

    /// <summary>Alphabetical.</summary>
    Name = 2
}
