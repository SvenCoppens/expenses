using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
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

            var categoriesToCreate = await ImportCategoryResolver.FindNewMainCategoryNamesAsync(
                context, userId, parsed.Transactions.Select(t => t.CategoryName), cancellationToken);

            var duplicateDetector = await ImportDuplicateDetector.LoadAsync(
                context, userId, parsed.Transactions.Select(t => t.Date).ToList(), cancellationToken);

            var stagedRows = new List<CsvStagedRow>(parsed.Transactions.Count);
            foreach (var tx in parsed.Transactions)
            {
                var match = duplicateDetector.FindMatch(tx.Date, tx.Amount, tx.Description);

                stagedRows.Add(new CsvStagedRow(
                    StagingId: Guid.NewGuid(),
                    Transaction: tx,
                    IsDuplicate: match is not null,
                    DuplicateReason: match is not null ? ImportDuplicateDetector.DescribeMatch(match) : null,
                    SelectedByDefault: match is null));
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
            var entities = new List<Transaction>(selectedTransactions.Count);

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
                userId, entities.Count, categories.CreatedCount);

            return Result<CsvImportResult>.Success(new CsvImportResult(
                entities.Count,
                skippedCount,
                categories.CreatedCount));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while committing CSV import for user {UserId}", userId);
            return Result<CsvImportResult>.Failure("A database error occurred while importing transactions.", "DATABASE_ERROR");
        }
    }
}
