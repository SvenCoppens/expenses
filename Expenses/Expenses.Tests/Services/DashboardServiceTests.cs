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
        string? colorCode = null,
        SpendingNecessity? necessity = null)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var cat = new Category
        {
            UserId = userId,
            Name = name,
            ParentCategoryId = parentId,
            ColorCode = colorCode,
            Necessity = necessity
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

    #region Refunds

    [Fact]
    public async Task GetDashboardSummaryAsync_RefundReducesCategorySpendAndIsNotIncome()
    {
        // Arrange: €800 restaurant bill paid up front, friends pay back €700.
        var userId = await SeedUserAsync();
        var food = await SeedCategoryAsync(userId, "Food");
        var restaurant = await SeedCategoryAsync(userId, "Restaurant", food.Id);
        var housing = await SeedCategoryAsync(userId, "Housing");

        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 3000m, "Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 2), 900m, "Rent", TransactionType.Expense, housing.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 10), 800m, "Dinner", TransactionType.Expense, food.Id, restaurant.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 12), 700m, "Friends pay back", TransactionType.Refund, food.Id, restaurant.Id);

        // Act
        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        // Assert
        result.IsSuccess.Should().BeTrue();
        var summary = result.Value!;

        summary.TotalIncome.Should().Be(3000m, "a refund is not income");
        summary.TotalExpenses.Should().Be(1000m, "900 rent + 800 dinner - 700 refund");
        summary.NetSaved.Should().Be(2000m);
        summary.SavingsRatePercent.Should().Be(66.7m);
        summary.TotalRefunds.Should().Be(700m);
        summary.RefundCount.Should().Be(1);
        summary.ExpenseCount.Should().Be(2);
        summary.IncomeCount.Should().Be(1);

        var foodBreakdown = summary.CategoryBreakdown.Single(c => c.CategoryName == "Food");
        foodBreakdown.TotalAmount.Should().Be(100m);
        foodBreakdown.Percentage.Should().Be(10.0m);
        foodBreakdown.RefundSurplus.Should().Be(0m);
        foodBreakdown.Subcategories.Should().ContainSingle()
            .Which.TotalAmount.Should().Be(100m);

        summary.CategoryBreakdown.Single(c => c.CategoryName == "Housing").Percentage.Should().Be(90.0m);

        summary.TopMerchants.Should().NotContain(m => m.MerchantName == "Friends pay back");
        summary.LargestExpenses.Should().NotContain(t => t.Type == TransactionType.Refund);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_RefundLargerThanCategorySpend_ClampsCategoryAndReportsSurplus()
    {
        // Arrange: expense was paid last month, only the reimbursement falls in this period.
        var userId = await SeedUserAsync();
        var food = await SeedCategoryAsync(userId, "Food");
        var housing = await SeedCategoryAsync(userId, "Housing");

        await SeedTransactionAsync(userId, new DateOnly(2026, 12, 3), 500m, "Rent", TransactionType.Expense, housing.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 12, 4), 50m, "Lunch", TransactionType.Expense, food.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 12, 5), 300m, "Payback November dinner", TransactionType.Refund, food.Id);

        // Act
        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        // Assert
        result.IsSuccess.Should().BeTrue();
        var summary = result.Value!;

        summary.TotalExpenses.Should().Be(250m, "the period total is netted but not clamped per category");

        var foodBreakdown = summary.CategoryBreakdown.Single(c => c.CategoryName == "Food");
        foodBreakdown.TotalAmount.Should().Be(0m);
        foodBreakdown.Percentage.Should().Be(0m);
        foodBreakdown.RefundSurplus.Should().Be(250m);

        var housingBreakdown = summary.CategoryBreakdown.Single(c => c.CategoryName == "Housing");
        housingBreakdown.TotalAmount.Should().Be(500m);
        housingBreakdown.Percentage.Should().Be(100.0m, "percentages are taken of the clamped category amounts");
        summary.CategoryBreakdown[0].CategoryName.Should().Be("Housing");
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_OnlyRefundsInPeriod_TotalExpensesIsNegative()
    {
        var userId = await SeedUserAsync();
        await SeedTransactionAsync(userId, new DateOnly(2026, 12, 5), 120m, "Shop return", TransactionType.Refund);

        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalExpenses.Should().Be(-120m);
        result.Value.NetSaved.Should().Be(120m);
        result.Value.DailyAverageExpenses.Should().Be(0m);
        result.Value.CategoryBreakdown.Should().ContainSingle()
            .Which.RefundSurplus.Should().Be(120m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_UncategorizedRefund_CountsAsRowToReviewAndReducesAmount()
    {
        var userId = await SeedUserAsync();
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 3), 200m, "Unknown shop", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 8), 50m, "Partial refund", TransactionType.Refund);

        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        result.Value!.UncategorizedCount.Should().Be(2);
        result.Value.UncategorizedAmount.Should().Be(150m);
        var uncategorized = result.Value.CategoryBreakdown.Should().ContainSingle().Subject;
        uncategorized.CategoryName.Should().Be("Uncategorized");
        uncategorized.TotalAmount.Should().Be(150m);
        uncategorized.TransactionCount.Should().Be(2);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_MonthlyTrends_NetRefundsPerMonth()
    {
        var userId = await SeedUserAsync();
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 1), 2000m, "Oct Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 20), 800m, "Oct Dinner", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 2000m, "Nov Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 5), 300m, "Nov Groceries", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 6), 700m, "Oct Dinner payback", TransactionType.Refund);

        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        var trends = result.Value!.MonthlyTrends;
        trends.Should().HaveCount(2);
        trends[0].Income.Should().Be(2000m);
        trends[0].Expenses.Should().Be(800m);
        trends[0].Saved.Should().Be(1200m);
        trends[1].Income.Should().Be(2000m, "the refund is not income");
        trends[1].Expenses.Should().Be(-400m, "300 expense - 700 refund");
        trends[1].Saved.Should().Be(2400m);
        result.Value.AverageMonthlyExpenses.Should().Be(200m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_PeriodComparison_NetsRefundsInPreviousPeriod()
    {
        var userId = await SeedUserAsync();

        // October (previous): expenses 1000 - refund 200 = 800
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 1), 2000m, "Oct Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 15), 1000m, "Oct Rent", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 20), 200m, "Oct Refund", TransactionType.Refund);

        // November (current): expenses 1000 - refund 600 = 400
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 2000m, "Nov Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 15), 1000m, "Nov Rent", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 20), 600m, "Nov Refund", TransactionType.Refund);

        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalExpenses.Should().Be(400m);
        var comp = result.Value.Comparison!;
        comp.PreviousIncome.Should().Be(2000m);
        comp.PreviousExpenses.Should().Be(800m);
        comp.PreviousNetSaved.Should().Be(1200m);
        comp.ExpensesDeltaPercent.Should().Be(-50.0m);
    }

    #endregion

    #region Transaction groups

    private async Task<Guid> SeedTransactionGroupAsync(
        string userId,
        string name,
        params (DateOnly Date, decimal Amount, string Description, TransactionType Type, Guid? CategoryId)[] members)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var group = new TransactionGroup { UserId = userId, Name = name };
        ctx.TransactionGroups.Add(group);
        foreach (var m in members)
        {
            ctx.Transactions.Add(new Transaction
            {
                UserId = userId,
                Date = m.Date,
                Amount = m.Amount,
                Description = m.Description,
                Type = m.Type,
                CategoryId = m.CategoryId,
                TransactionGroup = group
            });
        }
        await ctx.SaveChangesAsync();
        return group.Id;
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_TransactionGroupsView_CountsGroupOnceInGroupDateMonthWithEffectiveCategory()
    {
        // Arrange: a May trip whose payback arrives in June.
        var userId = await SeedUserAsync();
        var travel = await SeedCategoryAsync(userId, "Travel");
        var food = await SeedCategoryAsync(userId, "Food");
        var groupId = await SeedTransactionGroupAsync(userId, "Barcelona",
            (new DateOnly(2026, 5, 1), 120m, "Tapas", TransactionType.Expense, food.Id),
            (new DateOnly(2026, 5, 2), 400m, "Hotel", TransactionType.Expense, travel.Id),
            (new DateOnly(2026, 6, 3), 60m, "Payback", TransactionType.Refund, null));

        // Act
        var may = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));
        var june = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30));

        // Assert
        may.IsSuccess.Should().BeTrue();
        may.Value!.ViewMode.Should().Be(DashboardViewMode.TransactionGroups);
        may.Value.TotalExpenses.Should().Be(460m);
        may.Value.CategoryBreakdown.Should().ContainSingle().Which.CategoryName.Should().Be("Travel");
        may.Value.TransactionGroupsBeyondPeriodCount.Should().Be(1);
        var entry = may.Value.RecentTransactions.Should().ContainSingle().Subject;
        entry.Id.Should().Be(groupId);
        entry.IsTransactionGroupRow.Should().BeTrue();
        entry.TransactionGroupItemCount.Should().Be(3);
        entry.Description.Should().Be("Barcelona");

        june.Value!.TotalExpenses.Should().Be(0m, "the June payback is already counted in the May group");
        june.Value.TotalRefunds.Should().Be(0m);
        june.Value.TransactionGroupsBeyondPeriodCount.Should().Be(1);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_ItemsView_CountsEachMemberOnItsOwnDate()
    {
        var userId = await SeedUserAsync();
        var travel = await SeedCategoryAsync(userId, "Travel");
        var food = await SeedCategoryAsync(userId, "Food");
        await SeedTransactionGroupAsync(userId, "Barcelona",
            (new DateOnly(2026, 5, 1), 120m, "Tapas", TransactionType.Expense, food.Id),
            (new DateOnly(2026, 5, 2), 400m, "Hotel", TransactionType.Expense, travel.Id),
            (new DateOnly(2026, 6, 3), 60m, "Payback", TransactionType.Refund, travel.Id));

        var may = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31), DashboardViewMode.Items);
        var june = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), DashboardViewMode.Items);

        may.Value!.ViewMode.Should().Be(DashboardViewMode.Items);
        may.Value.TotalExpenses.Should().Be(520m);
        may.Value.CategoryBreakdown.Should().HaveCount(2);
        may.Value.RecentTransactions.Should().HaveCount(2)
            .And.OnlyContain(t => t.TransactionGroupName == "Barcelona" && !t.IsTransactionGroupRow);
        june.Value!.TotalExpenses.Should().Be(-60m);
        june.Value.TotalRefunds.Should().Be(60m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_ItemsView_GroupStraddlingPeriod_CountsOnlyInPeriodMembersAndReportsHint()
    {
        var userId = await SeedUserAsync();
        await SeedTransactionGroupAsync(userId, "Renovation",
            (new DateOnly(2026, 4, 28), 300m, "Paint", TransactionType.Expense, null),
            (new DateOnly(2026, 5, 10), 200m, "Tiles", TransactionType.Expense, null));
        await SeedTransactionGroupAsync(userId, "Dinner",
            (new DateOnly(2026, 5, 15), 90m, "Restaurant", TransactionType.Expense, null),
            (new DateOnly(2026, 5, 16), 30m, "Payback", TransactionType.Refund, null));

        var may = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31), DashboardViewMode.Items);

        may.Value!.TotalExpenses.Should().Be(260m, "only the May members count in the Items view: 200 + 90 - 30");
        may.Value.TransactionGroupsBeyondPeriodCount.Should().Be(1, "only Renovation has a member outside May");
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_TransactionGroupWithNegativeNet_CountsAsRefund()
    {
        // A group that got more back than it cost (e.g. a deposit returned with interest).
        var userId = await SeedUserAsync();
        await SeedTransactionGroupAsync(userId, "Deposit",
            (new DateOnly(2026, 5, 1), 100m, "Deposit paid", TransactionType.Expense, null),
            (new DateOnly(2026, 5, 20), 150m, "Deposit back", TransactionType.Refund, null));

        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));

        result.Value!.TotalExpenses.Should().Be(-50m);
        result.Value.TotalRefunds.Should().Be(150m, "the refunds total sums the real refund transactions behind the entries");
        result.Value.LargestExpenses.Should().BeEmpty();
        result.Value.TransactionGroupsBeyondPeriodCount.Should().Be(0);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_BothViews_AgreeOverAllTime()
    {
        var userId = await SeedUserAsync();
        await SeedTransactionAsync(userId, new DateOnly(2026, 4, 1), 2000m, "Salary", TransactionType.Income);
        await SeedTransactionAsync(userId, new DateOnly(2026, 4, 5), 80m, "Groceries", TransactionType.Expense);
        await SeedTransactionGroupAsync(userId, "Barcelona",
            (new DateOnly(2026, 5, 2), 400m, "Hotel", TransactionType.Expense, null),
            (new DateOnly(2026, 6, 3), 60m, "Payback", TransactionType.Refund, null));

        var groups = await _sut.GetDashboardSummaryAsync(userId);
        var items = await _sut.GetDashboardSummaryAsync(userId, viewMode: DashboardViewMode.Items);

        groups.Value!.TotalExpenses.Should().Be(420m);
        items.Value!.TotalExpenses.Should().Be(groups.Value.TotalExpenses);
        items.Value.TotalIncome.Should().Be(groups.Value.TotalIncome);
    }

    #endregion

    #region Essential vs. discretionary

    [Fact]
    public async Task GetDashboardSummaryAsync_NothingMarkedEssential_AllSpendingIsDiscretionary()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var food = await SeedCategoryAsync(userId, "Food");
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 3), 120m, "Colruyt", TransactionType.Expense, food.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 4), 30m, "Unknown", TransactionType.Expense);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 5), 2000m, "Salary", TransactionType.Income);

        // Act
        var result = await _sut.GetDashboardSummaryAsync(userId);

        // Assert
        result.Value!.EssentialExpenses.Should().Be(0m);
        result.Value.DiscretionaryExpenses.Should().Be(result.Value.TotalExpenses).And.Be(150m);
        result.Value.CategoryBreakdown.Should().OnlyContain(c => c.NecessityBadge == NecessityBadge.None);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_SplitsEssentialAndDiscretionaryWithOverrideRefundAndUncategorized()
    {
        // Arrange: Housing (Essential) with Rent (inherit) and Furniture (Discretionary override); Food (Discretionary).
        var userId = await SeedUserAsync();
        var housing = await SeedCategoryAsync(userId, "Housing", necessity: SpendingNecessity.Essential);
        var rent = await SeedCategoryAsync(userId, "Rent", housing.Id);
        var furniture = await SeedCategoryAsync(userId, "Furniture", housing.Id, necessity: SpendingNecessity.Discretionary);
        var food = await SeedCategoryAsync(userId, "Food", necessity: SpendingNecessity.Discretionary);

        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 800m, "Rent", TransactionType.Expense, housing.Id, rent.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 2), 50m, "Rent correction", TransactionType.Refund, housing.Id, rent.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 3), 300m, "Sofa", TransactionType.Expense, housing.Id, furniture.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 4), 40m, "Housing misc", TransactionType.Expense, housing.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 5), 200m, "Restaurant", TransactionType.Expense, food.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 6), 30m, "Unknown", TransactionType.Expense);

        // Act
        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        // Assert
        var summary = result.Value!;
        summary.TotalExpenses.Should().Be(1320m);
        summary.EssentialExpenses.Should().Be(790m, "rent 800 - refund 50 + 40 without subcategory");
        summary.DiscretionaryExpenses.Should().Be(530m, "sofa 300 + restaurant 200 + uncategorized 30");
        (summary.EssentialExpenses + summary.DiscretionaryExpenses).Should().Be(summary.TotalExpenses);

        var housingRow = summary.CategoryBreakdown.Single(c => c.CategoryName == "Housing");
        housingRow.NecessityBadge.Should().Be(NecessityBadge.Mixed);
        housingRow.EssentialAmount.Should().Be(790m);
        housingRow.DiscretionaryAmount.Should().Be(300m);
        housingRow.Subcategories.Single(s => s.SubcategoryName == "Rent").EffectiveNecessity.Should().Be(SpendingNecessity.Essential);
        housingRow.Subcategories.Single(s => s.SubcategoryName == "Furniture").EffectiveNecessity.Should().Be(SpendingNecessity.Discretionary);
        housingRow.Subcategories.Single(s => s.SubcategoryName == "General").EffectiveNecessity.Should().Be(SpendingNecessity.Essential,
            "the row without subcategory uses its main category's value");

        summary.CategoryBreakdown.Single(c => c.CategoryName == "Food").NecessityBadge.Should().Be(NecessityBadge.None);
        summary.CategoryBreakdown.Single(c => c.CategoryName == "Uncategorized").NecessityBadge.Should().Be(NecessityBadge.None);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_AllEssentialCategory_GetsEssentialBadge()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var energy = await SeedCategoryAsync(userId, "Energy", necessity: SpendingNecessity.Essential);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 10), 95m, "Engie", TransactionType.Expense, energy.Id);

        // Act
        var result = await _sut.GetDashboardSummaryAsync(userId);

        // Assert
        var row = result.Value!.CategoryBreakdown.Should().ContainSingle().Subject;
        row.NecessityBadge.Should().Be(NecessityBadge.Essential);
        row.EssentialAmount.Should().Be(95m);
        row.DiscretionaryAmount.Should().Be(0m);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_MonthlyTrends_SplitPerMonth()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var housing = await SeedCategoryAsync(userId, "Housing", necessity: SpendingNecessity.Essential);
        var food = await SeedCategoryAsync(userId, "Food", necessity: SpendingNecessity.Discretionary);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 1), 800m, "Rent Oct", TransactionType.Expense, housing.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 10, 15), 150m, "Food Oct", TransactionType.Expense, food.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 1), 800m, "Rent Nov", TransactionType.Expense, housing.Id);
        await SeedTransactionAsync(userId, new DateOnly(2026, 11, 20), 20m, "Food refund", TransactionType.Refund, food.Id);

        // Act
        var result = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30));

        // Assert
        var trends = result.Value!.MonthlyTrends;
        trends.Should().HaveCount(2);
        trends[0].EssentialExpenses.Should().Be(800m);
        trends[0].DiscretionaryExpenses.Should().Be(150m);
        trends[1].EssentialExpenses.Should().Be(800m);
        trends[1].DiscretionaryExpenses.Should().Be(-20m, "a refund-only part may be negative");
        trends.Should().OnlyContain(t => t.EssentialExpenses + t.DiscretionaryExpenses == t.Expenses);
    }

    [Fact]
    public async Task GetDashboardSummaryAsync_TransactionGroupsView_UsesGroupsEffectiveCategory()
    {
        // Arrange: a move whose largest member is essential (Housing) and a small discretionary one (Food).
        var userId = await SeedUserAsync();
        var housing = await SeedCategoryAsync(userId, "Housing", necessity: SpendingNecessity.Essential);
        var food = await SeedCategoryAsync(userId, "Food", necessity: SpendingNecessity.Discretionary);
        await SeedTransactionGroupAsync(userId, "Move",
            (new DateOnly(2026, 5, 1), 500m, "Deposit", TransactionType.Expense, housing.Id),
            (new DateOnly(2026, 5, 2), 20m, "Pizza", TransactionType.Expense, food.Id));

        // Act
        var groups = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));
        var items = await _sut.GetDashboardSummaryAsync(userId, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31), DashboardViewMode.Items);

        // Assert
        groups.Value!.CategoryBreakdown.Should().ContainSingle().Which.CategoryName.Should().Be("Housing");
        groups.Value.EssentialExpenses.Should().Be(520m, "the group counts as one entry in its effective category");
        groups.Value.DiscretionaryExpenses.Should().Be(0m);
        items.Value!.EssentialExpenses.Should().Be(500m);
        items.Value.DiscretionaryExpenses.Should().Be(20m);
    }

    #endregion
}
