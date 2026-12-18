using System.Text;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Csv;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class CsvExportServiceTests : IDisposable
{
    private readonly SqliteTestDbFixture _fixture = new();
    private readonly CsvExportService _sut;

    public CsvExportServiceTests()
    {
        _sut = new CsvExportService(_fixture.Factory, NullLogger<CsvExportService>.Instance);
    }

    public void Dispose() => _fixture.Dispose();

    private async Task<string> SeedUserAsync(string id = "user-1", string email = "user1@example.com")
    {
        await using var ctx = await _fixture.CreateContextAsync();
        ctx.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant()
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ExportTransactionsAsync_EmptyUserId_ReturnsInvalidUserError(string userId)
    {
        var result = await _sut.ExportTransactionsAsync(userId);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_USER_ID");
    }

    [Fact]
    public async Task ExportTransactionsAsync_IsolatesByUserAndEscapesCsvFields()
    {
        var userA = await SeedUserAsync("user-a", "a@example.com");
        var userB = await SeedUserAsync("user-b", "b@example.com");

        await using (var ctx = await _fixture.CreateContextAsync())
        {
            var food = new Category { UserId = userA, Name = "Food & Dining" };
            var groceries = new Category { UserId = userA, Name = "Groceries", ParentCategoryId = food.Id };
            ctx.Categories.AddRange(food, groceries);

            ctx.Transactions.AddRange(
                new Transaction
                {
                    UserId = userA,
                    Date = new DateOnly(2026, 11, 15),
                    Amount = 42.50m,
                    Description = "Market, \"Fresh\" Goods",
                    Type = TransactionType.Expense,
                    CategoryId = food.Id,
                    SubcategoryId = groceries.Id
                },
                new Transaction
                {
                    UserId = userB,
                    Date = new DateOnly(2026, 11, 15),
                    Amount = 999m,
                    Description = "Other User Tx",
                    Type = TransactionType.Income
                });

            await ctx.SaveChangesAsync();
        }

        var result = await _sut.ExportTransactionsAsync(userA);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TransactionCount.Should().Be(1);

        var csvText = Encoding.UTF8.GetString(result.Value.Content).TrimStart('\uFEFF');
        csvText.Should().Contain("Date,Amount,Description,Category,Subcategory,TransactionType");
        csvText.Should().Contain("2026-11-15,42.50,\"Market, \"\"Fresh\"\" Goods\",Food & Dining,Groceries,Expense");
        csvText.Should().NotContain("Other User Tx");
    }

    [Fact]
    public async Task ExportTransactionsAsync_RoundTripsThroughCsvTransactionParser()
    {
        var userId = await SeedUserAsync();

        await using (var ctx = await _fixture.CreateContextAsync())
        {
            var food = new Category { UserId = userId, Name = "Food" };
            var restaurants = new Category { UserId = userId, Name = "Restaurants", ParentCategoryId = food.Id };
            ctx.Categories.AddRange(food, restaurants);

            ctx.Transactions.AddRange(
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 10),
                    Amount = 35.75m,
                    Description = "Bistro",
                    Type = TransactionType.Expense,
                    CategoryId = food.Id,
                    SubcategoryId = restaurants.Id
                },
                new Transaction
                {
                    UserId = userId,
                    Date = new DateOnly(2026, 11, 1),
                    Amount = 2500.00m,
                    Description = "Salary",
                    Type = TransactionType.Income
                });

            await ctx.SaveChangesAsync();
        }

        var exportResult = await _sut.ExportTransactionsAsync(userId);
        exportResult.IsSuccess.Should().BeTrue();

        var parser = new CsvTransactionParser();
        await using var ms = new MemoryStream(exportResult.Value!.Content);
        var parseResult = await parser.ParseAsync(ms);

        parseResult.IsSuccess.Should().BeTrue();
        parseResult.Value!.Transactions.Should().HaveCount(2);
        parseResult.Value.Transactions.Should().ContainSingle(t =>
            t.Date == new DateOnly(2026, 11, 10) &&
            t.Amount == 35.75m &&
            t.Description == "Bistro" &&
            t.Type == TransactionType.Expense &&
            t.CategoryName == "Food" &&
            t.SubcategoryName == "Restaurants");
        parseResult.Value.Transactions.Should().ContainSingle(t =>
            t.Date == new DateOnly(2026, 11, 1) &&
            t.Amount == 2500.00m &&
            t.Description == "Salary" &&
            t.Type == TransactionType.Income);
    }

    [Fact]
    public async Task ExportTransactionsAsync_Refund_RoundTripsThroughCsvTransactionParser()
    {
        var userId = await SeedUserAsync();

        await using (var ctx = await _fixture.CreateContextAsync())
        {
            var food = new Category { UserId = userId, Name = "Food" };
            ctx.Categories.Add(food);
            ctx.Transactions.Add(new Transaction
            {
                UserId = userId,
                Date = new DateOnly(2026, 11, 12),
                Amount = 700m,
                Description = "Friends pay back dinner",
                Type = TransactionType.Refund,
                CategoryId = food.Id
            });
            await ctx.SaveChangesAsync();
        }

        var exportResult = await _sut.ExportTransactionsAsync(userId);
        exportResult.IsSuccess.Should().BeTrue();
        Encoding.UTF8.GetString(exportResult.Value!.Content).Should().Contain(",Food,,Refund");

        await using var ms = new MemoryStream(exportResult.Value.Content);
        var parseResult = await new CsvTransactionParser().ParseAsync(ms);

        parseResult.IsSuccess.Should().BeTrue();
        parseResult.Value!.Transactions.Should().ContainSingle(t =>
            t.Amount == 700m &&
            t.Type == TransactionType.Refund &&
            t.CategoryName == "Food");
    }

    [Fact]
    public async Task ExportTransactionsAsync_TransactionGroup_RoundTripsThroughCsvTransactionParser()
    {
        var userId = await SeedUserAsync();

        await using (var ctx = await _fixture.CreateContextAsync())
        {
            var group = new TransactionGroup { UserId = userId, Name = "Barcelona, May" };
            ctx.TransactionGroups.Add(group);
            ctx.Transactions.AddRange(
                new Transaction { UserId = userId, Date = new DateOnly(2026, 5, 2), Amount = 400m, Description = "Hotel", Type = TransactionType.Expense, TransactionGroup = group },
                new Transaction { UserId = userId, Date = new DateOnly(2026, 6, 3), Amount = 60m, Description = "Payback", Type = TransactionType.Refund, TransactionGroup = group },
                new Transaction { UserId = userId, Date = new DateOnly(2026, 6, 4), Amount = 9m, Description = "Lunch", Type = TransactionType.Expense });
            await ctx.SaveChangesAsync();
        }

        var exportResult = await _sut.ExportTransactionsAsync(userId);
        exportResult.IsSuccess.Should().BeTrue();
        var csv = Encoding.UTF8.GetString(exportResult.Value!.Content);
        csv.Should().StartWith("Date,Amount,Description,Category,Subcategory,TransactionType,TransactionGroup");
        csv.Should().Contain("\"Barcelona, May\"");

        await using var ms = new MemoryStream(exportResult.Value.Content);
        var parseResult = await new CsvTransactionParser().ParseAsync(ms);

        parseResult.IsSuccess.Should().BeTrue();
        var parsed = parseResult.Value!.Transactions;
        parsed.Single(t => t.Description == "Hotel").TransactionGroupName.Should().Be("Barcelona, May");
        parsed.Single(t => t.Description == "Payback").TransactionGroupName.Should().Be("Barcelona, May");
        parsed.Single(t => t.Description == "Lunch").TransactionGroupName.Should().BeNull();
    }

    [Fact]
    public async Task ExportTransactionsAsync_WithDateFilter_ExportsMatchingRangeOnly()
    {
        var userId = await SeedUserAsync();

        await using (var ctx = await _fixture.CreateContextAsync())
        {
            ctx.Transactions.AddRange(
                new Transaction { UserId = userId, Date = new DateOnly(2026, 10, 15), Amount = 10m, Description = "Oct", Type = TransactionType.Expense },
                new Transaction { UserId = userId, Date = new DateOnly(2026, 11, 15), Amount = 20m, Description = "Nov", Type = TransactionType.Expense });
            await ctx.SaveChangesAsync();
        }

        var filter = new TransactionFilter(StartDate: new DateOnly(2026, 11, 1), EndDate: new DateOnly(2026, 11, 30));
        var result = await _sut.ExportTransactionsAsync(userId, filter);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TransactionCount.Should().Be(1);
        var csvText = Encoding.UTF8.GetString(result.Value.Content);
        csvText.Should().Contain("Nov");
        csvText.Should().NotContain("Oct");
    }

    [Fact]
    public async Task ExportTransactionsAsync_NeutralizesFormulaInjectionPrefixes()
    {
        var userId = await SeedUserAsync();

        await using (var ctx = await _fixture.CreateContextAsync())
        {
            ctx.Transactions.Add(new Transaction
            {
                UserId = userId,
                Date = new DateOnly(2026, 11, 15),
                Amount = 10.00m,
                Description = "=CMD|'/C calc'!A0",
                Type = TransactionType.Expense
            });
            await ctx.SaveChangesAsync();
        }

        var result = await _sut.ExportTransactionsAsync(userId);

        result.IsSuccess.Should().BeTrue();
        var csvText = Encoding.UTF8.GetString(result.Value!.Content);
        csvText.Should().Contain("'=CMD|'/C calc'!A0");
    }
}
