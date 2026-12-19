using System.Text;
using Expenses.Common;
using Expenses.Models.Enums;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Expenses.Components.Shared;

/// <summary>One row of <see cref="ImportPreviewTable"/>: what the CSV and JSON previews show per transaction.</summary>
public sealed record ImportPreviewRow(
    Guid StagingId,
    DateOnly Date,
    TransactionType Type,
    string Description,
    string? CategoryName,
    string? SubcategoryName,
    decimal Amount,
    bool IsDuplicate,
    string? DuplicateReason,
    string? MatchedRuleName = null);

/// <summary>Reading the file chosen in an import or enrich dialog.</summary>
internal static class ImportFiles
{
    public const long MaxBytes = 5 * 1024 * 1024;

    /// <summary>The file's content, or a message for the dialog (wrong extension, too large, unreadable).</summary>
    public static async Task<Result<MemoryStream>> ReadAsync(IBrowserFile file, params string[] extensions)
    {
        if (!extensions.Contains(Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase))
        {
            return Result<MemoryStream>.Failure($"Please upload a {string.Join(" or ", extensions)} file.");
        }

        if (file.Size > MaxBytes)
        {
            return Result<MemoryStream>.Failure("File size exceeds the 5 MB limit.");
        }

        try
        {
            var buffer = new MemoryStream();
            await using var stream = file.OpenReadStream(MaxBytes);
            await stream.CopyToAsync(buffer);
            buffer.Position = 0;
            return Result<MemoryStream>.Success(buffer);
        }
        catch (Exception)
        {
            return Result<MemoryStream>.Failure("Could not read the selected file.");
        }
    }

    public static async Task<Result<string>> ReadTextAsync(IBrowserFile file, params string[] extensions)
    {
        var read = await ReadAsync(file, extensions);
        if (!read.IsSuccess)
        {
            return Result<string>.Failure(read.ErrorMessage!);
        }

        using var reader = new StreamReader(read.Value!, Encoding.UTF8);
        return Result<string>.Success(await reader.ReadToEndAsync());
    }
}

/// <summary>The row checkboxes of the import and enrich dialogs.</summary>
internal static class ImportSelection
{
    public static void Toggle(this HashSet<Guid> selected, Guid id, ChangeEventArgs e)
    {
        if (e.Value is true)
        {
            selected.Add(id);
        }
        else
        {
            selected.Remove(id);
        }
    }

    public static void ToggleAll(this HashSet<Guid> selected, IEnumerable<Guid> all, ChangeEventArgs e)
    {
        selected.Clear();
        if (e.Value is true)
        {
            selected.UnionWith(all);
        }
    }
}
