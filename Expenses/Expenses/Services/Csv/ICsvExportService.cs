using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Csv;

public sealed record CsvExportResult(
    byte[] Content,
    string FileName,
    int TransactionCount
);

public interface ICsvExportService
{
    Task<Result<CsvExportResult>> ExportTransactionsAsync(
        string userId,
        TransactionFilter? filter = null,
        CancellationToken cancellationToken = default);
}
