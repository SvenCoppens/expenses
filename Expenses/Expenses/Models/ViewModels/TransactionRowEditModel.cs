using System.ComponentModel.DataAnnotations;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Models.ViewModels;

public class TransactionRowEditModel
{
    public Guid Id { get; set; }

    [Required(ErrorMessage = "Date is required.")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Required(ErrorMessage = "Amount is required.")]
    [Range(0.01, 1_000_000_000, ErrorMessage = "Amount must be greater than zero.")]
    public decimal? Amount { get; set; }

    [Required(ErrorMessage = "Description is required.")]
    [StringLength(250, ErrorMessage = "Description cannot exceed 250 characters.")]
    public string Description { get; set; } = string.Empty;

    public TransactionType Type { get; set; } = TransactionType.Expense;

    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Bank;

    public Guid? CategoryId { get; set; }

    public Guid? SubcategoryId { get; set; }

    [StringLength(1000, ErrorMessage = "Notes cannot exceed 1000 characters.")]
    public string? Notes { get; set; }

    /// <summary>The group the transaction should be in after saving (null = none).</summary>
    public Guid? TransactionGroupId { get; set; }

    /// <summary>The group it was in when editing started.</summary>
    public Guid? OriginalTransactionGroupId { get; set; }

    /// <summary>Set when "New transaction group…" is chosen: the name of the group to create.</summary>
    [StringLength(100, ErrorMessage = "A transaction group name cannot exceed 100 characters.")]
    public string? NewTransactionGroupName { get; set; }

    public bool CreatesNewTransactionGroup { get; set; }

    public bool TransactionGroupChanged =>
        CreatesNewTransactionGroup || TransactionGroupId != OriginalTransactionGroupId;

    public static TransactionRowEditModel FromDto(TransactionDto dto) => new()
    {
        TransactionGroupId = dto.TransactionGroupId,
        OriginalTransactionGroupId = dto.TransactionGroupId,
        Id = dto.Id,
        Date = dto.Date,
        Amount = dto.Amount,
        Description = dto.Description,
        Type = dto.Type,
        PaymentMethod = dto.PaymentMethod,
        CategoryId = dto.CategoryId,
        SubcategoryId = dto.SubcategoryId,
        Notes = dto.Notes
    };

    public UpdateTransactionRequest ToRequest() => new(
        Date: Date,
        Amount: Amount ?? 0m,
        Description: Description?.Trim() ?? string.Empty,
        Type: Type,
        CategoryId: CategoryId,
        SubcategoryId: SubcategoryId,
        Notes: Notes?.Trim(),
        PaymentMethod: PaymentMethod
    );
}
