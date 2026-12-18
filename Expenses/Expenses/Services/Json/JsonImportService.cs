using System.Text;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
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

            var existingCategories = await context.Categories
                .AsNoTracking()
                .Where(c => c.UserId == userId && c.ParentCategoryId == null)
                .Select(c => c.Name)
                .ToListAsync(cancellationToken);

            var existingCategorySet = new HashSet<string>(existingCategories, StringComparer.OrdinalIgnoreCase);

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

            var minDate = parsed.Transactions.Min(t => t.Date).AddDays(-1);
            var maxDate = parsed.Transactions.Max(t => t.Date).AddDays(1);

            var candidateTransactions = await context.Transactions
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.Date >= minDate && t.Date <= maxDate)
                .Select(t => new DuplicateCandidate(t.Date, t.Amount, t.Description))
                .ToListAsync(cancellationToken);

            var duplicateDetector = new ImportDuplicateDetector(candidateTransactions);

            List<JsonStagedRow> stagedRows = new(parsed.Transactions.Count);
            List<string> categoriesToCreate = [];
            var seenNewCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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

                if (!string.IsNullOrWhiteSpace(tx.CategoryName) &&
                    !existingCategorySet.Contains(tx.CategoryName) &&
                    seenNewCategories.Add(tx.CategoryName))
                {
                    categoriesToCreate.Add(tx.CategoryName);
                }

                var match = duplicateDetector.FindMatch(tx.Date, tx.Amount, tx.Description);

                var isDuplicate = match is not null;
                var reason = match is not null
                    ? $"Matches existing transaction on {match.Date:yyyy-MM-dd} ({match.Description}, €{match.Amount:N2})"
                    : null;

                stagedRows.Add(new JsonStagedRow(
                    StagingId: Guid.NewGuid(),
                    Transaction: tx,
                    IsDuplicate: isDuplicate,
                    DuplicateReason: reason,
                    SelectedByDefault: !isDuplicate,
                    MatchedRuleName: matchedRuleName));
            }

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

            var existingCategories = await context.Categories
                .Where(c => c.UserId == userId)
                .ToListAsync(cancellationToken);

            var parentMap = existingCategories
                .Where(c => c.ParentCategoryId == null)
                .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var subMap = existingCategories
                .Where(c => c.ParentCategoryId.HasValue)
                .GroupBy(c => (c.ParentCategoryId!.Value, c.Name.ToLowerInvariant()))
                .ToDictionary(g => g.Key, g => g.First());

            var nextDisplayOrder = existingCategories
                .Where(c => c.ParentCategoryId == null)
                .Select(c => c.DisplayOrder)
                .DefaultIfEmpty(0)
                .Max() + 1;

            var createdCategoriesCount = 0;
            List<Category> newCategories = [];

            foreach (var row in selectedTransactions)
            {
                if (string.IsNullOrWhiteSpace(row.CategoryName))
                {
                    continue;
                }

                var catName = row.CategoryName.Trim();
                if (catName.Length > 100)
                {
                    catName = catName[..100];
                }

                if (!parentMap.TryGetValue(catName, out var parentCategory))
                {
                    parentCategory = new Category
                    {
                        UserId = userId,
                        Name = catName,
                        ParentCategoryId = null,
                        DisplayOrder = nextDisplayOrder++,
                        Necessity = SpendingNecessityResolver.Default
                    };
                    parentMap[catName] = parentCategory;
                    newCategories.Add(parentCategory);
                    createdCategoriesCount++;
                }

                if (!string.IsNullOrWhiteSpace(row.SubcategoryName))
                {
                    var subName = row.SubcategoryName.Trim();
                    if (subName.Length > 100)
                    {
                        subName = subName[..100];
                    }

                    var subKey = (parentCategory.Id, subName.ToLowerInvariant());
                    if (!subMap.ContainsKey(subKey))
                    {
                        var subCategory = new Category
                        {
                            UserId = userId,
                            Name = subName,
                            ParentCategoryId = parentCategory.Id,
                            DisplayOrder = 1
                        };
                        subMap[subKey] = subCategory;
                        newCategories.Add(subCategory);
                        createdCategoriesCount++;
                    }
                }
            }

            if (newCategories.Count > 0)
            {
                await context.Categories.AddRangeAsync(newCategories, cancellationToken);
            }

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

                Guid? categoryId = null;
                Guid? subcategoryId = null;

                if (!string.IsNullOrWhiteSpace(row.CategoryName) &&
                    parentMap.TryGetValue(row.CategoryName.Trim(), out var parent))
                {
                    categoryId = parent.Id;

                    if (!string.IsNullOrWhiteSpace(row.SubcategoryName) &&
                        subMap.TryGetValue((parent.Id, row.SubcategoryName.Trim().ToLowerInvariant()), out var sub))
                    {
                        subcategoryId = sub.Id;
                    }
                }

                var desc = row.Description.Trim();
                if (desc.Length > 250)
                {
                    desc = desc[..250];
                }

                string? notes = null;
                if (!string.IsNullOrWhiteSpace(row.Notes))
                {
                    notes = row.Notes.Trim();
                    if (notes.Length > 500)
                    {
                        notes = notes[..500];
                    }
                }

                entities.Add(new Transaction
                {
                    UserId = userId,
                    Date = row.Date,
                    Amount = row.Amount,
                    Description = desc,
                    Type = row.Type,
                    CategoryId = categoryId,
                    SubcategoryId = subcategoryId,
                    Notes = notes,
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
                userId, entities.Count, createdCategoriesCount);

            return Result<JsonImportResult>.Success(new JsonImportResult(
                entities.Count,
                skippedCount,
                createdCategoriesCount));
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
