namespace Expenses.Models.Enums;

/// <summary>
/// The account or means a transaction was paid with (or received on). Independent of the category,
/// which says what the money was for.
/// </summary>
public enum PaymentMethod
{
    Bank = 0,
    MealVouchers = 1,
    MobilityBudget = 2,
    Cash = 3
}

public static class PaymentMethodExtensions
{
    public static string ToDisplayName(this PaymentMethod method) => method switch
    {
        PaymentMethod.Bank => "Bank",
        PaymentMethod.MealVouchers => "Maaltijdcheques",
        PaymentMethod.MobilityBudget => "Mobiliteitsbudget",
        PaymentMethod.Cash => "Cash",
        _ => method.ToString()
    };
}
