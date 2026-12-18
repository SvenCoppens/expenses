using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Dashboard;
using Expenses.Services.Insights;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class InsightsServiceTests : IDisposable
{
    // "Today" is 18 December 2026: the last completed month is November 2026.
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly November2026 = new(2026, 11, 1);

    private readonly SqliteTestDbFixture _fixture = new();
    private readonly InsightsService _sut;

    public InsightsServiceTests()
    {
        _sut = new InsightsService(_fixture.Factory, new FixedTimeProvider(Now), NullLogger<InsightsService>.Instance);
    }

    public void Dispose() => _fixture.Dispose();

    #region Seeding

    private async Task<string> SeedUserAsync(string id = "user-1")
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var email = $"{id}@example.com";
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
        SpendingNecessity? necessity = null)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var category = new Category { UserId = userId, Name = name, ParentCategoryId = parentId, Necessity = necessity };
        ctx.Categories.Add(category);
        await ctx.SaveChangesAsync();
        return category;
    }

    private async Task SeedAsync(
        string userId,
        params (DateOnly Date, decimal Amount, TransactionType Type, Guid? CategoryId, Guid? SubcategoryId)[] transactions)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        foreach (var t in transactions)
        {
            ctx.Transactions.Add(new Transaction
            {
                UserId = userId,
                Date = t.Date,
                Amount = t.Amount,
                Description = "Seeded",
                Type = t.Type,
                CategoryId = t.CategoryId,
                SubcategoryId = t.SubcategoryId
            });
        }

        await ctx.SaveChangesAsync();
    }

    private Task SeedExpenseAsync(string userId, DateOnly date, decimal amount, Guid? categoryId, Guid? subcategoryId = null) =>
        SeedAsync(userId, (date, amount, TransactionType.Expense, categoryId, subcategoryId));

    /// <summary>An income transaction long ago, so the user's history covers every month the tests look at.</summary>
    private Task SeedLongHistoryAsync(string userId) =>
        SeedAsync(userId, (new DateOnly(2023, 1, 5), 2500m, TransactionType.Income, null, null));

    private async Task SeedTransactionGroupAsync(
        string userId,
        string name,
        params (DateOnly Date, decimal Amount, TransactionType Type, Guid? CategoryId)[] members)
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
                Description = m.Type.ToString(),
                Type = m.Type,
                CategoryId = m.CategoryId,
                TransactionGroup = group
            });
        }

        await ctx.SaveChangesAsync();
    }

    private static CategoryTrendRowDto RowNamed(CategoryTrendsDto trends, string name) =>
        trends.Rows.Should().ContainSingle(r => r.Name == name).Subject;

    #endregion

    #region Validation

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GetCategoryTrendsAsync_EmptyUserId_ReturnsInvalidUser(string userId)
    {
        // Act
        var result = await _sut.GetCategoryTrendsAsync(userId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_USER_ID");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(36)]
    public async Task GetCategoryTrendsAsync_UnsupportedMonthCount_ReturnsInvalidMonthCount(int monthCount)
    {
        // Act
        var result = await _sut.GetCategoryTrendsAsync("user-1", monthCount: monthCount);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_MONTH_COUNT");
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_FutureMonth_ReturnsInvalidMonth()
    {
        // Act
        var result = await _sut.GetCategoryTrendsAsync("user-1", new DateOnly(2027, 1, 1));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_MONTH");
    }

    #endregion

    #region Months

    [Fact]
    public async Task GetCategoryTrendsAsync_NoMonthGiven_SelectsLastCompletedMonthAndEndsTheTableThere()
    {
        // Arrange
        var userId = await SeedUserAsync();

        // Act
        var result = await _sut.GetCategoryTrendsAsync(userId, monthCount: 6);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var trends = result.Value!;
        trends.SelectedMonth.Should().Be(November2026);
        trends.CurrentMonth.Should().Be(new DateOnly(2026, 12, 1));
        trends.SelectedMonthInProgress.Should().BeFalse();
        trends.Months.Should().HaveCount(6);
        trends.Months[0].Should().Match<TrendMonthDto>(m => m.Year == 2026 && m.Month == 6);
        trends.Months[^1].Should().Match<TrendMonthDto>(m => m.Year == 2026 && m.Month == 11 && !m.InProgress);
        trends.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_CurrentMonthSelected_FlagsItInProgressAndDoesNotShadeIt()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var food = await SeedCategoryAsync(userId, "Food");
        for (var month = 6; month <= 11; month++)
        {
            await SeedExpenseAsync(userId, new DateOnly(2026, month, 10), 100m, food.Id);
        }

        await SeedExpenseAsync(userId, new DateOnly(2026, 12, 2), 20m, food.Id);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId, new DateOnly(2026, 12, 1))).Value!;

        // Assert
        trends.SelectedMonthInProgress.Should().BeTrue();
        trends.Months[^1].InProgress.Should().BeTrue();
        var row = RowNamed(trends, "Food");
        row.Baseline.Should().Be(100m);
        row.SelectedAmount.Should().Be(20m);
        row.Cells[^1].ShadeLevel.Should().BeNull("an unfinished month is not compared with a full month's baseline");
        row.Cells[^2].ShadeLevel.Should().Be(0);
    }

    #endregion

    #region Baseline

    [Fact]
    public async Task GetCategoryTrendsAsync_BaselineIsMedianOfPreviousSixMonths_EvenCount()
    {
        // Arrange: one big September barely moves the median.
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var restaurant = await SeedCategoryAsync(userId, "Restaurant");
        decimal[] mayToNovember = [100m, 120m, 110m, 130m, 500m, 90m, 280m];
        for (var i = 0; i < mayToNovember.Length; i++)
        {
            await SeedExpenseAsync(userId, new DateOnly(2026, 5 + i, 12), mayToNovember[i], restaurant.Id);
        }

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        var row = RowNamed(trends, "Restaurant");
        row.Baseline.Should().Be(115m, "the median of 90, 100, 110, 120, 130, 500 is the mean of 110 and 120");
        row.SelectedAmount.Should().Be(280m);
        row.DeltaAmount.Should().Be(165m);
        row.DeltaPercent.Should().Be(143.5m);
        row.Cells.Should().HaveCount(12);
        row.Cells.Single(c => c.Month == 7).ShadeLevel.Should().Be(0, "110 is within 15% of 115");
        row.Cells.Single(c => c.Month == 10).ShadeLevel.Should().Be(-1, "90 is 22% below 115");
        row.Cells.Single(c => c.Month == 11).ShadeLevel.Should().Be(3);
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_HistoryStartsInsideTheWindow_UsesOnlyMonthsWithHistory_OddCount()
    {
        // Arrange: the user's first transaction is in June 2026, so the baseline uses June to October (5 months).
        var userId = await SeedUserAsync();
        var groceries = await SeedCategoryAsync(userId, "Groceries");
        decimal[] juneToNovember = [100m, 200m, 300m, 400m, 1000m, 300m];
        for (var i = 0; i < juneToNovember.Length; i++)
        {
            await SeedExpenseAsync(userId, new DateOnly(2026, 6 + i, 3), juneToNovember[i], groceries.Id);
        }

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        var row = RowNamed(trends, "Groceries");
        row.Baseline.Should().Be(300m);
        row.DeltaAmount.Should().Be(0m);
        row.SameMonthLastYear.Should().BeNull("November 2025 is before the user's first transaction");
        row.PreviousYearToDate.Should().BeNull();
        row.Previous12Months.Should().BeNull();
        trends.Months.Where(m => m.Month < 6 || m.Year == 2025).Should().OnlyContain(m => !m.HasHistory);
        row.Cells.Single(c => c.Year == 2026 && c.Month == 5).ShadeLevel.Should().BeNull();
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_FewerThanThreeMonthsWithSpending_HasNoBaseline()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var travel = await SeedCategoryAsync(userId, "Travel");
        await SeedExpenseAsync(userId, new DateOnly(2026, 9, 1), 800m, travel.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 10, 1), 200m, travel.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 1), 50m, travel.Id);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        var row = RowNamed(trends, "Travel");
        row.Baseline.Should().BeNull();
        row.DeltaAmount.Should().BeNull();
        row.DeltaPercent.Should().BeNull();
        row.Cells.Should().OnlyContain(c => c.ShadeLevel == null);
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_MonthsWithoutSpendingCountAsZeroInTheMedian()
    {
        // Arrange: spending in 3 of the 6 baseline months (60, 60, 60) and nothing in the other 3.
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var gifts = await SeedCategoryAsync(userId, "Gifts");
        await SeedExpenseAsync(userId, new DateOnly(2026, 5, 1), 60m, gifts.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 7, 1), 60m, gifts.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 9, 1), 60m, gifts.Id);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        RowNamed(trends, "Gifts").Baseline.Should().Be(30m, "the median of 0, 0, 0, 60, 60, 60 is 30");
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_DefaultOrder_IsLargestIncreaseFirstAndRowsWithoutBaselineLast()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var small = await SeedCategoryAsync(userId, "Small increase");
        var big = await SeedCategoryAsync(userId, "Big increase");
        var none = await SeedCategoryAsync(userId, "No baseline");
        for (var month = 5; month <= 10; month++)
        {
            await SeedExpenseAsync(userId, new DateOnly(2026, month, 1), 100m, small.Id);
            await SeedExpenseAsync(userId, new DateOnly(2026, month, 1), 100m, big.Id);
        }

        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 1), 120m, small.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 1), 400m, big.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 1), 999m, none.Id);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        trends.Rows.Select(r => r.Name).Should().Equal("Big increase", "Small increase", "No baseline");
    }

    #endregion

    #region Comparisons

    [Fact]
    public async Task GetCategoryTrendsAsync_ComparesWithSameMonthLastYear_YearToDate_AndPrevious12Months()
    {
        // Arrange: 50 a month from January 2025 to November 2026, except 75 in November 2025.
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var utilities = await SeedCategoryAsync(userId, "Utilities");
        for (var date = new DateOnly(2025, 1, 15); date <= new DateOnly(2026, 11, 15); date = date.AddMonths(1))
        {
            await SeedExpenseAsync(userId, date, date == new DateOnly(2025, 11, 15) ? 75m : 50m, utilities.Id);
        }

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        var row = RowNamed(trends, "Utilities");
        row.SameMonthLastYear.Should().Be(75m);
        row.YearToDate.Should().Be(550m);
        row.PreviousYearToDate.Should().Be(575m);
        row.YearToDateDeltaPercent.Should().Be(-4.3m);
        row.Last12Months.Should().Be(600m);
        row.Previous12Months.Should().Be(575m, "December 2024 had no spending, then 10 x 50 and 75");
        row.Last12MonthsDeltaPercent.Should().Be(4.3m);
    }

    #endregion

    #region Rows

    [Fact]
    public async Task GetCategoryTrendsAsync_BuildsUncategorizedRowAndSubcategoryRows()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var food = await SeedCategoryAsync(userId, "Food");
        var restaurants = await SeedCategoryAsync(userId, "Restaurants", food.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 3), 80m, food.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 4), 45m, food.Id, restaurants.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 5), 30m, null);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        var foodRow = RowNamed(trends, "Food");
        foodRow.Kind.Should().Be(TrendRowKind.Category);
        foodRow.SelectedAmount.Should().Be(125m);
        foodRow.Subcategories.Should().HaveCount(2);
        foodRow.Subcategories.Should().ContainSingle(s => s.SubcategoryId == restaurants.Id && s.Name == "Restaurants" && s.SelectedAmount == 45m);
        foodRow.Subcategories.Should().ContainSingle(s => s.SubcategoryId == null && s.Name == "General" && s.SelectedAmount == 80m);

        var uncategorized = RowNamed(trends, "Uncategorized");
        uncategorized.Kind.Should().Be(TrendRowKind.Uncategorized);
        uncategorized.CategoryId.Should().BeNull();
        uncategorized.SelectedAmount.Should().Be(30m);
        uncategorized.Subcategories.Should().BeEmpty();

        trends.Total.SelectedAmount.Should().Be(155m);
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_RefundsExceedingExpenses_ClampCategoryButNotTotal()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var shopping = await SeedCategoryAsync(userId, "Shopping");
        var food = await SeedCategoryAsync(userId, "Food");
        await SeedAsync(userId,
            (new DateOnly(2026, 11, 2), 40m, TransactionType.Expense, shopping.Id, null),
            (new DateOnly(2026, 11, 9), 100m, TransactionType.Refund, shopping.Id, null),
            (new DateOnly(2026, 11, 10), 200m, TransactionType.Expense, food.Id, null));

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        var row = RowNamed(trends, "Shopping");
        row.SelectedAmount.Should().Be(0m);
        row.Cells[^1].Amount.Should().Be(0m);
        row.Cells[^1].RefundSurplus.Should().Be(60m);
        trends.Total.SelectedAmount.Should().Be(140m, "the total is net, like the dashboard's total expenses");
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_SplitsEssentialAndDiscretionarySubtotals()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var housing = await SeedCategoryAsync(userId, "Housing", necessity: SpendingNecessity.Essential);
        var fun = await SeedCategoryAsync(userId, "Fun", necessity: SpendingNecessity.Discretionary);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 1), 900m, housing.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 2), 120m, fun.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 3), 30m, null);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId)).Value!;

        // Assert
        trends.Essential.SelectedAmount.Should().Be(900m);
        trends.Discretionary.SelectedAmount.Should().Be(150m, "uncategorized spending is discretionary");
        trends.Total.SelectedAmount.Should().Be(1050m);
    }

    [Fact]
    public async Task GetCategoryTrendsAsync_IgnoresOtherUsersAndMonthsAfterTheSelectedOne()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var otherUser = await SeedUserAsync("user-2");
        var food = await SeedCategoryAsync(userId, "Food");
        var otherFood = await SeedCategoryAsync(otherUser, "Other food");
        await SeedExpenseAsync(userId, new DateOnly(2026, 10, 3), 70m, food.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 12, 3), 500m, food.Id);
        await SeedExpenseAsync(otherUser, new DateOnly(2026, 10, 3), 999m, otherFood.Id);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId, new DateOnly(2026, 10, 1))).Value!;

        // Assert
        trends.Rows.Should().ContainSingle().Which.SelectedAmount.Should().Be(70m);
        trends.Total.Last12Months.Should().Be(70m);
    }

    #endregion

    #region Same numbers as the dashboard

    [Theory]
    [InlineData(DashboardViewMode.TransactionGroups)]
    [InlineData(DashboardViewMode.Items)]
    public async Task GetCategoryTrendsAsync_SelectedMonth_MatchesDashboardForTheSameMonth(DashboardViewMode viewMode)
    {
        // Arrange: a November trip group whose payback arrives in December, plus ordinary spending and a refund.
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var travel = await SeedCategoryAsync(userId, "Travel");
        var food = await SeedCategoryAsync(userId, "Food");
        var restaurants = await SeedCategoryAsync(userId, "Restaurants", food.Id);
        await SeedTransactionGroupAsync(userId, "Trip",
            (new DateOnly(2026, 11, 3), 400m, TransactionType.Expense, travel.Id),
            (new DateOnly(2026, 11, 5), 100m, TransactionType.Expense, food.Id),
            (new DateOnly(2026, 12, 2), 50m, TransactionType.Refund, null));
        await SeedAsync(userId,
            (new DateOnly(2026, 11, 8), 60m, TransactionType.Expense, food.Id, restaurants.Id),
            (new DateOnly(2026, 11, 9), 10m, TransactionType.Refund, food.Id, null),
            (new DateOnly(2026, 11, 12), 25m, TransactionType.Expense, null, null));

        var dashboard = new DashboardService(_fixture.Factory, NullLogger<DashboardService>.Instance);

        // Act
        var trends = (await _sut.GetCategoryTrendsAsync(userId, November2026, viewMode: viewMode)).Value!;
        var summary = (await dashboard.GetDashboardSummaryAsync(
            userId, November2026, new DateOnly(2026, 11, 30), viewMode)).Value!;

        // Assert
        trends.ViewMode.Should().Be(viewMode);
        trends.Total.SelectedAmount.Should().Be(summary.TotalExpenses);
        trends.Essential.SelectedAmount.Should().Be(summary.EssentialExpenses);
        trends.Discretionary.SelectedAmount.Should().Be(summary.DiscretionaryExpenses);
        foreach (var category in summary.CategoryBreakdown)
        {
            var row = trends.Rows.Should().ContainSingle(r => r.CategoryId == category.CategoryId && r.Name == category.CategoryName).Subject;
            row.SelectedAmount.Should().Be(category.TotalAmount, $"{category.CategoryName} should match the dashboard");
        }

        trends.Rows.Should().HaveCount(summary.CategoryBreakdown.Count);
    }

    #endregion

    #region Helpers

    [Theory]
    [InlineData(new[] { 5.0 }, 5.0)]
    [InlineData(new[] { 3.0, 1.0, 2.0 }, 2.0)]
    [InlineData(new[] { 4.0, 1.0, 3.0, 2.0 }, 2.5)]
    [InlineData(new[] { 10.0, 10.01 }, 10.01)]
    public void Median_ReturnsMiddleValueOrMeanOfTheTwoMiddleValues(double[] values, double expected)
    {
        // Act
        var median = InsightsService.Median(values.Select(v => (decimal)v));

        // Assert
        median.Should().Be((decimal)expected);
    }

    [Theory]
    [InlineData(100, 100, 0)]
    [InlineData(115, 100, 0)]
    [InlineData(116, 100, 1)]
    [InlineData(135, 100, 1)]
    [InlineData(170, 100, 2)]
    [InlineData(200, 100, 3)]
    [InlineData(80, 100, -1)]
    [InlineData(40, 100, -2)]
    [InlineData(0, 100, -3)]
    [InlineData(50, 0, 3)]
    [InlineData(0, 0, 0)]
    public void ShadeLevel_GrowsWithTheDifferenceFromTheBaseline(int amount, int baseline, int expected)
    {
        // Act
        var level = InsightsService.ShadeLevel(amount, baseline);

        // Assert
        level.Should().Be(expected);
    }

    [Fact]
    public void ShadeLevel_WithoutBaseline_IsNull()
    {
        // Act & Assert
        InsightsService.ShadeLevel(100m, null).Should().BeNull();
    }

    #endregion
}
