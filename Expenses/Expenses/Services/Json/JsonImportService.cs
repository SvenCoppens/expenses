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

namespace Expenses.Services.Json;

public class JsonImportService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    IJsonTransactionParser parser,
    ILogger<JsonImportService> logger) : IJsonImportService
{
    public const int MaxPayloadBytes = 5 * 1024 * 1024; // 5 MB

    public async Task<Result<JsonImportPreviewResult>> PreviewImportAsync(
        string userId,
        string jsonPayload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<JsonImportPreviewResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return Result<JsonImportPreviewResult>.Failure("JSON payload cannot be empty.", "EMPTY_JSON");
        }

        if (Encoding.UTF8.GetByteCount(jsonPayload) > MaxPayloadBytes)
        {
            return Result<JsonImportPreviewResult>.Failure("JSON payload exceeds the 5 MB limit.", "PAYLOAD_TOO_LARGE");
        }

        var parseResult = await parser.ParseAsync(jsonPayload, cancellationToken);
        if (!parseResult.IsSuccess || parseResult.Value is null)
        {
            return Result<JsonImportPreviewResult>.Failure(
                parseResult.ErrorMessage ?? "Failed to parse JSON payload.",
                parseResult.ErrorCode ?? "PARSE_ERROR");
        }

        var parsed = parseResult.Value;
        if (parsed.Transactions.Count == 0)
        {
            return Result<JsonImportPreviewResult>.Success(new JsonImportPreviewResult(
                [],
                [],
                parsed.Warnings));
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var rules = await CategoryRuleQueries.LoadEnabledAsync(context, userId, cancellationToken);

            var duplicateDetector = await ImportDuplicateDetector.LoadAsync(
                context, userId, parsed.Transactions.Select(t => t.Date).ToList(), cancellationToken);

            List<JsonStagedRow> stagedRows = new(parsed.Transactions.Count);

            foreach (var rawTx in parsed.Transactions)
            {
                var tx = rawTx;
                string? matchedRuleName = null;

                if (rules.Count > 0)
                {
                    var ruleMatch = CategoryRuleEvaluator.Evaluate(
                        rules,
                        new RuleMatchCandidate(tx.Description, tx.Recipient, tx.Notes, tx.Type, tx.Amount));

                    if (ruleMatch is not null)
                    {
                        tx = tx with
                        {
                            CategoryName = ruleMatch.CategoryName,
                            SubcategoryName = ruleMatch.SubcategoryName,
                            Type = ruleMatch.ResolveType(tx.Type)
                        };
                        matchedRuleName = ruleMatch.RuleName;
                    }
                }

                var match = duplicateDetector.FindMatch(tx.Date, tx.Amount, tx.Description);

                stagedRows.Add(new JsonStagedRow(
                    StagingId: Guid.NewGuid(),
                    Transaction: tx,
                    IsDuplicate: match is not null,
                    DuplicateReason: match is not null ? ImportDuplicateDetector.DescribeMatch(match) : null,
                    SelectedByDefault: match is null,
                    MatchedRuleName: matchedRuleName));
            }

            // After the rules ran: a rule can name a category the file doesn't.
            var categoriesToCreate = await ImportCategoryResolver.FindNewMainCategoryNamesAsync(
                context, userId, stagedRows.Select(r => r.Transaction.CategoryName), cancellationToken);

            logger.LogInformation(
                "Previewed JSON import for user {UserId}: {Total} rows, {Duplicates} suspected duplicates, {NewCategories} new categories",
                userId, stagedRows.Count, stagedRows.Count(r => r.IsDuplicate), categoriesToCreate.Count);

            return Result<JsonImportPreviewResult>.Success(new JsonImportPreviewResult(
                stagedRows,
                categoriesToCreate,
                parsed.Warnings));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while previewing JSON import for user {UserId}", userId);
            return Result<JsonImportPreviewResult>.Failure(
                "A database error occurred while checking existing transactions.",
                "DATABASE_ERROR");
        }
    }

    public async Task<Result<JsonImportResult>> ConfirmImportAsync(
        string userId,
        IReadOnlyList<ParsedJsonTransaction> selectedTransactions,
        int totalParsedCount = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<JsonImportResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (selectedTransactions is null || selectedTransactions.Count == 0)
        {
            return Result<JsonImportResult>.Failure("No transactions were selected for import.", "NO_TRANSACTIONS_SELECTED");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var categories = await ImportCategoryResolver.LoadAsync(context, userId, cancellationToken);

            // Only expenses and refunds can be in a transaction group; other rows import without one.
            var (transactionGroups, _) = await TransactionGroupImportResolver.ResolveAsync(
                context,
                userId,
                selectedTransactions
                    .Where(r => r.Amount > 0 && !string.IsNullOrWhiteSpace(r.Description) &&
                                TransactionGroupImportResolver.CanJoinGroup(r.Type))
                    .Select(r => r.TransactionGroupName),
                cancellationToken);

            var utcNow = DateTime.UtcNow;
            List<Transaction> entities = new(selectedTransactions.Count);

            foreach (var row in selectedTransactions)
            {
                if (row.Amount <= 0 || string.IsNullOrWhiteSpace(row.Description))
                {
                    continue;
                }

                var (categoryId, subcategoryId) = categories.Resolve(row.CategoryName, row.SubcategoryName);

                entities.Add(new Transaction
                {
                    UserId = userId,
                    Date = row.Date,
                    Amount = row.Amount,
                    Description = ImportText.Description(row.Description),
                    Type = row.Type,
                    CategoryId = categoryId,
                    SubcategoryId = subcategoryId,
                    Notes = ImportText.Notes(row.Notes),
                    PaymentMethod = Enum.IsDefined(row.PaymentMethod) ? row.PaymentMethod : PaymentMethod.Bank,
                    TransactionGroup = TransactionGroupImportResolver.Find(transactionGroups, row.Type, row.TransactionGroupName),
                    CreatedAtUtc = utcNow
                });
            }

            if (entities.Count == 0)
            {
                return Result<JsonImportResult>.Failure("No valid transactions could be imported.", "NO_VALID_TRANSACTIONS");
            }

            await context.Transactions.AddRangeAsync(entities, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            var skippedCount = Math.Max(0, totalParsedCount - entities.Count);

            logger.LogInformation(
                "Committed JSON import for user {UserId}: {ImportedCount} transactions imported, {CreatedCategoriesCount} categories created",
                userId, entities.Count, categories.CreatedCount);

            return Result<JsonImportResult>.Success(new JsonImportResult(
                entities.Count,
                skippedCount,
                categories.CreatedCount));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while committing JSON import for user {UserId}", userId);
            return Result<JsonImportResult>.Failure(
                "A database error occurred while importing transactions.",
                "DATABASE_ERROR");
        }
    }
}
