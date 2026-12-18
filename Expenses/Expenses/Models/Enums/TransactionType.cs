namespace Expenses.Models.Enums;

// Values are stored as integers in SQLite: never renumber existing members.
public enum TransactionType
{
    Expense = 1,
    Income = 2,
    Transfer = 3,

    /// <summary>
    /// Money paid back for an earlier expense (shared costs, returned purchases, insurance paybacks).
    /// It reduces the spending of its category instead of counting as income.
    /// </summary>
    Refund = 4
}

public static class TransactionTypeExtensions
{
    /// <summary>
    /// The amount a transaction adds to spending: positive for an expense, negative for a refund,
    /// zero for income and transfers. Every netted expense total must be built from this.
    /// </summary>
    public static decimal SpendAmount(this TransactionType type, decimal amount) => type switch
    {
        TransactionType.Expense => amount,
        TransactionType.Refund => -amount,
        _ => 0m
    };

    /// <summary>True for the types that count towards spending (Expense and Refund).</summary>
    public static bool AffectsSpending(this TransactionType type) =>
        type is TransactionType.Expense or TransactionType.Refund;
}
