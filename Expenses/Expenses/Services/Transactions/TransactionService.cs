using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.TransactionGroups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Transactions;

public class TransactionService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<TransactionService> logger) : ITransactionService
{
    public async Task<Result<IReadOnlyList<TransactionDto>>> GetTransactionsAsync(
        string userId,
        TransactionFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<TransactionDto>>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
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
                if (filter.TransactionGroupId.HasValue)
                {
                    var groupId = filter.TransactionGroupId.Value;
                    query = query.Where(t => t.TransactionGroupId == groupId);
                }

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

            var results = await query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var dtos = results.Select(MapToDto).ToList();
            return Result<IReadOnlyList<TransactionDto>>.Success(dtos);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while retrieving transactions for user {UserId}", userId);
            return Result<IReadOnlyList<TransactionDto>>.Failure("A database error occurred while retrieving transactions.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<TransactionDto>> GetTransactionByIdAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<TransactionDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var transaction = await context.Transactions
                .AsNoTracking()
                .Include(t => t.Category)
                .Include(t => t.Subcategory)
                .Include(t => t.TransactionGroup)
                .FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId, cancellationToken);

            if (transaction is null)
            {
                return Result<TransactionDto>.Failure("Transaction not found.", "NOT_FOUND");
            }

            return Result<TransactionDto>.Success(MapToDto(transaction));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while retrieving transaction {TransactionId} for user {UserId}", id, userId);
            return Result<TransactionDto>.Failure("A database error occurred while retrieving the transaction.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<TransactionDto>> CreateTransactionAsync(
        string userId,
        CreateTransactionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<TransactionDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (request is null)
        {
            return Result<TransactionDto>.Failure("Request cannot be null.", "INVALID_REQUEST");
        }

        if (request.Amount <= 0m || request.Amount > 1_000_000_000m)
        {
            return Result<TransactionDto>.Failure("Amount must be greater than zero and at most 1,000,000,000.", "INVALID_AMOUNT");
        }

        if (request.PaymentMethod is PaymentMethod paymentMethod && !Enum.IsDefined(paymentMethod))
        {
            return Result<TransactionDto>.Failure("Unknown payment method.", "INVALID_PAYMENT_METHOD");
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result<TransactionDto>.Failure("Description is required.", "INVALID_DESCRIPTION");
        }

        var trimmedDescription = request.Description.Trim();
        if (trimmedDescription.Length > 250)
        {
            return Result<TransactionDto>.Failure("Description cannot exceed 250 characters.", "MAX_LENGTH_EXCEEDED");
        }

        if (request.Notes is { Length: > 1000 })
        {
            return Result<TransactionDto>.Failure("Notes cannot exceed 1000 characters.", "MAX_LENGTH_EXCEEDED");
        }

        if (request.SubcategoryId.HasValue && !request.CategoryId.HasValue)
        {
            return Result<TransactionDto>.Failure("Subcategory cannot be specified without a parent category.", "INVALID_CATEGORY_HIERARCHY");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            Category? category = null;
            if (request.CategoryId.HasValue)
            {
                category = await context.Categories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.CategoryId.Value && c.UserId == userId, cancellationToken);

                if (category is null)
                {
                    return Result<TransactionDto>.Failure("Category not found.", "CATEGORY_NOT_FOUND");
                }
            }

            Category? subcategory = null;
            if (request.SubcategoryId.HasValue)
            {
                subcategory = await context.Categories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.SubcategoryId.Value && c.UserId == userId, cancellationToken);

                if (subcategory is null)
                {
                    return Result<TransactionDto>.Failure("Subcategory not found.", "SUBCATEGORY_NOT_FOUND");
                }

                if (subcategory.ParentCategoryId != request.CategoryId!.Value)
                {
                    return Result<TransactionDto>.Failure("Subcategory does not belong to the specified parent category.", "INVALID_SUBCATEGORY");
                }
            }

            var transaction = new Transaction
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Date = request.Date,
                Amount = request.Amount,
                Description = trimmedDescription,
                Type = request.Type,
                CategoryId = request.CategoryId,
                SubcategoryId = request.SubcategoryId,
                Notes = request.Notes,
                PaymentMethod = request.PaymentMethod,
                CreatedAtUtc = DateTime.UtcNow
            };

