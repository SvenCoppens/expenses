namespace Expenses.Services.Insights;

/// <summary>
/// The rules behind the Outliers signals, in one place. Not user-editable in v1. The baseline itself (median of the
/// 6 completed months before, needing 3 months with data) is the Trends one: see <see cref="InsightsService.BaselineMonths"/>.
/// </summary>
public static class InsightThresholds
{
    /// <summary>A category spikes when its spend is above baseline × this ratio...</summary>
    public const decimal SpikeRatio = 1.4m;

    /// <summary>...and a category drops when its spend is below baseline × this ratio...</summary>
    public const decimal DropRatio = 0.6m;

    /// <summary>...and, for both, at least this many euros away from the baseline.</summary>
    public const decimal MinCategoryDelta = 25m;

    /// <summary>An expense is unusual above this multiple of the 90th percentile of its comparison set...</summary>
    public const decimal UnusualPercentileMultiplier = 1.5m;

    /// <summary>...which is this percentile...</summary>
    public const decimal UnusualPercentile = 0.9m;

    /// <summary>...and only from this amount on.</summary>
    public const decimal MinUnusualAmount = 50m;

    /// <summary>The comparison set: expenses of the (sub)category in this many months before the evaluated month...</summary>
    public const int UnusualHistoryMonths = 12;

    /// <summary>...with at least this many expenses, otherwise the next broader set (or none) is used.</summary>
    public const int MinUnusualHistoryCount = 5;

    /// <summary>The Home "This month" card shows this many signals.</summary>
    public const int HomeTopCount = 3;
}
