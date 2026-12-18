namespace Expenses.Models.Enums;

/// <summary>How transaction groups are shown on the dashboard and the Transactions page.</summary>
public enum DashboardViewMode
{
    /// <summary>A group is one entry: its net, on its group date, in its effective category.</summary>
    TransactionGroups = 0,

    /// <summary>Every transaction on its own date and in its own category.</summary>
    Items = 1
}
