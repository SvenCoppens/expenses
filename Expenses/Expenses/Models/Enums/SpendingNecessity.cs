namespace Expenses.Models.Enums;

/// <summary>
/// Whether spending in a category is something the user has to pay without big life changes (essential)
/// or something they can cut (discretionary). Set on main categories; a subcategory may override it.
/// Always resolve through <c>SpendingNecessityResolver</c>.
/// </summary>
public enum SpendingNecessity
{
    Discretionary = 0,
    Essential = 1
}
