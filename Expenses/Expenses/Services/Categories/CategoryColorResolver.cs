namespace Expenses.Services.Categories;

/// <summary>
/// The colour a category is drawn in: its configured colour, otherwise a stable pick from a fallback palette
/// based on its name. Shared by the dashboard and Insights so a category has the same colour everywhere.
/// </summary>
public static class CategoryColorResolver
{
    public const string UncategorizedColor = "#6c757d";

    private static readonly string[] FallbackPalette =
    [
        "#0d6efd",
        "#198754",
        "#fd7e14",
        "#6f42c1",
        "#20c997",
        "#0dcaf0",
        "#d63384",
        "#dc3545",
        "#ffc107",
        "#6610f2"
    ];

    public static string Resolve(string? configuredColor, string categoryName)
    {
        if (!string.IsNullOrWhiteSpace(configuredColor))
        {
            return configuredColor.Trim();
        }

        var hash = 0;
        foreach (var ch in categoryName)
        {
            hash = ((hash * 31) + ch) & 0x7FFFFFFF;
        }

        return FallbackPalette[hash % FallbackPalette.Length];
    }
}
