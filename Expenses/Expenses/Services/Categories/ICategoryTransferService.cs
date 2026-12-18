using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Categories;

public interface ICategoryTransferService
{
    /// <summary>Exports the user's categories, subcategories and category rules as a JSON document.</summary>
    Task<Result<CategoryTransferExportResult>> ExportAsync(
        string userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Merges a previously exported JSON document into the user's data. Categories are matched by name,
    /// missing ones are created and identical rules are skipped. Nothing is saved when the file is invalid.
    /// </summary>
    Task<Result<CategoryTransferImportSummary>> ImportAsync(
        string userId,
        Stream jsonStream,
        CancellationToken cancellationToken = default);
}
