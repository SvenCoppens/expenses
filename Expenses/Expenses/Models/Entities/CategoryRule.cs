using Expenses.Models.Enums;

namespace Expenses.Models.Entities;

public class CategoryRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Priority { get; set; }
    public bool IsEnabled { get; set; } = true;
    /// <summary>
    /// Include conditions (any of them must match) and exclude conditions (none of them may match).
    /// </summary>
    public List<RuleCondition> Conditions { get; set; } = [];
    public TransactionType? TransactionTypeFilter { get; set; }
    public decimal? MinAmount { get; set; }
    public decimal? MaxAmount { get; set; }
    public Guid CategoryId { get; set; }
    public Guid? SubcategoryId { get; set; }

    /// <summary>
    /// When true, a matching Income transaction becomes a Refund (money paid back). Ignored for other types.
    /// </summary>
    public bool MarkAsRefund { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    // Navigation properties
    public Category? Category { get; set; }
    public Category? Subcategory { get; set; }
}
