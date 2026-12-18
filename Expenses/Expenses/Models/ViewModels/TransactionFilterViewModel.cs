using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Models.ViewModels;

public class TransactionFilterViewModel
{
    public const string PresetThisMonth = "ThisMonth";
    public const string PresetLastMonth = "LastMonth";
    public const string PresetYearToDate = "YearToDate";
    public const string PresetAllTime = "AllTime";
    public const string PresetCustom = "Custom";

    /// <summary>Sentinel value in <see cref="SelectedCategoryIds"/> meaning "transactions without a category".</summary>
    public static readonly Guid UncategorizedId = Guid.Empty;

    public string DatePreset { get; set; } = PresetThisMonth;
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public HashSet<TransactionType> SelectedTypes { get; set; } = [];
    public HashSet<Guid> SelectedCategoryIds { get; set; } = [];
    public HashSet<PaymentMethod> SelectedPaymentMethods { get; set; } = [];
    public string? SearchTerm { get; set; }

    /// <summary>Only the members of this transaction group (from <c>?transactionGroupId=</c> or a group badge).</summary>
    public Guid? TransactionGroupId { get; set; }

    public TransactionFilterViewModel(DateOnly? referenceDate = null)
    {
        ApplyPreset(PresetThisMonth, referenceDate);
    }

    public void ApplyPreset(string preset, DateOnly? referenceDate = null)
    {
        var today = referenceDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        DatePreset = preset;

        if (string.Equals(preset, PresetThisMonth, StringComparison.OrdinalIgnoreCase))
        {
            StartDate = new DateOnly(today.Year, today.Month, 1);
            EndDate = StartDate.Value.AddMonths(1).AddDays(-1);
        }
        else if (string.Equals(preset, PresetLastMonth, StringComparison.OrdinalIgnoreCase))
        {
            var firstLastMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
            StartDate = firstLastMonth;
            EndDate = firstLastMonth.AddMonths(1).AddDays(-1);
        }
        else if (string.Equals(preset, PresetYearToDate, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(preset, "YTD", StringComparison.OrdinalIgnoreCase))
        {
            StartDate = new DateOnly(today.Year, 1, 1);
            EndDate = today;
        }
        else if (string.Equals(preset, PresetAllTime, StringComparison.OrdinalIgnoreCase))
        {
            StartDate = null;
            EndDate = null;
        }
        else if (string.Equals(preset, PresetCustom, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(preset, "Custom Range", StringComparison.OrdinalIgnoreCase))
        {
            // Custom mode leaves StartDate and EndDate as configured by the user
        }
    }

    public void Reset(DateOnly? referenceDate = null)
    {
        SelectedTypes.Clear();
        SelectedCategoryIds.Clear();
        SelectedPaymentMethods.Clear();
        SearchTerm = null;
        TransactionGroupId = null;
        ApplyPreset(PresetThisMonth, referenceDate);
    }

    public TransactionFilter ToFilter()
    {
        List<Guid> categoryIds = [.. SelectedCategoryIds.Where(id => id != UncategorizedId)];

        return new(
            StartDate: StartDate,
            EndDate: EndDate,
            CategoryIds: categoryIds.Count > 0 ? categoryIds : null,
            Type: SelectedTypes.Count == 1 ? SelectedTypes.First() : null,
            SearchTerm: string.IsNullOrWhiteSpace(SearchTerm) ? null : SearchTerm.Trim(),
            Types: SelectedTypes.Count > 0 ? [.. SelectedTypes] : null,
            IncludeUncategorized: SelectedCategoryIds.Contains(UncategorizedId),
            PaymentMethods: SelectedPaymentMethods.Count > 0 ? [.. SelectedPaymentMethods] : null,
            TransactionGroupId: TransactionGroupId
        );
    }
}
