using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Json;

public interface IJsonImportService
{
    Task<Result<JsonImportPreviewResult>> PreviewImportAsync(
        string userId,
        string jsonPayload,
        bool ignoreRawCategories = false,
        CancellationToken cancellationToken = default);

    Task<Result<JsonImportResult>> ConfirmImportAsync(
        string userId,
        IReadOnlyList<ParsedJsonTransaction> selectedTransactions,
        int totalParsedCount = 0,
        CancellationToken cancellationToken = default);
}
