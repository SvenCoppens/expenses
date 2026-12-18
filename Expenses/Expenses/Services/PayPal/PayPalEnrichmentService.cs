using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Services.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.PayPal;

public class PayPalEnrichmentService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    IPayPalActivityParser parser,
    ILogger<PayPalEnrichmentService> logger) : IPayPalEnrichmentService
{
    // PayPal collects bank-funded purchases by SEPA direct debit, which reaches the bank a few
    // business days after the purchase (more across a weekend). So the bank date may lag well
    // behind the PayPal date, but only rarely lead it.
    private const int MaxDaysBankBeforePayPal = 3;
    private const int MaxDaysBankAfterPayPal = 10;

    public async Task<Result<PayPalEnrichPreviewResult>> PreviewEnrichmentAsync(
        string userId,
        string payPalPayload,
        bool onlyRecategorizeUncategorized = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<PayPalEnrichPreviewResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        var parseResult = await parser.ParseAsync(payPalPayload, cancellationToken);
        if (!parseResult.IsSuccess || parseResult.Value is null)
        {
            return Result<PayPalEnrichPreviewResult>.Failure(
                parseResult.ErrorMessage ?? "Failed to parse PayPal export.",
                parseResult.ErrorCode ?? "PARSE_ERROR");
        }

        var activities = parseResult.Value.Activities;
        if (activities.Count == 0)
        {
            return Result<PayPalEnrichPreviewResult>.Success(new PayPalEnrichPreviewResult(
                [],
                0,
                0,
                parseResult.Value.Warnings));
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var minDate = activities.Min(a => a.Date).AddDays(-MaxDaysBankBeforePayPal);
            var maxDate = activities.Max(a => a.Date).AddDays(MaxDaysBankAfterPayPal);

            var candidateTransactions = await context.Transactions
                .AsNoTracking()
                .Where(t => t.UserId == userId &&
                            t.Date >= minDate &&
                            t.Date <= maxDate &&
                            t.Description.ToLower().Contains("paypal"))
                .Select(t => new CandidateTx(
                    t.Id,
                    t.Date,
                    t.Amount,
                    t.Type,
                    t.Description,
                    t.Notes,
                    t.CategoryId,
                    t.Category != null ? t.Category.Name : null,
                    t.SubcategoryId,
                    t.Subcategory != null ? t.Subcategory.Name : null))
                .ToListAsync(cancellationToken);

            var rules = await context.CategoryRules
                .AsNoTracking()
                .Where(r => r.UserId == userId && r.IsEnabled)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.CreatedAtUtc)
                .Select(r => new CategoryRuleDto(
                    r.Id,
                    r.Name,
                    r.Priority,
                    r.IsEnabled,
                    r.MatchField,
                    r.MatchType,
                    r.Pattern,
                    r.TransactionTypeFilter,
                    r.MinAmount,
                    r.MaxAmount,
                    r.CategoryId,
                    r.Category != null ? r.Category.Name : string.Empty,
                    r.SubcategoryId,
                    r.Subcategory != null ? r.Subcategory.Name : null,
                    r.MarkAsRefund))
                .ToListAsync(cancellationToken);

            // Build all eligible (tx, activity, dateDiff) pairs and greedily match 1-to-1 by closest date
            List<(CandidateTx Tx, ParsedPayPalActivity Activity, int DateDiff)> pairs = [];
            foreach (var tx in candidateTransactions)
            {
                foreach (var act in activities)
                {
                    if (tx.Type != act.Type || tx.Amount != act.Amount)
                    {
                        continue;
                    }

                    // Positive: the bank booked it after PayPal. Closest pairs still win below.
                    var lag = tx.Date.DayNumber - act.Date.DayNumber;
                    if (lag >= -MaxDaysBankBeforePayPal && lag <= MaxDaysBankAfterPayPal)
                    {
                        pairs.Add((tx, act, Math.Abs(lag)));
                    }
                }
            }

            pairs.Sort((a, b) =>
            {
                var diffCmp = a.DateDiff.CompareTo(b.DateDiff);
                if (diffCmp != 0) return diffCmp;
                var dateCmp = a.Tx.Date.CompareTo(b.Tx.Date);
                return dateCmp != 0 ? dateCmp : a.Activity.ItemIndex.CompareTo(b.Activity.ItemIndex);
            });

            var matchedTxIds = new HashSet<Guid>();
            var matchedActivityIndices = new HashSet<int>();
            List<PayPalEnrichPreviewRow> matchedRows = [];

            foreach (var (tx, act, _) in pairs)
            {
                if (!matchedTxIds.Add(tx.Id) || !matchedActivityIndices.Add(act.ItemIndex))
                {
                    continue;
                }

                var proposedDescription = BuildEnrichedDescription(tx.Description, act.MerchantName);
                var proposedNotes = BuildEnrichedNotes(tx.Description, tx.Notes, act);

                Guid? proposedCatId = null;
                string? proposedCatName = null;
                Guid? proposedSubId = null;
                string? proposedSubName = null;
                string? matchedRuleName = null;
                TransactionType? proposedType = null;

                var canRecategorize = !onlyRecategorizeUncategorized ||
                                      tx.CategoryId is null ||
                                      string.Equals(tx.CategoryName, "Needs Review", StringComparison.OrdinalIgnoreCase);

                if (canRecategorize && rules.Count > 0)
                {
                    var ruleMatch = CategoryRuleEvaluator.Evaluate(
                        rules,
                        new RuleMatchCandidate(proposedDescription, act.MerchantName, proposedNotes, tx.Type, tx.Amount));

                    if (ruleMatch is not null)
                    {
                        proposedCatId = ruleMatch.CategoryId;
                        proposedCatName = ruleMatch.CategoryName;
                        proposedSubId = ruleMatch.SubcategoryId;
                        proposedSubName = ruleMatch.SubcategoryName;
                        matchedRuleName = ruleMatch.RuleName;

                        var resolvedType = ruleMatch.ResolveType(tx.Type);
                        proposedType = resolvedType != tx.Type ? resolvedType : null;
                    }
                }

                matchedRows.Add(new PayPalEnrichPreviewRow(
                    TransactionId: tx.Id,
                    TransactionDate: tx.Date,
                    PayPalDate: act.Date,
                    Amount: tx.Amount,
                    Type: tx.Type,
                    CurrentDescription: tx.Description,
                    ProposedDescription: proposedDescription,
                    CurrentCategoryName: tx.CategoryName,
                    ProposedCategoryId: proposedCatId,
                    ProposedCategoryName: proposedCatName,
                    ProposedSubcategoryId: proposedSubId,
                    ProposedSubcategoryName: proposedSubName,
                    MatchedRuleName: matchedRuleName,
                    MerchantName: act.MerchantName,
                    ProposedNotes: proposedNotes,
                    SelectedByDefault: true,
                    ProposedType: proposedType));
            }

            matchedRows = matchedRows
                .OrderByDescending(r => r.TransactionDate)
                .ToList();

            var unmatchedCount = activities.Count - matchedRows.Count;

            logger.LogInformation(
                "Previewed PayPal enrichment for user {UserId}: {ParsedCount} PayPal records, {MatchedCount} matched",
                userId, activities.Count, matchedRows.Count);

            return Result<PayPalEnrichPreviewResult>.Success(new PayPalEnrichPreviewResult(
                matchedRows,
                activities.Count,
                unmatchedCount,
                parseResult.Value.Warnings));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while previewing PayPal enrichment for user {UserId}", userId);
            return Result<PayPalEnrichPreviewResult>.Failure(
                "A database error occurred while matching PayPal transactions.",
                "DATABASE_ERROR");
        }
    }

    public async Task<Result<PayPalEnrichApplyResult>> ApplyEnrichmentAsync(
        string userId,
        IReadOnlyList<PayPalEnrichApplyItem> items,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<PayPalEnrichApplyResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (items is null || items.Count == 0)
        {
            return Result<PayPalEnrichApplyResult>.Failure("No transactions were selected for enrichment.", "NO_ITEMS_SELECTED");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var targetIds = items.Select(i => i.TransactionId).Distinct().ToList();
            var transactions = await context.Transactions
                .Where(t => t.UserId == userId && targetIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, cancellationToken);

            var enrichedCount = 0;
            var categorizedCount = 0;

            foreach (var item in items)
            {
                if (!transactions.TryGetValue(item.TransactionId, out var tx))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(item.NewDescription))
                {
                    var desc = item.NewDescription.Trim();
                    tx.Description = desc.Length > 250 ? desc[..250] : desc;
                }

                if (!string.IsNullOrWhiteSpace(item.NewNotes))
                {
                    var notes = item.NewNotes.Trim();
                    tx.Notes = notes.Length > 1000 ? notes[..1000] : notes;
                }

                if (item.NewCategoryId.HasValue)
                {
                    tx.CategoryId = item.NewCategoryId.Value;
                    tx.SubcategoryId = item.NewSubcategoryId;
                    categorizedCount++;
                }

                // A "mark as refund" rule only ever turns incoming money into a refund.
                if (item.NewType == TransactionType.Refund && tx.Type == TransactionType.Income)
                {
                    tx.Type = TransactionType.Refund;
                }

                enrichedCount++;
            }

            await context.SaveChangesAsync(cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            logger.LogInformation(
                "Applied PayPal enrichment for user {UserId}: {EnrichedCount} enriched, {CategorizedCount} categorized",
                userId, enrichedCount, categorizedCount);

            return Result<PayPalEnrichApplyResult>.Success(new PayPalEnrichApplyResult(enrichedCount, categorizedCount));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while applying PayPal enrichment for user {UserId}", userId);
            return Result<PayPalEnrichApplyResult>.Failure(
                "A database error occurred while saving PayPal enrichments.",
                "DATABASE_ERROR");
        }
    }

    private static string BuildEnrichedDescription(string currentDescription, string merchantName)
    {
        var enriched = $"PayPal - {merchantName.Trim()}";
        return enriched.Length > 250 ? enriched[..250] : enriched;
    }

    private static string? BuildEnrichedNotes(string currentDescription, string? currentNotes, ParsedPayPalActivity activity)
    {
        List<string> parts = [];

        if (!string.IsNullOrWhiteSpace(currentNotes))
        {
            parts.Add(currentNotes.Trim());
        }

        if (!currentDescription.Contains(activity.MerchantName, StringComparison.OrdinalIgnoreCase))
        {
            var bankMarker = $"Bank: {currentDescription.Trim()}";
            if (string.IsNullOrWhiteSpace(currentNotes) || !currentNotes.Contains(bankMarker, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(bankMarker);
            }
        }

        if (!string.IsNullOrWhiteSpace(activity.ItemTitle))
        {
            parts.Add($"Item: {activity.ItemTitle}");
        }

        if (!string.IsNullOrWhiteSpace(activity.Notes))
        {
            parts.Add(activity.Notes);
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var combined = string.Join(" | ", parts);
        return combined.Length > 1000 ? combined[..1000] : combined;
    }

    private sealed record CandidateTx(
        Guid Id,
        DateOnly Date,
        decimal Amount,
        TransactionType Type,
        string Description,
        string? Notes,
        Guid? CategoryId,
        string? CategoryName,
        Guid? SubcategoryId,
        string? SubcategoryName
    );
}
