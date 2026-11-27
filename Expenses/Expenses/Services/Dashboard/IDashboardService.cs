using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Dashboard;

public interface IDashboardService
{
    Task<Result<DashboardSummaryDto>> GetDashboardSummaryAsync(
        string userId,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default);
}
