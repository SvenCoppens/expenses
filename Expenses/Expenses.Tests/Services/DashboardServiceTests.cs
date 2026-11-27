using Expenses.Data;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Dashboard;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class DashboardServiceTests : IDisposable
{
    private readonly SqliteTestDbFixture _fixture = new();
    private readonly DashboardService _sut;

    public DashboardServiceTests()
    {
        _sut = new DashboardService(_fixture.Factory, NullLogger<DashboardService>.Instance);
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

    private async Task<Category> SeedCategoryAsync(
        string userId,
        string name,
        Guid? parentId = null,
        string? colorCode = null)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var cat = new Category
        {
            UserId = userId,
            Name = name,
            ParentCategoryId = parentId,
            ColorCode = colorCode
        };
        ctx.Categories.Add(cat);
        await ctx.SaveChangesAsync();
        return cat;
    }

    private async Task SeedTransactionAsync(
        string userId,
        DateOnly date,
        decimal amount,
        string description,
        TransactionType type,
        Guid? categoryId = null,
        Guid? subcategoryId = null)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        ctx.Transactions.Add(new Transaction
        {
            UserId = userId,
            Date = date,
            Amount = amount,
            Description = description,
            Type = type,
            CategoryId = categoryId,
            SubcategoryId = subcategoryId
        });
        await ctx.SaveChangesAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetDashboardSummaryAsync_EmptyUserId_ReturnsInvalidUserError(string userId)
    {
        var result = await _sut.GetDashboardSummaryAsync(userId);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_USER_ID");
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_StartDateAfterEndDate_ReturnsInvalidDateRangeError()
    {
        var userId = await SeedUserAsync();

        var result = await _sut.GetDashboardSummaryAsync(
            userId,
            startDate: new DateOnly(2026, 11, 30),
            endDate: new DateOnly(2026, 11, 1));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_DATE_RANGE");
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_IsolatesDataByUser()
    {
        var userA = await SeedUserAsync("user-a", "a@example.com");
        var userB = await SeedUserAsync("user-b", "b@example.com");

        await SeedTransactionAsync(userA, new DateOnly(2026, 11, 5), 100m, "User A Expense", TransactionType.Expense);
        await SeedTransactionAsync(userB, new DateOnly(2026, 11, 5), 999m, "User B Expense", TransactionType.Expense);
        await SeedTransactionAsync(userB, new DateOnly(2026, 11, 5), 2500m, "User B Income", TransactionType.Income);

        var result = await _sut.GetDashboardSummaryAsync(userA);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalExpenses.Should().Be(100m);
        result.Value.TotalIncome.Should().Be(0m);
        result.Value.TransactionCount.Should().Be(1);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_CalculatesTotalsAndCategoryDrilldownPercentages()
    {
        var userId = await SeedUserAsync();
        var food = await SeedCategoryAsync(userId, "Food", colorCode: "#198754");
        var groceries = await SeedCategoryAsync(userId, "Groceries", food.Id);
        var restaurants = await SeedCategoryAsync(userId, "Restaurants", food.Id);
        var housing = await SeedCategoryAsync(userId, "Housing", colorCode: "#0d6efd");

        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 3000m, "Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 3), 500m, "Rent", TransactionType.Expense, housing.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 5), 210m, "Supermarket", TransactionType.Expense, food.Id, groceries.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 10), 90m, "Bistro", TransactionType.Expense, food.Id, restaurants.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 12), 200m, "Misc Cash", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 15), 400m, "Savings Transfer", TransactionType.Transfer);

        var result = await _sut.GetDashboardSummaryAsync(
            userId,
            new DateOnly(2026, 11, 1),
            new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        var summary = result.Value!;

        summary.MonthCount.Should().Be(1);
        summary.TotalIncome.Should().Be(3000m);
        summary.TotalExpenses.Should().Be(1000m);
        summary.NetSaved.Should().Be(2000m);
        summary.TotalTransfers.Should().Be(400m);
        summary.SavingsRatePercent.Should().Be(66.7m);
        summary.UncategorizedCount.Should().Be(1);
        summary.UncategorizedAmount.Should().Be(200m);
        summary.TransactionCount.Should().Be(6);

        summary.CategoryBreakdown.Should().HaveCount(3);
        summary.CategoryBreakdown[0].CategoryName.Should().Be("Housing");
        summary.CategoryBreakdown[0].TotalAmount.Should().Be(500m);
        summary.CategoryBreakdown[0].Percentage.Should().Be(50.0m);

        var foodBreakdown = summary.CategoryBreakdown[1];
        foodBreakdown.CategoryName.Should().Be("Food");
        foodBreakdown.ColorCode.Should().Be("#198754");
        foodBreakdown.TotalAmount.Should().Be(300m);
        foodBreakdown.Percentage.Should().Be(30.0m);
        foodBreakdown.Subcategories.Should().HaveCount(2);
        foodBreakdown.Subcategories[0].SubcategoryName.Should().Be("Groceries");
        foodBreakdown.Subcategories[0].TotalAmount.Should().Be(210m);
        foodBreakdown.Subcategories[0].PercentageOfParent.Should().Be(70.0m);
        foodBreakdown.Subcategories[1].SubcategoryName.Should().Be("Restaurants");
        foodBreakdown.Subcategories[1].TotalAmount.Should().Be(90m);
        foodBreakdown.Subcategories[1].PercentageOfParent.Should().Be(30.0m);

        summary.CategoryBreakdown[2].CategoryName.Should().Be("Uncategorized");
        summary.CategoryBreakdown[2].TotalAmount.Should().Be(200m);
        summary.CategoryBreakdown[2].Percentage.Should().Be(20.0m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_MultiMonthRange_CalculatesMonthlyAveragesAndTrends()
    {
        var userId = await SeedUserAsync();
        var food = await SeedCategoryAsync(userId, "Food", colorCode: "#198754");

        await SeedTransactionAsync(userId, new DateOnly(2026, 9, 1), 2000m, "Sep Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 9, 10), 300m, "Sep Food", TransactionType.Expense, food.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 1), 2500m, "Oct Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 10), 600m, "Oct Food", TransactionType.Expense, food.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 3000m, "Nov Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 10), 600m, "Nov Food", TransactionType.Expense, food.Id);

        var result = await _sut.GetDashboardSummaryAsync(
            userId,
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        var summary = result.Value!;

        summary.MonthCount.Should().Be(3);
        summary.TotalIncome.Should().Be(7500m);
        summary.TotalExpenses.Should().Be(1500m);
        summary.NetSaved.Should().Be(6000m);
        summary.AverageMonthlyIncome.Should().Be(2500m);
        summary.AverageMonthlyExpenses.Should().Be(500m);
        summary.AverageMonthlySaved.Should().Be(2000m);

        summary.CategoryBreakdown.Should().ContainSingle();
        summary.CategoryBreakdown[0].MonthlyAverage.Should().Be(500m);

        summary.MonthlyTrends.Should().HaveCount(3);
        summary.MonthlyTrends[0].Label.Should().Be("Sep 2026");
        summary.MonthlyTrends[0].Saved.Should().Be(1700m);
        summary.MonthlyTrends[2].Label.Should().Be("Nov 2026");
        summary.MonthlyTrends[2].Saved.Should().Be(2400m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_CapsRecentTransactionsAtFiveOrderedByDateDescending()
    {
        var userId = await SeedUserAsync();

        for (var day = 1; day <= 7; day++)
        {
            await SeedTransactionAsync(
                userId,
                new DateOnly(2026, 11, day),
                day * 10m,
                $"Tx Day {day}",
                TransactionType.Expense);
        }

        var result = await _sut.GetDashboardSummaryAsync(userId);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecentTransactions.Should().HaveCount(5);
        result.Value.RecentTransactions[0].Description.Should().Be("Tx Day 7");
        result.Value.RecentTransactions[4].Description.Should().Be("Tx Day 3");
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_ComputesPeriodOverPeriodComparison()
    {
        var userId = await SeedUserAsync();

        // October 2026 (previous period): Income 2000, Expenses 1000, Net 1000
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 1), 2000m, "Oct Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 15), 1000m, "Oct Rent", TransactionType.Expense);

        // November 2026 (current period): Income 2500 (+25%), Expenses 800 (-20%), Net 1700 (+70%)
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 2500m, "Nov Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 15), 800m, "Nov Rent", TransactionType.Expense);

        var result = await _sut.GetDashboardSummaryAsync(
            userId,
            new DateOnly(2026, 11, 1),
            new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        var comp = result.Value!.Comparison;
        comp.Should().NotBeNull();
        comp!.PreviousIncome.Should().Be(2000m);
        comp.PreviousExpenses.Should().Be(1000m);
        comp.PreviousNetSaved.Should().Be(1000m);
        comp.IncomeDeltaPercent.Should().Be(25.0m);
        comp.ExpensesDeltaPercent.Should().Be(-20.0m);
        comp.NetSavedDeltaPercent.Should().Be(70.0m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_AggregatesTopMerchantsAndLargestExpenses()
    {
        var userId = await SeedUserAsync();

        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 40m, "Coffee Shop", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 2), 60m, "coffee shop", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 3), 500m, "Landlord", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 4), 200m, "Supermarket", TransactionType.Expense);

        var result = await _sut.GetDashboardSummaryAsync(
            userId,
            new DateOnly(2026, 11, 1),
            new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        var summary = result.Value!;

        summary.TopMerchants.Should().HaveCount(3);
        summary.TopMerchants[0].MerchantName.Should().Be("Landlord");
        summary.TopMerchants[0].TotalAmount.Should().Be(500m);
        summary.TopMerchants[1].MerchantName.Should().Be("Supermarket");
        summary.TopMerchants[2].TotalAmount.Should().Be(100m);
        summary.TopMerchants[2].TransactionCount.Should().Be(2);

        summary.LargestExpenses.Should().HaveCount(4);
        summary.LargestExpenses[0].Description.Should().Be("Landlord");
        summary.LargestExpenses[0].Amount.Should().Be(500m);
    }
}
