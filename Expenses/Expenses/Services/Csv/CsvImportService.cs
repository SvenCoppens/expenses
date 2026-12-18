using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using Expenses.Services.TransactionGroups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Csv;

public class CsvImportService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ICsvTransactionParser parser,
    ILogger<CsvImportService> logger) : ICsvImportService
{
    public const long MaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB

    public async Task<Result<CsvImportPreviewResult>> PreviewImportAsync(
        string userId,
        Stream csvStream,
        string fileName,
        long? fileSize = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CsvImportPreviewResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (string.IsNullOrWhiteSpace(fileName) ||
            !string.Equals(Path.GetExtension(fileName), ".csv", StringComparison.OrdinalIgnoreCase))
        {
            return Result<CsvImportPreviewResult>.Failure("Please upload a valid .csv file.", "INVALID_FILE_TYPE");
        }

        if (fileSize is > MaxFileSizeBytes)
        {
            return Result<CsvImportPreviewResult>.Failure("CSV file size exceeds the 5 MB limit.", "FILE_TOO_LARGE");
        }

        if (csvStream is null)
        {
            return Result<CsvImportPreviewResult>.Failure("CSV stream cannot be null.", "INVALID_STREAM");
        }

        var parseResult = await parser.ParseAsync(csvStream, cancellationToken);
        if (!parseResult.IsSuccess || parseResult.Value is null)
        {
            return Result<CsvImportPreviewResult>.Failure(
                parseResult.ErrorMessage ?? "Failed to parse CSV file.",
                parseResult.ErrorCode ?? "PARSE_ERROR");
        }

        var parsed = parseResult.Value;
        if (parsed.Transactions.Count == 0)
        {
            return Result<CsvImportPreviewResult>.Success(new CsvImportPreviewResult(
                parsed.DetectedFormat,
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

            var minDate = parsed.Transactions.Min(t => t.Date).AddDays(-1);
            var maxDate = parsed.Transactions.Max(t => t.Date).AddDays(1);

            var candidateTransactions = await context.Transactions
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.Date >= minDate && t.Date <= maxDate)
                .Select(t => new DuplicateCandidate(t.Date, t.Amount, t.Description))
                .ToListAsync(cancellationToken);

            var duplicateDetector = new ImportDuplicateDetector(candidateTransactions);

            var stagedRows = new List<CsvStagedRow>(parsed.Transactions.Count);
            var categoriesToCreate = new List<string>();
            var seenNewCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var tx in parsed.Transactions)
            {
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

                stagedRows.Add(new CsvStagedRow(
                    StagingId: Guid.NewGuid(),
                    Transaction: tx,
                    IsDuplicate: isDuplicate,
                    DuplicateReason: reason,
                    SelectedByDefault: !isDuplicate));
            }

            logger.LogInformation(
                "Previewed CSV import for user {UserId}: {Total} rows, {Duplicates} suspected duplicates, {NewCategories} new categories",
                userId, stagedRows.Count, stagedRows.Count(r => r.IsDuplicate), categoriesToCreate.Count);

            return Result<CsvImportPreviewResult>.Success(new CsvImportPreviewResult(
                parsed.DetectedFormat,
                stagedRows,
                categoriesToCreate,
                parsed.Warnings));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while previewing CSV import for user {UserId}", userId);
            return Result<CsvImportPreviewResult>.Failure("A database error occurred while checking existing transactions.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CsvImportResult>> ConfirmImportAsync(
        string userId,
        IReadOnlyList<ParsedCsvTransaction> selectedTransactions,
        int totalParsedCount = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CsvImportResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (selectedTransactions is null || selectedTransactions.Count == 0)
        {
            return Result<CsvImportResult>.Failure("No transactions were selected for import.", "NO_TRANSACTIONS_SELECTED");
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
            var newCategories = new List<Category>();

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
            var entities = new List<Transaction>(selectedTransactions.Count);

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

                entities.Add(new Transaction
                {
                    UserId = userId,
                    Date = row.Date,
                    Amount = row.Amount,
                    Description = desc,
                    Type = row.Type,
                    CategoryId = categoryId,
                    SubcategoryId = subcategoryId,
                    PaymentMethod = Enum.IsDefined(row.PaymentMethod) ? row.PaymentMethod : PaymentMethod.Bank,
                    TransactionGroup = TransactionGroupImportResolver.Find(transactionGroups, row.Type, row.TransactionGroupName),
                    CreatedAtUtc = utcNow
                });
            }

            if (entities.Count == 0)
            {
                return Result<CsvImportResult>.Failure("No valid transactions could be imported.", "NO_VALID_TRANSACTIONS");
            }

            await context.Transactions.AddRangeAsync(entities, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            var skippedCount = Math.Max(0, totalParsedCount - entities.Count);

            logger.LogInformation(
                "Committed CSV import for user {UserId}: {ImportedCount} transactions imported, {CreatedCategoriesCount} categories created",
                userId, entities.Count, createdCategoriesCount);

            return Result<CsvImportResult>.Success(new CsvImportResult(
                entities.Count,
                skippedCount,
                createdCategoriesCount));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while committing CSV import for user {UserId}", userId);
            return Result<CsvImportResult>.Failure("A database error occurred while importing transactions.", "DATABASE_ERROR");
        }
    }
}
