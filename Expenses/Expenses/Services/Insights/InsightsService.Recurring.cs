using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Services.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static Expenses.Services.Insights.MonthlySpendingCalculator;

namespace Expenses.Services.Insights;

/// <summary>Recurring payments and the payee signals (price increases, new merchants).</summary>
public partial class InsightsService
{
    public async Task<Result<RecurringPaymentsDto>> GetRecurringPaymentsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<RecurringPaymentsDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var from = today.AddMonths(-InsightThresholds.RecurringHistoryMonths);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var expenses = await context.Transactions
                .AsNoTracking()
                .Include(t => t.Category)
                .Include(t => t.Subcategory)
                .Where(t => t.UserId == userId &&
                            t.Type == TransactionType.Expense &&
                            t.Date >= from &&
                            t.Date <= today)
                .ToListAsync(cancellationToken);

            var rules = await CategoryRuleQueries.LoadEnabledAsync(context, userId, cancellationToken);
            var statuses = await context.RecurringPaymentPreferences
                .AsNoTracking()
                .Where(p => p.UserId == userId)
                .ToDictionaryAsync(p => p.CategoryRuleId, p => p.Status, cancellationToken);

            var grouping = RulePayees.Group(expenses, rules);
            var payments = new List<RecurringPaymentDto>();
            foreach (var payee in grouping.Payees)
            {
                var detection = RecurringPaymentDetector.Detect(payee.Expenses.Select(RulePayees.ToPayment), today);
                if (detection is null)
                {
                    continue;
                }

                var latest = payee.Expenses[^1];
                var label = CategoryLabel.Of(latest);
                payments.Add(new RecurringPaymentDto(
                    RuleId: payee.Rule.Id,
                    Name: payee.Rule.Name,
                    CategoryId: label.CategoryId,
                    SubcategoryId: label.SubcategoryId,
                    CategoryDisplayName: label.DisplayName,
                    ColorCode: label.ColorCode,
                    Necessity: latest.CategoryId.HasValue
                        ? SpendingNecessityResolver.Resolve(latest.Category, latest.Subcategory)
                        : SpendingNecessityResolver.Default,
                    Cadence: detection.Cadence,
                    TypicalAmount: detection.TypicalAmount,
                    YearlyCost: detection.YearlyCost,
                    LastPaymentDate: detection.LastPaymentDate,
                    NextExpectedDate: detection.NextExpectedDate,
                    State: detection.State,
                    Status: statuses.TryGetValue(payee.Rule.Id, out var status) ? status : null,
                    PriceChange: detection.PriceChange,
                    Items: payee.Expenses
                        .OrderByDescending(t => t.Date)
                        .ThenByDescending(t => t.CreatedAtUtc)
                        .Select(t => new RecurringPaymentItemDto(t.Id, t.Date, t.Amount, t.Description))
                        .ToList()));
            }

