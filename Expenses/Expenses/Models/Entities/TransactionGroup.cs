namespace Expenses.Models.Entities;

/// <summary>
/// Links related expenses and refunds (an evening out, a trip) so they can be shown as one item.
/// Amount and date are not stored: they are derived from the member transactions.
/// </summary>
public class TransactionGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Optional category override. When null, the group's effective category is the category of its largest expense.
    /// </summary>
    public Guid? CategoryId { get; set; }

    public Guid? SubcategoryId { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    // Navigation properties
    public Category? Category { get; set; }
    public Category? Subcategory { get; set; }
    public ICollection<Transaction> Transactions { get; set; } = [];
}
