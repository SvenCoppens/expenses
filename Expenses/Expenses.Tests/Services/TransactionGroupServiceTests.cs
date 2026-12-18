using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.TransactionGroups;
using Expenses.Services.Transactions;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class TransactionGroupServiceTests : IDisposable
{
    private const string UserId = "user-1";
    private const string OtherUserId = "user-2";

    private readonly SqliteTestDbFixture _fixture = new();
    private readonly TransactionGroupService _sut;

    public TransactionGroupServiceTests()
    {
        _sut = new TransactionGroupService(_fixture.Factory, NullLogger<TransactionGroupService>.Instance);
    }

    public void Dispose() => _fixture.Dispose();

    private async Task SeedUsersAsync()
    {
        await using var ctx = await _fixture.CreateContextAsync();
        foreach (var (id, email) in new[] { (UserId, "user1@example.com"), (OtherUserId, "user2@example.com") })
        {
            ctx.Users.Add(new ApplicationUser
            {
                Id = id,
                UserName = email,
                NormalizedUserName = email.ToUpperInvariant(),
                Email = email,
                NormalizedEmail = email.ToUpperInvariant()
            });
        }
        await ctx.SaveChangesAsync();
    }

    private async Task<Category> SeedCategoryAsync(string name, string userId = UserId)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var category = new Category { UserId = userId, Name = name };
        ctx.Categories.Add(category);
        await ctx.SaveChangesAsync();
        return category;
    }

    private async Task<Guid> SeedTransactionAsync(
        DateOnly date,
        decimal amount,
        TransactionType type,
        Guid? categoryId = null,
        string description = "tx",
        string userId = UserId)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var tx = new Transaction
        {
            UserId = userId,
            Date = date,
            Amount = amount,
            Description = description,
            Type = type,
            CategoryId = categoryId
        };
        ctx.Transactions.Add(tx);
        await ctx.SaveChangesAsync();
        return tx.Id;
    }

    private async Task<Guid> CreateGroupAsync(string name, params Guid[] ids)
    {
        var result = await _sut.CreateTransactionGroupAsync(UserId, new CreateTransactionGroupRequest(name, ids));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value!.TransactionGroupId;
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_ExpensesAndRefund_NetsAndTakesLargestExpenseCategory()
    {
        // Arrange: the Barcelona trip.
        await SeedUsersAsync();
        var travel = await SeedCategoryAsync("Travel");
        var food = await SeedCategoryAsync("Food");
        var hotel = await SeedTransactionAsync(new DateOnly(2026, 5, 2), 400m, TransactionType.Expense, travel.Id);
        var dinner = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 120m, TransactionType.Expense, food.Id);
        var payback = await SeedTransactionAsync(new DateOnly(2026, 6, 3), 60m, TransactionType.Refund);

        // Act
        var groupId = await CreateGroupAsync("Barcelona", hotel, dinner, payback);
        var group = (await _sut.GetTransactionGroupAsync(UserId, groupId)).Value!;

        // Assert
        group.ItemCount.Should().Be(3);
        group.NetAmount.Should().Be(460m);
        group.EffectiveCategoryId.Should().Be(travel.Id);
        group.CategoryOverrideId.Should().BeNull();
        group.GroupDate.Should().Be(new DateOnly(2026, 5, 1));
        group.FirstDate.Should().Be(new DateOnly(2026, 5, 1));
        group.LastDate.Should().Be(new DateOnly(2026, 6, 3));
        group.Members.Should().OnlyContain(m => m.TransactionGroupId == groupId && m.TransactionGroupName == "Barcelona");
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_UncategorizedRefund_GetsGroupCategory()
    {
        await SeedUsersAsync();
        var travel = await SeedCategoryAsync("Travel");
        var hotel = await SeedTransactionAsync(new DateOnly(2026, 5, 2), 400m, TransactionType.Expense, travel.Id);
        var payback = await SeedTransactionAsync(new DateOnly(2026, 5, 3), 60m, TransactionType.Refund);

        await CreateGroupAsync("Barcelona", hotel, payback);

        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.Transactions.SingleAsync(t => t.Id == payback)).CategoryId.Should().Be(travel.Id);
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_DuplicateNameIgnoringCase_Fails()
    {
        await SeedUsersAsync();
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense);
        var b = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 20m, TransactionType.Expense);
        await CreateGroupAsync("Barcelona", a);

        var result = await _sut.CreateTransactionGroupAsync(UserId, new CreateTransactionGroupRequest("barcelona", [b]));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("DUPLICATE_NAME");
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_Transfer_IsRejected()
    {
        await SeedUsersAsync();
        var transfer = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 100m, TransactionType.Transfer);

        var result = await _sut.CreateTransactionGroupAsync(UserId, new CreateTransactionGroupRequest("Trip", [transfer]));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("TRANSFER_NOT_ALLOWED");
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.TransactionGroups.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_IncomeWithoutConversion_IsRejected()
    {
        await SeedUsersAsync();
        var income = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 30m, TransactionType.Income);

        var result = await _sut.CreateTransactionGroupAsync(UserId, new CreateTransactionGroupRequest("Trip", [income]));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INCOME_NEEDS_CONVERSION");
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_IncomeWithConversion_BecomesRefund()
    {
        await SeedUsersAsync();
        var expense = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 90m, TransactionType.Expense);
        var income = await SeedTransactionAsync(new DateOnly(2026, 5, 2), 30m, TransactionType.Income);

        var result = await _sut.CreateTransactionGroupAsync(
            UserId, new CreateTransactionGroupRequest("Dinner", [expense, income], ConvertIncomeToRefund: true));

        result.IsSuccess.Should().BeTrue();
        result.Value!.ConvertedToRefundCount.Should().Be(1);
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.Transactions.SingleAsync(t => t.Id == income)).Type.Should().Be(TransactionType.Refund);
    }

    [Fact]
    public async Task CreateTransactionGroupAsync_OtherUsersTransaction_IsRejected()
    {
        await SeedUsersAsync();
        var foreign = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense, userId: OtherUserId);

        var result = await _sut.CreateTransactionGroupAsync(UserId, new CreateTransactionGroupRequest("Trip", [foreign]));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("TRANSACTION_NOT_FOUND");
    }

    [Fact]
    public async Task AddTransactionsAsync_MovingLastMember_DeletesOldGroup()
    {
        await SeedUsersAsync();
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense);
        var b = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 20m, TransactionType.Expense);
        var oldGroup = await CreateGroupAsync("Old", a);
        var newGroup = await CreateGroupAsync("New", b);

        var result = await _sut.AddTransactionsAsync(UserId, newGroup, [a]);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MovedFromOtherGroupCount.Should().Be(1);
        result.Value.DeletedEmptyGroupCount.Should().Be(1);
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.TransactionGroups.AnyAsync(g => g.Id == oldGroup)).Should().BeFalse();
        (await ctx.Transactions.CountAsync(t => t.TransactionGroupId == newGroup)).Should().Be(2);
    }

    [Fact]
    public async Task RemoveTransactionsAsync_LastMember_DeletesGroup()
    {
        await SeedUsersAsync();
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense);
        var groupId = await CreateGroupAsync("Solo", a);

        var result = await _sut.RemoveTransactionsAsync(UserId, [a]);

        result.IsSuccess.Should().BeTrue();
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.TransactionGroups.AnyAsync(g => g.Id == groupId)).Should().BeFalse();
        (await ctx.Transactions.SingleAsync(t => t.Id == a)).TransactionGroupId.Should().BeNull();
    }

    [Fact]
    public async Task DeleteTransactionGroupAsync_KeepsTransactions()
    {
        await SeedUsersAsync();
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense);
        var b = await SeedTransactionAsync(new DateOnly(2026, 5, 2), 5m, TransactionType.Refund);
        var groupId = await CreateGroupAsync("Evening", a, b);

        var result = await _sut.DeleteTransactionGroupAsync(UserId, groupId);

        result.IsSuccess.Should().BeTrue();
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.TransactionGroups.AnyAsync()).Should().BeFalse();
        (await ctx.Transactions.CountAsync(t => t.TransactionGroupId == null)).Should().Be(2);
    }

    [Fact]
    public async Task UpdateTransactionGroupAsync_CategoryOverride_WinsOverLargestExpense()
    {
        await SeedUsersAsync();
        var travel = await SeedCategoryAsync("Travel");
        var leisure = await SeedCategoryAsync("Leisure");
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 400m, TransactionType.Expense, travel.Id);
        var groupId = await CreateGroupAsync("Trip", a);

        var result = await _sut.UpdateTransactionGroupAsync(
            UserId, groupId, new UpdateTransactionGroupRequest("Trip 2026", "Notes", leisure.Id));

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("Trip 2026");
        result.Value.EffectiveCategoryId.Should().Be(leisure.Id);
        result.Value.CategoryOverrideId.Should().Be(leisure.Id);
    }

    [Fact]
    public async Task UpdateTransactionAsync_GroupMemberToIncome_IsRejected()
    {
        await SeedUsersAsync();
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense, description: "Dinner");
        await CreateGroupAsync("Evening", a);
        var transactionService = new TransactionService(_fixture.Factory, NullLogger<TransactionService>.Instance);

        var result = await transactionService.UpdateTransactionAsync(UserId, a, new UpdateTransactionRequest(
            new DateOnly(2026, 5, 1), 10m, "Dinner", TransactionType.Income, null, null, null));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("TRANSACTION_GROUP_MEMBER_TYPE");
    }

    [Fact]
    public async Task DeleteTransactionAsync_LastGroupMember_DeletesGroup()
    {
        await SeedUsersAsync();
        var a = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 10m, TransactionType.Expense);
        var groupId = await CreateGroupAsync("Solo", a);
        var transactionService = new TransactionService(_fixture.Factory, NullLogger<TransactionService>.Instance);

        var result = await transactionService.DeleteTransactionAsync(UserId, a);

        result.IsSuccess.Should().BeTrue();
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.TransactionGroups.AnyAsync(g => g.Id == groupId)).Should().BeFalse();
    }

    [Fact]
    public async Task ListBuilder_PartialMatch_ShowsMatchingMembersWithOwnAmounts()
    {
        await SeedUsersAsync();
        var hotel = await SeedTransactionAsync(new DateOnly(2026, 5, 2), 400m, TransactionType.Expense);
        var dinner = await SeedTransactionAsync(new DateOnly(2026, 5, 1), 120m, TransactionType.Expense);
        var payback = await SeedTransactionAsync(new DateOnly(2026, 5, 3), 60m, TransactionType.Refund);
        var groupId = await CreateGroupAsync("Barcelona", hotel, dinner, payback);
        var group = (await _sut.GetTransactionGroupAsync(UserId, groupId)).Value!;

        // Only the dinner matched the filters.
        var matching = group.Members.Where(m => m.Id == dinner).ToList();
        var items = TransactionListBuilder.Build(matching, [group]);

        items.Should().ContainSingle();
        var item = items[0];
        item.IsGroup.Should().BeTrue();
        item.AllMembersMatch.Should().BeFalse();
        item.MatchingMembers.Should().ContainSingle().Which.Amount.Should().Be(120m);

        // The group counts with its full net in the totals.
        var summary = TransactionListBuilder.Summarize(items);
        summary.NetExpenses.Should().Be(460m);
    }
}
