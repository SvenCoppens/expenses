using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Csv;

public interface ICsvImportService
{
    Task<Result<CsvImportPreviewResult>> PreviewImportAsync(
        string userId,
        Stream csvStream,
        string fileName,
        long? fileSize = null,
        CancellationToken cancellationToken = default);

    Task<Result<CsvImportResult>> ConfirmImportAsync(
        string userId,
        IReadOnlyList<ParsedCsvTransaction> selectedTransactions,
        int totalParsedCount = 0,
        CancellationToken cancellationToken = default);
}
