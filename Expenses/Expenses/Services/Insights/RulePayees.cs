using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.PayPal;
using Expenses.Services.Rules;

namespace Expenses.Services.Insights;

/// <summary>
/// Recognises payees for recurring payments and new-merchant signals: the payee of an expense is the category rule
/// that matches it (first enabled rule by priority, as on import). Expenses that no rule matches have no payee.
/// Unenriched PayPal debits are left out: their text names PayPal, not who was paid.
/// </summary>
public static class RulePayees
{
    /// <param name="Expenses">The payee's expenses, oldest first.</param>
    public sealed record Payee(CategoryRuleDto Rule, IReadOnlyList<Transaction> Expenses);

    /// <param name="UnenrichedPayPalCount">Expenses skipped because they are PayPal debits without their merchant.</param>
    public sealed record Grouping(IReadOnlyList<Payee> Payees, int UnenrichedPayPalCount);

    public static Grouping Group(IEnumerable<Transaction> transactions, IReadOnlyList<CategoryRuleDto> rules)
    {
        var unenrichedPayPal = 0;
        var byRule = new Dictionary<Guid, List<Transaction>>();

        foreach (var expense in transactions.Where(t => t.Type == TransactionType.Expense))
        {
            if (PayPalText.IsUnenriched(expense.Description))
            {
                unenrichedPayPal++;
                continue;
            }

            // The recipient is not stored on transactions, so recipient conditions don't match here.
            var match = CategoryRuleEvaluator.Evaluate(
                rules,
                new RuleMatchCandidate(expense.Description, null, expense.Notes, expense.Type, expense.Amount));
            if (match is null)
            {
                continue;
            }

            if (!byRule.TryGetValue(match.RuleId, out var expenses))
            {
                expenses = [];
                byRule[match.RuleId] = expenses;
            }

            expenses.Add(expense);
        }

        var rulesById = rules.ToDictionary(r => r.Id);
        var payees = byRule
            .Select(entry => new Payee(
                rulesById[entry.Key],
                entry.Value.OrderBy(t => t.Date).ThenBy(t => t.CreatedAtUtc).ToList()))
            .ToList();

        return new Grouping(payees, unenrichedPayPal);
    }

    public static RecurringPaymentDetector.Payment ToPayment(Transaction expense) =>
        new(expense.Id, expense.Date, expense.Amount, expense.Description);
}