            context.Transactions.Add(transaction);
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Created transaction {TransactionId} for user {UserId}", transaction.Id, userId);

            var dto = new TransactionDto(
                Id: transaction.Id,
                Date: transaction.Date,
                Amount: transaction.Amount,
                Description: transaction.Description,
                Type: transaction.Type,
                CategoryId: transaction.CategoryId,
                CategoryName: category?.Name,
                SubcategoryId: transaction.SubcategoryId,
                SubcategoryName: subcategory?.Name,
                Notes: transaction.Notes,
                CreatedAtUtc: transaction.CreatedAtUtc,
                PaymentMethod: transaction.PaymentMethod
            );

            return Result<TransactionDto>.Success(dto);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while creating transaction for user {UserId}", userId);
            return Result<TransactionDto>.Failure("A database error occurred while creating the transaction.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<TransactionDto>> UpdateTransactionAsync(
        string userId,
        Guid id,
        UpdateTransactionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<TransactionDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (request is null)
        {
            return Result<TransactionDto>.Failure("Request cannot be null.", "INVALID_REQUEST");
        }

        if (request.Amount <= 0m || request.Amount > 1_000_000_000m)
        {
            return Result<TransactionDto>.Failure("Amount must be greater than zero and at most 1,000,000,000.", "INVALID_AMOUNT");
        }

        if (request.PaymentMethod is PaymentMethod paymentMethod && !Enum.IsDefined(paymentMethod))
        {
            return Result<TransactionDto>.Failure("Unknown payment method.", "INVALID_PAYMENT_METHOD");
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Result<TransactionDto>.Failure("Description is required.", "INVALID_DESCRIPTION");
        }

        var trimmedDescription = request.Description.Trim();
        if (trimmedDescription.Length > 250)
        {
            return Result<TransactionDto>.Failure("Description cannot exceed 250 characters.", "MAX_LENGTH_EXCEEDED");
        }

        if (request.Notes is { Length: > 1000 })
        {
            return Result<TransactionDto>.Failure("Notes cannot exceed 1000 characters.", "MAX_LENGTH_EXCEEDED");
        }

        if (request.SubcategoryId.HasValue && !request.CategoryId.HasValue)
        {
            return Result<TransactionDto>.Failure("Subcategory cannot be specified without a parent category.", "INVALID_CATEGORY_HIERARCHY");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var transaction = await context.Transactions
                .Include(t => t.TransactionGroup)
                .FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId, cancellationToken);

            if (transaction is null)
            {
                return Result<TransactionDto>.Failure("Transaction not found.", "NOT_FOUND");
            }

            // A transaction group only holds expenses and refunds.
            if (transaction.TransactionGroupId.HasValue && !request.Type.AffectsSpending())
            {
                return Result<TransactionDto>.Failure(
                    $"This transaction belongs to transaction group '{transaction.TransactionGroup?.Name}'. Remove it from the group before changing it to {request.Type}.",
                    "TRANSACTION_GROUP_MEMBER_TYPE");
            }

            Category? category = null;
            if (request.CategoryId.HasValue)
            {
                category = await context.Categories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.CategoryId.Value && c.UserId == userId, cancellationToken);

                if (category is null)
                {
                    return Result<TransactionDto>.Failure("Category not found.", "CATEGORY_NOT_FOUND");
                }
            }

            Category? subcategory = null;
            if (request.SubcategoryId.HasValue)
            {
                subcategory = await context.Categories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.SubcategoryId.Value && c.UserId == userId, cancellationToken);

                if (subcategory is null)
                {
                    return Result<TransactionDto>.Failure("Subcategory not found.", "SUBCATEGORY_NOT_FOUND");
                }

