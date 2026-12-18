using System.Globalization;
using System.Text;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Csv;

public class CsvExportService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<CsvExportService> logger) : ICsvExportService
{
    // TransactionGroup is last so older importers that read the first six columns keep working.
    // A group's category override is not exported (it's derived from the members by default).
    private const string HeaderLine = "Date,Amount,Description,Category,Subcategory,TransactionType,TransactionGroup";

    public async Task<Result<CsvExportResult>> ExportTransactionsAsync(
        string userId,
        TransactionFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CsvExportResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var query = context.Transactions
                .AsNoTracking()
                .Include(t => t.Category)
                .Include(t => t.Subcategory)
                .Include(t => t.TransactionGroup)
                .Where(t => t.UserId == userId);

            if (filter is not null)
            {
                if (filter.StartDate.HasValue)
                {
                    query = query.Where(t => t.Date >= filter.StartDate.Value);
                }

                if (filter.EndDate.HasValue)
                {
                    query = query.Where(t => t.Date <= filter.EndDate.Value);
                }

                if (filter.Types is { Count: > 0 })
                {
                    query = query.Where(t => filter.Types.Contains(t.Type));
                }
                else if (filter.Type.HasValue)
                {
                    query = query.Where(t => t.Type == filter.Type.Value);
                }

                if (filter.CategoryIds is { Count: > 0 } || filter.IncludeUncategorized)
                {
                    var categoryIds = filter.CategoryIds ?? [];
                    var includeUncategorized = filter.IncludeUncategorized;
                    query = query.Where(t =>
                        (includeUncategorized && !t.CategoryId.HasValue) ||
                        (t.CategoryId.HasValue && categoryIds.Contains(t.CategoryId.Value)) ||
                        (t.SubcategoryId.HasValue && categoryIds.Contains(t.SubcategoryId.Value)));
                }

                if (filter.PaymentMethods is { Count: > 0 })
                {
                    var paymentMethods = filter.PaymentMethods;
                    query = query.Where(t => paymentMethods.Contains(t.PaymentMethod));
                }

                if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
                {
                    var term = filter.SearchTerm.Trim().ToLower();
                    query = query.Where(t => t.Description.ToLower().Contains(term));
                }
            }

            var transactions = await query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var sb = new StringBuilder();
            sb.AppendLine(HeaderLine);

            foreach (var tx in transactions)
            {
                var dateStr = tx.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var amountStr = tx.Amount.ToString("0.00", CultureInfo.InvariantCulture);
                var desc = EscapeCsv(tx.Description);
                var category = EscapeCsv(tx.Category?.Name ?? string.Empty);
                var subcategory = EscapeCsv(tx.Subcategory?.Name ?? string.Empty);
                var typeStr = tx.Type.ToString();
                var transactionGroup = EscapeCsv(tx.TransactionGroup?.Name ?? string.Empty);

                sb.Append(dateStr).Append(',')
                  .Append(amountStr).Append(',')
                  .Append(desc).Append(',')
                  .Append(category).Append(',')
                  .Append(subcategory).Append(',')
                  .Append(typeStr).Append(',')
                  .AppendLine(transactionGroup);
            }

            var utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            var bytes = utf8WithBom.GetBytes(sb.ToString());
            var fileName = $"expenses-export-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";

            return Result<CsvExportResult>.Success(new CsvExportResult(
                Content: bytes,
                FileName: fileName,
                TransactionCount: transactions.Count));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while exporting CSV for user {UserId}", userId);
            return Result<CsvExportResult>.Failure("A database error occurred while exporting transactions.", "DATABASE_ERROR");
        }
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Neutralize spreadsheet formula injection (CSV/DDE injection)
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        if (value.Contains(',') || value.Contains('"') || value.Contains('\r') || value.Contains('\n'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }
}
