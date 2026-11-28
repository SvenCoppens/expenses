using Expenses.Common;
using Expenses.Models.DTOs;

namespace Expenses.Services.Rules;

public interface ICategoryRuleService
{
    Task<Result<IReadOnlyList<CategoryRuleDto>>> GetRulesAsync(string userId, CancellationToken cancellationToken = default);
    Task<Result<CategoryRuleDto>> CreateRuleAsync(string userId, CreateCategoryRuleRequest request, CancellationToken cancellationToken = default);
    Task<Result<CategoryRuleDto>> UpdateRuleAsync(string userId, UpdateCategoryRuleRequest request, CancellationToken cancellationToken = default);
    Task<Result<bool>> DeleteRuleAsync(string userId, Guid ruleId, CancellationToken cancellationToken = default);
    Task<Result<bool>> MoveRuleAsync(string userId, Guid ruleId, bool moveUp, CancellationToken cancellationToken = default);
    Task<Result<bool>> ToggleRuleAsync(string userId, Guid ruleId, bool isEnabled, CancellationToken cancellationToken = default);
    Task<Result<int>> ApplyRulesToExistingTransactionsAsync(string userId, CancellationToken cancellationToken = default);
}
