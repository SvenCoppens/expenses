using System.Globalization;
using System.Text;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Rules;
using Expenses.Services.TransactionGroups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Visa;

public class VisaEnrichmentService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    IVisaStatementParser parser,
    ILogger<VisaEnrichmentService> logger) : IVisaEnrichmentService
{
    public const int MaxPayloadBytes = 5 * 1024 * 1024; // 5 MB

    public async Task<Result<VisaEnrichPreviewResult>> PreviewEnrichmentAsync(
        string userId,
        string jsonPayload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<VisaEnrichPreviewResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return Result<VisaEnrichPreviewResult>.Failure("Visa JSON payload cannot be empty.", "EMPTY_JSON");
        }

        if (Encoding.UTF8.GetByteCount(jsonPayload) > MaxPayloadBytes)
        {
            return Result<VisaEnrichPreviewResult>.Failure("Visa JSON payload exceeds the 5 MB limit.", "PAYLOAD_TOO_LARGE");
        }

        var parseResult = await parser.ParseAsync(jsonPayload, cancellationToken);
        if (!parseResult.IsSuccess || parseResult.Value is null)
        {
            return Result<VisaEnrichPreviewResult>.Failure(
                parseResult.ErrorMessage ?? "Failed to parse Visa JSON.",
                parseResult.ErrorCode ?? "PARSE_ERROR");
        }

        var statements = parseResult.Value.Statements;
        if (statements.Count == 0)
        {
            return Result<VisaEnrichPreviewResult>.Success(new VisaEnrichPreviewResult(
                [],
                [],
                0,
                0,
                parseResult.Value.Warnings));
        }

        var allParsed = statements.SelectMany(s => s.Transactions).ToList();
        var skippedUpcomingCount = allParsed.Count(t => t.IsUpcoming);
        var settledTransactions = allParsed.Where(t => !t.IsUpcoming).ToList();

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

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

            // Compute overall date range for settlement matching + duplicate detection
            var minStatementStart = statements
                .Select(s => new DateOnly(s.Year, s.Month, 1))
                .Min()
                .AddDays(-1);

            var maxSettlementEnd = statements
                .Select(s => new DateOnly(s.Year, s.Month, 1).AddMonths(1).AddDays(25))
                .Max();

            var minTxDate = settledTransactions.Count > 0
                ? settledTransactions.Min(t => t.Date).AddDays(-1)
                : minStatementStart;
            var maxTxDate = settledTransactions.Count > 0
                ? settledTransactions.Max(t => t.Date).AddDays(1)
                : maxSettlementEnd;

            var queryStart = minTxDate < minStatementStart ? minTxDate : minStatementStart;
            var queryEnd = maxTxDate > maxSettlementEnd ? maxTxDate : maxSettlementEnd;

            var existingTransactions = await context.Transactions
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.Date >= queryStart && t.Date <= queryEnd)
                .Select(t => new ExistingTxSnapshot(
                    t.Id,
                    t.Date,
                    t.Amount,
                    t.Description,
                    t.Type,
                    t.Category != null ? t.Category.Name : null))
                .ToListAsync(cancellationToken);

            // Match monthly settlements
            List<VisaMonthPreview> monthPreviews = [];
            var claimedSettlementIds = new HashSet<Guid>();

            foreach (var stmt in statements.OrderByDescending(s => s.Year).ThenByDescending(s => s.Month))
            {
                var monthStart = new DateOnly(stmt.Year, stmt.Month, 1);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                var windowEnd = monthStart.AddMonths(1).AddDays(25);

                var candidatesInWindow = existingTransactions
                    // Incoming money (income, refunds) can never be the bank payment that settles the card.
                    .Where(t => t.Type != TransactionType.Income &&
                                t.Type != TransactionType.Refund &&
                                t.Date >= monthStart &&
                                t.Date <= windowEnd &&
                                !claimedSettlementIds.Contains(t.Id))
                    .Where(t => t.Amount == stmt.Expends ||
                                t.Description.Contains("visa", StringComparison.OrdinalIgnoreCase))
                    .Select(t => new
                    {
                        Tx = t,
                        ExactAmount = t.Amount == stmt.Expends,
                        MentionsVisa = t.Description.Contains("visa", StringComparison.OrdinalIgnoreCase),
                        IsExpense = t.Type == TransactionType.Expense,
                        DaysFromMonthEnd = Math.Abs(t.Date.DayNumber - monthEnd.DayNumber)
                    })
                    .OrderByDescending(x => x.ExactAmount)
                    .ThenByDescending(x => x.MentionsVisa)
                    .ThenByDescending(x => x.IsExpense)
                    .ThenBy(x => x.DaysFromMonthEnd)
                    .Select(x => new VisaSettlementCandidate(
                        x.Tx.Id,
                        x.Tx.Date,
                        x.Tx.Amount,
                        x.Tx.Description,
                        x.Tx.Type,
                        x.Tx.CategoryName))
                    .ToList();

                // Best auto-match requires exact amount match
                var matched = candidatesInWindow.FirstOrDefault(c => c.Amount == stmt.Expends);
                if (matched is not null)
                {
                    claimedSettlementIds.Add(matched.TransactionId);
                }

                var itemCount = stmt.Transactions.Count(t => !t.IsUpcoming);
                var convertByDefault = matched is not null && matched.Type != TransactionType.Transfer;

                monthPreviews.Add(new VisaMonthPreview(
                    Year: stmt.Year,
                    Month: stmt.Month,
                    StatementTotal: stmt.Expends,
                    ItemCount: itemCount,
                    MatchedSettlement: matched,
                    ConvertSettlementToTransferByDefault: convertByDefault,
                    AlternativeCandidates: candidatesInWindow));
            }

            // Stage itemized transactions with duplicate detection + category rules
            var duplicateCandidates = existingTransactions
                .Select(t => new DuplicateCandidate(t.Date, t.Amount, t.Description))
                .ToList();
            var duplicateDetector = new ImportDuplicateDetector(duplicateCandidates);

            List<VisaItemPreviewRow> stagedRows = new(settledTransactions.Count);
            foreach (var tx in settledTransactions.OrderByDescending(t => t.Date).ThenBy(t => t.ItemIndex))
            {
                Guid? categoryId = null;
                string? categoryName = null;
                Guid? subcategoryId = null;
                string? subcategoryName = null;
                string? matchedRuleName = null;
                var type = tx.Type;

                if (rules.Count > 0)
                {
                    var ruleMatch = CategoryRuleEvaluator.Evaluate(
                        rules,
                        new RuleMatchCandidate(tx.Description, null, tx.Notes, tx.Type, tx.Amount));

                    if (ruleMatch is not null)
                    {
                        categoryId = ruleMatch.CategoryId;
                        categoryName = ruleMatch.CategoryName;
                        subcategoryId = ruleMatch.SubcategoryId;
                        subcategoryName = ruleMatch.SubcategoryName;
                        matchedRuleName = ruleMatch.RuleName;
                        type = ruleMatch.ResolveType(tx.Type);
                    }
                }

                var dupMatch = duplicateDetector.FindMatch(tx.Date, tx.Amount, tx.Description);
                var isDuplicate = dupMatch is not null;
                var dupReason = dupMatch is not null
                    ? $"Matches existing transaction on {dupMatch.Date:yyyy-MM-dd} ({dupMatch.Description}, €{dupMatch.Amount:N2})"
                    : null;

                stagedRows.Add(new VisaItemPreviewRow(
                    StagingId: Guid.NewGuid(),
                    Year: tx.Year,
                    Month: tx.Month,
                    Date: tx.Date,
                    Amount: tx.Amount,
                    Type: type,
                    Description: tx.Description,
                    Notes: tx.Notes,
                    ProposedCategoryId: categoryId,
                    ProposedCategoryName: categoryName,
                    ProposedSubcategoryId: subcategoryId,
                    ProposedSubcategoryName: subcategoryName,
                    MatchedRuleName: matchedRuleName,
                    IsDuplicate: isDuplicate,
                    DuplicateReason: dupReason,
                    SelectedByDefault: !isDuplicate));
            }

            logger.LogInformation(
                "Previewed Visa enrichment for user {UserId}: {StatementsCount} statement(s), {SettledCount} items, {SkippedUpcoming} upcoming skipped",
                userId, statements.Count, stagedRows.Count, skippedUpcomingCount);

            return Result<VisaEnrichPreviewResult>.Success(new VisaEnrichPreviewResult(
                monthPreviews,
                stagedRows,
                settledTransactions.Count,
                skippedUpcomingCount,
                parseResult.Value.Warnings));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while previewing Visa enrichment for user {UserId}", userId);
            return Result<VisaEnrichPreviewResult>.Failure(
                "A database error occurred while previewing Visa transactions.",
                "DATABASE_ERROR");
        }
    }

    public async Task<Result<VisaEnrichApplyResult>> ApplyEnrichmentAsync(
        string userId,
        IReadOnlyList<VisaSettlementConversion> settlementsToConvert,
        IReadOnlyList<VisaEnrichApplyItem> items,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<VisaEnrichApplyResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        var hasSettlements = settlementsToConvert is { Count: > 0 };
        var hasItems = items is { Count: > 0 };

        if (!hasSettlements && !hasItems)
        {
            return Result<VisaEnrichApplyResult>.Failure("No Visa transactions or settlements were selected.", "NO_ITEMS_SELECTED");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var convertedCount = 0;
            var groupsToCheck = new List<Guid>();

            if (hasSettlements)
            {
                var targetIds = settlementsToConvert.Select(s => s.TransactionId).Distinct().ToList();
                var settlementEntities = await context.Transactions
                    .Where(t => t.UserId == userId && targetIds.Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id, cancellationToken);

                foreach (var conversion in settlementsToConvert)
                {
                    if (!settlementEntities.TryGetValue(conversion.TransactionId, out var tx))
                    {
                        continue;
                    }

                    var marker = $"Reconciled with Visa {conversion.Month:D2}/{conversion.Year} ({conversion.ImportedItemCount} items, {conversion.StatementTotal.ToString("N2", CultureInfo.InvariantCulture)} €)";
                    if (string.IsNullOrWhiteSpace(tx.Notes))
                    {
                        tx.Notes = marker;
                    }
                    else if (!tx.Notes.Contains($"Visa {conversion.Month:D2}/{conversion.Year}", StringComparison.OrdinalIgnoreCase))
                    {
                        var combined = $"{tx.Notes.Trim()} | {marker}";
                        tx.Notes = combined.Length > 500 ? combined[..500] : combined;
                    }

                    if (tx.Type != TransactionType.Transfer)
                    {
                        tx.Type = TransactionType.Transfer;
                        convertedCount++;
                    }

                    // A transfer can't be in a transaction group.
                    if (tx.TransactionGroupId is { } groupId)
                    {
                        tx.TransactionGroupId = null;
                        groupsToCheck.Add(groupId);
                    }
                }
            }

            var importedCount = 0;
            var categorizedCount = 0;

            if (hasItems)
            {
                var utcNow = DateTime.UtcNow;
                List<Transaction> newEntities = new(items.Count);

                foreach (var item in items)
                {
                    if (item.Amount <= 0 || string.IsNullOrWhiteSpace(item.Description))
                    {
                        continue;
                    }

                    var desc = item.Description.Trim();
                    if (desc.Length > 250)
                    {
                        desc = desc[..250];
                    }

                    string? notes = null;
                    if (!string.IsNullOrWhiteSpace(item.Notes))
                    {
                        notes = item.Notes.Trim();
                        if (notes.Length > 500)
                        {
                            notes = notes[..500];
                        }
                    }

                    if (item.CategoryId.HasValue)
                    {
                        categorizedCount++;
                    }

                    newEntities.Add(new Transaction
                    {
                        UserId = userId,
                        Date = item.Date,
                        Amount = item.Amount,
                        Description = desc,
                        Type = item.Type,
                        CategoryId = item.CategoryId,
                        SubcategoryId = item.SubcategoryId,
                        Notes = notes,
                        CreatedAtUtc = utcNow
                    });
                }

                if (newEntities.Count > 0)
                {
                    await context.Transactions.AddRangeAsync(newEntities, cancellationToken);
                    importedCount = newEntities.Count;
                }
            }

            await context.SaveChangesAsync(cancellationToken);
            await TransactionGroupCleanup.DeleteEmptyGroupsAsync(context, userId, groupsToCheck, cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            logger.LogInformation(
                "Applied Visa enrichment for user {UserId}: {ImportedCount} imported, {CategorizedCount} categorized, {ConvertedCount} settlements converted to Transfer",
                userId, importedCount, categorizedCount, convertedCount);

            return Result<VisaEnrichApplyResult>.Success(new VisaEnrichApplyResult(
                importedCount,
                categorizedCount,
                convertedCount));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while applying Visa enrichment for user {UserId}", userId);
            return Result<VisaEnrichApplyResult>.Failure(
                "A database error occurred while saving Visa transactions.",
                "DATABASE_ERROR");
        }
    }

    private sealed record ExistingTxSnapshot(
        Guid Id,
        DateOnly Date,
        decimal Amount,
        string Description,
        TransactionType Type,
        string? CategoryName
    );
}
