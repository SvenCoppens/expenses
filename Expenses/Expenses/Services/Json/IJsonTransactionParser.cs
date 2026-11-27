using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Json;

public interface IJsonTransactionParser
{
    Task<Result<JsonParseResult>> ParseAsync(string jsonPayload, CancellationToken cancellationToken = default);
}