            var ordered = payments
                .OrderByDescending(p => p.YearlyCost)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Result<RecurringPaymentsDto>.Success(
                new RecurringPaymentsDto(today, from, ordered, grouping.UnenrichedPayPalCount));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while detecting recurring payments for user {UserId}", userId);
            return Result<RecurringPaymentsDto>.Failure(
                "A database error occurred while loading recurring payments.",
                "DATABASE_ERROR");
        }
    }

    public async Task<Result> SetRecurringPaymentStatusAsync(
        string userId,
        Guid ruleId,
        RecurringPaymentStatus? status,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (status is { } s && !Enum.IsDefined(s))
        {
            return Result.Failure("Unknown status.", "INVALID_STATUS");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var ruleExists = await context.CategoryRules
                .AnyAsync(r => r.Id == ruleId && r.UserId == userId, cancellationToken);
            if (!ruleExists)
            {
                return Result.Failure("The rule of this payment no longer exists.", "RULE_NOT_FOUND");
            }

            var preference = await context.RecurringPaymentPreferences
                .FirstOrDefaultAsync(p => p.UserId == userId && p.CategoryRuleId == ruleId, cancellationToken);

            if (status is null)
            {
                if (preference is not null)
                {
                    context.RecurringPaymentPreferences.Remove(preference);
                }
            }
            else if (preference is null)
            {
                context.RecurringPaymentPreferences.Add(new RecurringPaymentPreference
                {
                    UserId = userId,
                    CategoryRuleId = ruleId,
                    Status = status.Value
                });
            }
            else
            {
                preference.Status = status.Value;
            }

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Set recurring payment status of rule {RuleId} to {Status} for user {UserId}",
                ruleId,
                status?.ToString() ?? "none",
                userId);
            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while saving a recurring payment status for user {UserId}", userId);
            return Result.Failure("A database error occurred while saving your choice.", "DATABASE_ERROR");
        }
    }

    /// <summary>
    /// Price increases of active recurring payments whose latest payment falls in the selected month (ignored ones
    /// left out), and payees paid in the selected month (≥ €20) but not in the 12 months before. New merchants need
    /// the user's history to cover those 12 months, otherwise every payee would look new.
    /// </summary>
    /// <param name="asOf">The last day of the selected month, or today while it is in progress.</param>
    private static (List<PriceIncreaseSignalDto> PriceIncreases, List<NewMerchantSignalDto> NewMerchants) FindPayeeSignals(
        LoadedPeriod period,
        int selectedKey,
        DateOnly asOf)
    {
        var priceIncreases = new List<PriceIncreaseSignalDto>();
        var newMerchants = new List<NewMerchantSignalDto>();

        var recurringFrom = asOf.AddMonths(-InsightThresholds.RecurringHistoryMonths);
        var lookbackKey = selectedKey - InsightThresholds.NewMerchantLookbackMonths;
        var lookbackCovered = period.FirstDataKey <= lookbackKey;

        foreach (var payee in RulePayees.Group(period.Transactions, period.Rules).Payees)
        {
            if (!period.IgnoredRuleIds.Contains(payee.Rule.Id))
            {
                var detection = RecurringPaymentDetector.Detect(
                    payee.Expenses.Where(t => t.Date >= recurringFrom).Select(RulePayees.ToPayment),
                    asOf);

                if (detection is { State: RecurringPaymentState.Active, PriceChange: { IsIncrease: true } change } &&
                    MonthKey(change.ChangedOn) == selectedKey)
                {
                    var latest = payee.Expenses.Last(t => t.Date <= asOf);
                    priceIncreases.Add(new PriceIncreaseSignalDto(
                        payee.Rule.Id,
                        payee.Rule.Name,
                        detection.Cadence,
                        change.ChangedOn,
                        change.PreviousAmount,
                        change.LatestAmount,
                        change.YearlyImpact,
                        CategoryLabel.Of(latest).ColorCode));
                }
            }

            if (!lookbackCovered)
            {
                continue;
            }

            var seenBefore = payee.Expenses.Any(t => MonthKey(t.Date) >= lookbackKey && MonthKey(t.Date) < selectedKey);
            var first = payee.Expenses.FirstOrDefault(t =>
                MonthKey(t.Date) == selectedKey && t.Amount >= InsightThresholds.MinNewMerchantAmount);
            if (seenBefore || first is null)
            {
                continue;
            }

            var label = CategoryLabel.Of(first);
            newMerchants.Add(new NewMerchantSignalDto(
                payee.Rule.Id,
                payee.Rule.Name,
                first.Id,
                first.Date,
                first.Description,
                first.Amount,
                label.CategoryId,
                label.SubcategoryId,
                label.DisplayName,
                label.ColorCode));
        }

        return (
            priceIncreases.OrderByDescending(s => s.Impact).ToList(),
            newMerchants.OrderByDescending(s => s.Impact).ThenByDescending(s => s.Date).ToList());
    }

    /// <summary>How a transaction's category is shown: main › sub, Uncategorized, with its colour.</summary>
    private sealed record CategoryLabel(Guid? CategoryId, Guid? SubcategoryId, string DisplayName, string ColorCode)
    {
        public static CategoryLabel Of(Transaction transaction)
        {
            if (transaction.CategoryId is not { } categoryId)
            {
                return new CategoryLabel(null, null, "Uncategorized", CategoryColorResolver.UncategorizedColor);
            }

            var name = transaction.Category?.Name ?? UnknownCategoryName;
            var color = CategoryColorResolver.Resolve(transaction.Category?.ColorCode, name);
            return transaction.SubcategoryId is { } subcategoryId
                ? new CategoryLabel(
                    categoryId,
                    subcategoryId,
                    $"{name} › {transaction.Subcategory?.Name ?? UnknownCategoryName}",
                    color)
                : new CategoryLabel(categoryId, null, name, color);
        }
    }
}
