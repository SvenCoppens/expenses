using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Visa;

public interface IVisaEnrichmentService
{
    Task<Result<VisaEnrichPreviewResult>> PreviewEnrichmentAsync(
        string userId,
        string jsonPayload,
        CancellationToken cancellationToken = default);

    Task<Result<VisaEnrichApplyResult>> ApplyEnrichmentAsync(
        string userId,
        IReadOnlyList<VisaSettlementConversion> settlementsToConvert,
        IReadOnlyList<VisaEnrichApplyItem> items,
        CancellationToken cancellationToken = default);
}
