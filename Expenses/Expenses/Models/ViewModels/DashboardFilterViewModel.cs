namespace Expenses.Models.ViewModels;

public class DashboardFilterViewModel
{
    public const string PresetThisMonth = "ThisMonth";
    public const string PresetLastMonth = "LastMonth";
    public const string PresetLast3Months = "Last3Months";
    public const string PresetLast6Months = "Last6Months";
    public const string PresetYearToDate = "YearToDate";
    public const string PresetLastYear = "LastYear";
    public const string PresetAllTime = "AllTime";
    public const string PresetCustom = "Custom";

    public string DatePreset { get; set; } = PresetThisMonth;
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    public DashboardFilterViewModel(DateOnly? referenceDate = null)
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
        else if (string.Equals(preset, PresetLast3Months, StringComparison.OrdinalIgnoreCase))
        {
            var firstOfCurrentMonth = new DateOnly(today.Year, today.Month, 1);
            StartDate = firstOfCurrentMonth.AddMonths(-2);
            EndDate = firstOfCurrentMonth.AddMonths(1).AddDays(-1);
        }
        else if (string.Equals(preset, PresetLast6Months, StringComparison.OrdinalIgnoreCase))
        {
            var firstOfCurrentMonth = new DateOnly(today.Year, today.Month, 1);
            StartDate = firstOfCurrentMonth.AddMonths(-5);
            EndDate = firstOfCurrentMonth.AddMonths(1).AddDays(-1);
        }
        else if (string.Equals(preset, PresetYearToDate, StringComparison.OrdinalIgnoreCase))
        {
            StartDate = new DateOnly(today.Year, 1, 1);
            EndDate = today;
        }
        else if (string.Equals(preset, PresetLastYear, StringComparison.OrdinalIgnoreCase))
        {
            StartDate = new DateOnly(today.Year - 1, 1, 1);
            EndDate = new DateOnly(today.Year - 1, 12, 31);
        }
        else if (string.Equals(preset, PresetAllTime, StringComparison.OrdinalIgnoreCase))
        {
            StartDate = null;
            EndDate = null;
        }
        else if (string.Equals(preset, PresetCustom, StringComparison.OrdinalIgnoreCase))
        {
            // Keep existing StartDate and EndDate
        }
    }
}
