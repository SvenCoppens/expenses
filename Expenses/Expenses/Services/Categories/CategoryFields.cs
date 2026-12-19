using System.Text.RegularExpressions;
using Expenses.Common;
using Expenses.Data.Configurations;

namespace Expenses.Services.Categories;

/// <summary>A category's own fields after trimming; blank colour and icon become null.</summary>
internal sealed record CategoryFieldValues(string Name, string? ColorCode, string? Icon);

/// <summary>
/// The one check of a category's name, colour and icon. Used when creating or editing a category and when
/// importing a categories file, so both accept the same values.
/// </summary>
internal static partial class CategoryFields
{
    [GeneratedRegex("^#(?:[0-9a-fA-F]{3}){1,2}$")]
    private static partial Regex HexColorRegex();

    public static Result<CategoryFieldValues> Normalize(string? name, string? colorCode, string? icon)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<CategoryFieldValues>.Failure("Category name cannot be empty.", "INVALID_NAME");
        }

        var trimmedName = name.Trim();
        if (trimmedName.Length > CategoryConfiguration.MaxNameLength)
        {
            return Result<CategoryFieldValues>.Failure(
                $"Category name cannot exceed {CategoryConfiguration.MaxNameLength} characters.", "MAX_LENGTH_EXCEEDED");
        }

        var trimmedColor = NullIfBlank(colorCode);
        if (trimmedColor is not null && !HexColorRegex().IsMatch(trimmedColor))
        {
            return Result<CategoryFieldValues>.Failure("Color must be a valid hex code (e.g. #FF5733).", "INVALID_COLOR_CODE");
        }

        var trimmedIcon = NullIfBlank(icon);
        if (trimmedIcon is { Length: > CategoryConfiguration.MaxIconLength })
        {
            return Result<CategoryFieldValues>.Failure(
                $"Icon cannot exceed {CategoryConfiguration.MaxIconLength} characters.", "MAX_LENGTH_EXCEEDED");
        }

        return Result<CategoryFieldValues>.Success(new CategoryFieldValues(trimmedName, trimmedColor, trimmedIcon));
    }

    public static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
