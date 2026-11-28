using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Visa;

public interface IVisaStatementParser
{
    Task<Result<VisaParseResult>> ParseAsync(string jsonPayload, CancellationToken cancellationToken = default);
}
