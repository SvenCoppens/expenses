using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Csv;

public interface ICsvTransactionParser
{
    Task<Result<CsvParseResult>> ParseAsync(Stream csvStream, CancellationToken cancellationToken = default);
}
