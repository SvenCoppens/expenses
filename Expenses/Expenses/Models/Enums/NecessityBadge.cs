namespace Expenses.Models.Enums;

/// <summary>
/// Badge for a main category in the dashboard breakdown, from its spending in the period:
/// all of it essential, a mix of essential and discretionary, or all discretionary (no badge).
/// </summary>
public enum NecessityBadge
{
    None = 0,
    Essential = 1,
    Mixed = 2
}
