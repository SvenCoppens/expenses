using Expenses.Common;
using Expenses.Data;
using Expenses.Data.Configurations;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.TransactionGroups;

public class TransactionGroupService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<TransactionGroupService> logger) : ITransactionGroupService
{
    public async Task<Result<IReadOnlyList<TransactionGroupDto>>> GetTransactionGroupsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<TransactionGroupDto>>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var groups = await LoadGroupsAsync(context, userId, null, cancellationToken);
            return Result<IReadOnlyList<TransactionGroupDto>>.Success(groups);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while retrieving transaction groups for user {UserId}", userId);
            return Result<IReadOnlyList<TransactionGroupDto>>.Failure("A database error occurred while retrieving transaction groups.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<IReadOnlyList<TransactionGroupDto>>> GetTransactionGroupsByIdsAsync(
        string userId,
        IReadOnlyCollection<Guid> transactionGroupIds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<TransactionGroupDto>>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (transactionGroupIds is null || transactionGroupIds.Count == 0)
        {
            return Result<IReadOnlyList<TransactionGroupDto>>.Success([]);
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var groups = await LoadGroupsAsync(context, userId, transactionGroupIds, cancellationToken);
            return Result<IReadOnlyList<TransactionGroupDto>>.Success(groups);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while retrieving transaction groups for user {UserId}", userId);
            return Result<IReadOnlyList<TransactionGroupDto>>.Failure("A database error occurred while retrieving transaction groups.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<TransactionGroupDto>> GetTransactionGroupAsync(
        string userId,
        Guid transactionGroupId,
        CancellationToken cancellationToken = default)
    {
        var result = await GetTransactionGroupsByIdsAsync(userId, [transactionGroupId], cancellationToken);
        if (!result.IsSuccess)
        {
            return Result<TransactionGroupDto>.Failure(result.ErrorMessage!, result.ErrorCode);
        }

        return result.Value is [var group]
            ? Result<TransactionGroupDto>.Success(group)
            : Result<TransactionGroupDto>.Failure("Transaction group not found.", "NOT_FOUND");
    }

    public async Task<Result<TransactionGroupMembershipResult>> CreateTransactionGroupAsync(
        string userId,
        CreateTransactionGroupRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<TransactionGroupMembershipResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (request is null)
        {
            return Result<TransactionGroupMembershipResult>.Failure("Request cannot be null.", "INVALID_REQUEST");
        }

        if (request.TransactionIds is null || request.TransactionIds.Count == 0)
        {
            return Result<TransactionGroupMembershipResult>.Failure("Select at least one transaction for the transaction group.", "NO_TRANSACTIONS_SELECTED");
        }

        var nameError = ValidateName(request.Name, out var name);
        if (nameError is not null)
        {
            return Result<TransactionGroupMembershipResult>.Failure(nameError.Value.Message, nameError.Value.Code);
        }

        if (request.Notes is { Length: > TransactionGroupConfiguration.MaxNotesLength })
        {
            return Result<TransactionGroupMembershipResult>.Failure("Notes cannot exceed 1000 characters.", "MAX_LENGTH_EXCEEDED");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            if (await NameExistsAsync(context, userId, name, null, cancellationToken))
            {
                return Result<TransactionGroupMembershipResult>.Failure($"A transaction group named '{name}' already exists.", "DUPLICATE_NAME");
            }

            var categoryError = await ValidateCategoryOverrideAsync(context, userId, request.CategoryId, request.SubcategoryId, cancellationToken);
            if (categoryError is not null)
            {
                return Result<TransactionGroupMembershipResult>.Failure(categoryError.Value.Message, categoryError.Value.Code);
            }

            var group = new TransactionGroup
            {
                UserId = userId,
                Name = name,
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                CategoryId = request.CategoryId,
                SubcategoryId = request.CategoryId.HasValue ? request.SubcategoryId : null,
                CreatedAtUtc = DateTime.UtcNow
            };
            context.TransactionGroups.Add(group);

            var added = await AddMembersAsync(context, userId, group, request.TransactionIds, request.ConvertIncomeToRefund, cancellationToken);
            if (!added.IsSuccess)
            {
                return added;
            }

            await dbTransaction.CommitAsync(cancellationToken);

            logger.LogInformation(
                "Created transaction group {TransactionGroupId} with {Count} transactions for user {UserId}",
                group.Id, added.Value!.AddedCount, userId);

            return added;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while creating a transaction group for user {UserId}", userId);
            return Result<TransactionGroupMembershipResult>.Failure("A database error occurred while creating the transaction group.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<TransactionGroupMembershipResult>> AddTransactionsAsync(
        string userId,
        Guid transactionGroupId,
        IReadOnlyList<Guid> transactionIds,
        bool convertIncomeToRefund = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<TransactionGroupMembershipResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (transactionIds is null || transactionIds.Count == 0)
        {
            return Result<TransactionGroupMembershipResult>.Failure("Select at least one transaction.", "NO_TRANSACTIONS_SELECTED");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var group = await context.TransactionGroups
                .FirstOrDefaultAsync(g => g.Id == transactionGroupId && g.UserId == userId, cancellationToken);
            if (group is null)
            {
                return Result<TransactionGroupMembershipResult>.Failure("Transaction group not found.", "NOT_FOUND");
            }

            var added = await AddMembersAsync(context, userId, group, transactionIds, convertIncomeToRefund, cancellationToken);
            if (!added.IsSuccess)
            {
                return added;
            }

            await dbTransaction.CommitAsync(cancellationToken);

            logger.LogInformation(
                "Added {Count} transactions to transaction group {TransactionGroupId} for user {UserId}",
                added.Value!.AddedCount, group.Id, userId);

            return added;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while adding transactions to transaction group {TransactionGroupId} for user {UserId}", transactionGroupId, userId);
            return Result<TransactionGroupMembershipResult>.Failure("A database error occurred while updating the transaction group.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<int>> RemoveTransactionsAsync(
        string userId,
        IReadOnlyList<Guid> transactionIds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<int>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (transactionIds is null || transactionIds.Count == 0)
        {
            return Result<int>.Success(0);
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var transactions = await context.Transactions
                .Where(t => t.UserId == userId && transactionIds.Contains(t.Id) && t.TransactionGroupId != null)
                .ToListAsync(cancellationToken);

            var groupIds = transactions.Select(t => t.TransactionGroupId!.Value).Distinct().ToList();
            foreach (var transaction in transactions)
            {
                transaction.TransactionGroupId = null;
            }

            await context.SaveChangesAsync(cancellationToken);
            await TransactionGroupCleanup.DeleteEmptyGroupsAsync(context, userId, groupIds, cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            logger.LogInformation("Removed {Count} transactions from their transaction group for user {UserId}", transactions.Count, userId);

            return Result<int>.Success(transactions.Count);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while removing transactions from transaction groups for user {UserId}", userId);
            return Result<int>.Failure("A database error occurred while updating the transaction group.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<TransactionGroupDto>> UpdateTransactionGroupAsync(
        string userId,
        Guid transactionGroupId,
        UpdateTransactionGroupRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<TransactionGroupDto>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (request is null)
        {
            return Result<TransactionGroupDto>.Failure("Request cannot be null.", "INVALID_REQUEST");
        }

        var nameError = ValidateName(request.Name, out var name);
        if (nameError is not null)
        {
            return Result<TransactionGroupDto>.Failure(nameError.Value.Message, nameError.Value.Code);
        }

        if (request.Notes is { Length: > TransactionGroupConfiguration.MaxNotesLength })
        {
            return Result<TransactionGroupDto>.Failure("Notes cannot exceed 1000 characters.", "MAX_LENGTH_EXCEEDED");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var group = await context.TransactionGroups
                .FirstOrDefaultAsync(g => g.Id == transactionGroupId && g.UserId == userId, cancellationToken);
            if (group is null)
            {
                return Result<TransactionGroupDto>.Failure("Transaction group not found.", "NOT_FOUND");
            }

            if (await NameExistsAsync(context, userId, name, group.Id, cancellationToken))
            {
                return Result<TransactionGroupDto>.Failure($"A transaction group named '{name}' already exists.", "DUPLICATE_NAME");
            }

            var categoryError = await ValidateCategoryOverrideAsync(context, userId, request.CategoryId, request.SubcategoryId, cancellationToken);
            if (categoryError is not null)
            {
                return Result<TransactionGroupDto>.Failure(categoryError.Value.Message, categoryError.Value.Code);
            }

            group.Name = name;
            group.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
            group.CategoryId = request.CategoryId;
            group.SubcategoryId = request.CategoryId.HasValue ? request.SubcategoryId : null;

            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Updated transaction group {TransactionGroupId} for user {UserId}", group.Id, userId);

            var groups = await LoadGroupsAsync(context, userId, [group.Id], cancellationToken);
            return Result<TransactionGroupDto>.Success(groups[0]);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while updating transaction group {TransactionGroupId} for user {UserId}", transactionGroupId, userId);
            return Result<TransactionGroupDto>.Failure("A database error occurred while updating the transaction group.", "DATABASE_ERROR");
        }
    }

    public async Task<Result> DeleteTransactionGroupAsync(
        string userId,
        Guid transactionGroupId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

            var group = await context.TransactionGroups
                .FirstOrDefaultAsync(g => g.Id == transactionGroupId && g.UserId == userId, cancellationToken);
            if (group is null)
            {
                return Result.Failure("Transaction group not found.", "NOT_FOUND");
            }

            // Explicit, so dissolving doesn't depend on the database enforcing ON DELETE SET NULL.
            await context.Transactions
                .Where(t => t.UserId == userId && t.TransactionGroupId == group.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.TransactionGroupId, (Guid?)null), cancellationToken);

            context.TransactionGroups.Remove(group);
            await context.SaveChangesAsync(cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            logger.LogInformation("Dissolved transaction group {TransactionGroupId} for user {UserId}", transactionGroupId, userId);

            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while deleting transaction group {TransactionGroupId} for user {UserId}", transactionGroupId, userId);
            return Result.Failure("A database error occurred while deleting the transaction group.", "DATABASE_ERROR");
        }
    }

    /// <summary>
    /// Validates and adds the transactions to <paramref name="group"/>, then saves. The caller owns the database
    /// transaction.
    /// </summary>
    private static async Task<Result<TransactionGroupMembershipResult>> AddMembersAsync(
        ApplicationDbContext context,
        string userId,
        TransactionGroup group,
        IReadOnlyList<Guid> transactionIds,
        bool convertIncomeToRefund,
        CancellationToken cancellationToken)
    {
        var ids = transactionIds.Distinct().ToList();

        var transactions = await context.Transactions
            .Where(t => t.UserId == userId && ids.Contains(t.Id))
            .ToListAsync(cancellationToken);

        // Another user's transaction is reported exactly like a missing one.
        if (transactions.Count != ids.Count)
        {
            return Result<TransactionGroupMembershipResult>.Failure("One or more transactions were not found.", "TRANSACTION_NOT_FOUND");
        }

        if (transactions.Any(t => t.Type == TransactionType.Transfer))
        {
            return Result<TransactionGroupMembershipResult>.Failure(
                "Transfers can't be added to a transaction group.", "TRANSFER_NOT_ALLOWED");
        }

        var incomeCount = transactions.Count(t => t.Type == TransactionType.Income);
        if (incomeCount > 0 && !convertIncomeToRefund)
        {
            return Result<TransactionGroupMembershipResult>.Failure(
                $"{incomeCount} selected transaction(s) are Income. Confirm converting them to Refund to add them to the transaction group.",
                "INCOME_NEEDS_CONVERSION");
        }

        var previousGroupIds = new List<Guid>();
        var movedCount = 0;

        foreach (var transaction in transactions)
        {
            if (transaction.Type == TransactionType.Income)
            {
                transaction.Type = TransactionType.Refund;
            }

            if (transaction.TransactionGroupId is { } previous && previous != group.Id)
            {
                previousGroupIds.Add(previous);
                movedCount++;
            }

            transaction.TransactionGroup = group;
            transaction.TransactionGroupId = group.Id;
        }

        // An uncategorized refund takes the group's category, so it isn't "Uncategorized" in the Items view.
        var existingMembers = await context.Transactions
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.TransactionGroupId == group.Id && !ids.Contains(t.Id))
            .ToListAsync(cancellationToken);

        var allMembers = existingMembers.Concat(transactions).Select(ToMember).ToList();
        var effective = TransactionGroupCalculator.ResolveCategory(group.CategoryId, group.SubcategoryId, allMembers);

        if (effective.CategoryId.HasValue)
        {
            foreach (var refund in transactions.Where(t => t.Type == TransactionType.Refund && !t.CategoryId.HasValue))
            {
                refund.CategoryId = effective.CategoryId;
                refund.SubcategoryId = effective.SubcategoryId;
            }
        }

        await context.SaveChangesAsync(cancellationToken);

        var deletedGroups = await TransactionGroupCleanup.DeleteEmptyGroupsAsync(
            context, userId, previousGroupIds.Distinct().ToList(), cancellationToken);

        return Result<TransactionGroupMembershipResult>.Success(new TransactionGroupMembershipResult(
            TransactionGroupId: group.Id,
            AddedCount: transactions.Count,
            MovedFromOtherGroupCount: movedCount,
            ConvertedToRefundCount: incomeCount,
            DeletedEmptyGroupCount: deletedGroups));
    }

    private static async Task<IReadOnlyList<TransactionGroupDto>> LoadGroupsAsync(
        ApplicationDbContext context,
        string userId,
        IReadOnlyCollection<Guid>? groupIds,
        CancellationToken cancellationToken)
    {
        var query = context.TransactionGroups
            .AsNoTracking()
            .AsSplitQuery()
            .Include(g => g.Transactions).ThenInclude(t => t.Category)
            .Include(g => g.Transactions).ThenInclude(t => t.Subcategory)
            .Where(g => g.UserId == userId);

        if (groupIds is not null)
        {
            query = query.Where(g => groupIds.Contains(g.Id));
        }

        var groups = await query.ToListAsync(cancellationToken);

        var categoryNames = await context.Categories
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        return groups
            .Select(g => ToDto(g, categoryNames))
            .OrderByDescending(g => g.GroupDate)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static TransactionGroupDto ToDto(TransactionGroup group, IReadOnlyDictionary<Guid, string> categoryNames)
    {
        var members = group.Transactions
            .Where(t => t.UserId == group.UserId)
            .OrderBy(t => t.Date)
            .ThenBy(t => t.CreatedAtUtc)
            .ToList();

        var calculatorMembers = members.Select(ToMember).ToList();
        var effective = TransactionGroupCalculator.ResolveCategory(group.CategoryId, group.SubcategoryId, calculatorMembers);

        return new TransactionGroupDto(
            Id: group.Id,
            Name: group.Name,
            Notes: group.Notes,
            GroupDate: TransactionGroupCalculator.GroupDate(calculatorMembers),
            FirstDate: members.Count > 0 ? members.Min(t => t.Date) : null,
            LastDate: members.Count > 0 ? members.Max(t => t.Date) : null,
            ItemCount: members.Count,
            NetAmount: TransactionGroupCalculator.NetAmount(calculatorMembers),
            EffectiveCategoryId: effective.CategoryId,
            EffectiveCategoryName: Lookup(categoryNames, effective.CategoryId),
            EffectiveSubcategoryId: effective.SubcategoryId,
            EffectiveSubcategoryName: Lookup(categoryNames, effective.SubcategoryId),
            CategoryOverrideId: group.CategoryId,
            SubcategoryOverrideId: group.SubcategoryId,
            Members: members
                .Select(t => TransactionService.MapToDto(t) with
                {
                    TransactionGroupId = group.Id,
                    TransactionGroupName = group.Name
                })
                .ToList());
    }

    internal static TransactionGroupCalculator.Member ToMember(Transaction t) =>
        new(t.Id, t.Date, t.Amount, t.Type, t.CategoryId, t.SubcategoryId, t.CreatedAtUtc);

    private static string? Lookup(IReadOnlyDictionary<Guid, string> names, Guid? id) =>
        id.HasValue && names.TryGetValue(id.Value, out var name) ? name : null;

    private static (string Message, string Code)? ValidateName(string? rawName, out string name)
    {
        name = rawName?.Trim() ?? string.Empty;

        if (name.Length == 0)
        {
            return ("A transaction group name is required.", "INVALID_NAME");
        }

        if (name.Length > TransactionGroupConfiguration.MaxNameLength)
        {
            return ("A transaction group name cannot exceed 100 characters.", "MAX_LENGTH_EXCEEDED");
        }

        return null;
    }

    private static Task<bool> NameExistsAsync(
        ApplicationDbContext context,
        string userId,
        string name,
        Guid? excludeId,
        CancellationToken cancellationToken)
    {
        // The Name column uses the NOCASE collation, so this comparison is case-insensitive.
        return context.TransactionGroups.AnyAsync(
            g => g.UserId == userId && g.Name == name && (!excludeId.HasValue || g.Id != excludeId.Value),
            cancellationToken);
    }

    private static async Task<(string Message, string Code)?> ValidateCategoryOverrideAsync(
        ApplicationDbContext context,
        string userId,
        Guid? categoryId,
        Guid? subcategoryId,
        CancellationToken cancellationToken)
    {
        if (!categoryId.HasValue)
        {
            return subcategoryId.HasValue
                ? ("Subcategory cannot be specified without a parent category.", "INVALID_CATEGORY_HIERARCHY")
                : null;
        }

        var categoryExists = await context.Categories
            .AnyAsync(c => c.Id == categoryId.Value && c.UserId == userId && c.ParentCategoryId == null, cancellationToken);
        if (!categoryExists)
        {
            return ("Category not found.", "CATEGORY_NOT_FOUND");
        }

        if (subcategoryId.HasValue)
        {
            var subcategoryValid = await context.Categories
                .AnyAsync(c => c.Id == subcategoryId.Value && c.UserId == userId && c.ParentCategoryId == categoryId.Value, cancellationToken);
            if (!subcategoryValid)
            {
                return ("Subcategory does not belong to the specified parent category.", "INVALID_SUBCATEGORY");
            }
        }

        return null;
    }
}
