using Expenses.Models.Enums;

namespace Expenses.Models.Entities;

/// <summary>
/// The user's verdict on a detected recurring payment. A payee is the category rule that matches its transactions,
/// so the preference belongs to that rule and is deleted with it.
/// </summary>
public class RecurringPaymentPreference
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = string.Empty;
    public Guid CategoryRuleId { get; set; }
    public RecurringPaymentStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    // Navigation properties
    public CategoryRule? CategoryRule { get; set; }
}
