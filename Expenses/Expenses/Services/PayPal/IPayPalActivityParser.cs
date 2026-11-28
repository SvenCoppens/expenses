using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.PayPal;

public interface IPayPalActivityParser
{
    Task<Result<PayPalParseResult>> ParseAsync(string payload, CancellationToken cancellationToken = default);
}
