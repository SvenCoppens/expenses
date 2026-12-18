using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Dashboard;

public interface IDashboardService
{
    Task<Result<DashboardSummaryDto>> GetDashboardSummaryAsync(
        string userId,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        DashboardViewMode viewMode = DashboardViewMode.TransactionGroups,
        CancellationToken cancellationToken = default);
}