                if (subcategory.ParentCategoryId != request.CategoryId!.Value)
                {
                    return Result<TransactionDto>.Failure("Subcategory does not belong to the specified parent category.", "INVALID_SUBCATEGORY");
                }
            }

            transaction.Date = request.Date;
            transaction.Amount = request.Amount;
            transaction.Description = trimmedDescription;
            transaction.Type = request.Type;
            transaction.CategoryId = request.CategoryId;
            transaction.SubcategoryId = request.SubcategoryId;
            transaction.Notes = request.Notes;
            if (request.PaymentMethod.HasValue)
            {
                transaction.PaymentMethod = request.PaymentMethod.Value;
            }

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Updated transaction {TransactionId} for user {UserId}", transaction.Id, userId);

            var dto = new TransactionDto(
                Id: transaction.Id,
                Date: transaction.Date,
                Amount: transaction.Amount,
                Description: transaction.Description,
                Type: transaction.Type,
                CategoryId: transaction.CategoryId,
                CategoryName: category?.Name,
                SubcategoryId: transaction.SubcategoryId,
                SubcategoryName: subcategory?.Name,
                Notes: transaction.Notes,
                CreatedAtUtc: transaction.CreatedAtUtc,
                PaymentMethod: transaction.PaymentMethod,
                TransactionGroupId: transaction.TransactionGroupId,
                TransactionGroupName: transaction.TransactionGroup?.Name
            );

            return Result<TransactionDto>.Success(dto);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while updating transaction {TransactionId} for user {UserId}", id, userId);
            return Result<TransactionDto>.Failure("A database error occurred while updating the transaction.", "DATABASE_ERROR");
        }
    }

    public async Task<Result> DeleteTransactionAsync(
        string userId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var transaction = await context.Transactions
                .FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId, cancellationToken);

            if (transaction is null)
            {
                return Result.Failure("Transaction not found.", "NOT_FOUND");
            }

            var groupId = transaction.TransactionGroupId;

            context.Transactions.Remove(transaction);
            await context.SaveChangesAsync(cancellationToken);

            if (groupId.HasValue)
            {
                await TransactionGroupCleanup.DeleteEmptyGroupsAsync(context, userId, [groupId.Value], cancellationToken);
            }

            logger.LogInformation("Deleted transaction {TransactionId} for user {UserId}", id, userId);

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while deleting transaction {TransactionId} for user {UserId}", id, userId);
            return Result.Failure("A database error occurred while deleting the transaction.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<int>> DeleteTransactionsBulkAsync(
        string userId,
        IReadOnlyList<Guid> transactionIds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<int>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (transactionIds is null)
        {
            return Result<int>.Failure("Transaction IDs cannot be null.", "INVALID_REQUEST");
        }

        if (transactionIds.Count == 0)
        {
            return Result<int>.Success(0);
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var affectedGroupIds = await context.Transactions
                .Where(t => t.UserId == userId && transactionIds.Contains(t.Id) && t.TransactionGroupId != null)
                .Select(t => t.TransactionGroupId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken);

            var affected = await context.Transactions
                .Where(t => t.UserId == userId && transactionIds.Contains(t.Id))
                .ExecuteDeleteAsync(cancellationToken);

            await TransactionGroupCleanup.DeleteEmptyGroupsAsync(context, userId, affectedGroupIds, cancellationToken);

            logger.LogInformation("Bulk deleted {Count} transactions for user {UserId}", affected, userId);

            return Result<int>.Success(affected);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while bulk deleting transactions for user {UserId}", userId);
            return Result<int>.Failure("A database error occurred while deleting transactions.", "DATABASE_ERROR");
        }
    }

    internal static TransactionDto MapToDto(Transaction transaction) =>
        new(
            Id: transaction.Id,
            Date: transaction.Date,
            Amount: transaction.Amount,
            Description: transaction.Description,
            Type: transaction.Type,
            CategoryId: transaction.CategoryId,
            CategoryName: transaction.Category?.Name,
            SubcategoryId: transaction.SubcategoryId,
            SubcategoryName: transaction.Subcategory?.Name,
            Notes: transaction.Notes,
            CreatedAtUtc: transaction.CreatedAtUtc,
            PaymentMethod: transaction.PaymentMethod,
            TransactionGroupId: transaction.TransactionGroupId,
            TransactionGroupName: transaction.TransactionGroup?.Name
        );
}
