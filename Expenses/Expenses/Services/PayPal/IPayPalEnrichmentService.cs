using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.PayPal;

public interface IPayPalEnrichmentService
{
    Task<Result<PayPalEnrichPreviewResult>> PreviewEnrichmentAsync(
        string userId,
        string payPalPayload,
        bool onlyRecategorizeUncategorizedOrCash = true,
        CancellationToken cancellationToken = default);

    Task<Result<PayPalEnrichApplyResult>> ApplyEnrichmentAsync(
        string userId,
        IReadOnlyList<PayPalEnrichApplyItem> items,
        CancellationToken cancellationToken = default);
}
