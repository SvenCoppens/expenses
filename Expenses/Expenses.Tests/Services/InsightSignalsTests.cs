using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Insights;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

/// <summary><see cref="InsightsService.GetSignalsAsync"/>: the Outliers tab and the Home "This month" card.</summary>
public sealed class InsightSignalsTests : IDisposable
{
    // "Today" is 18 December 2026: November 2026 is the last completed month, December is in progress.
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly November2026 = new(2026, 11, 1);

    private readonly SqliteTestDbFixture _fixture = new();
    private readonly InsightsService _sut;

    public InsightSignalsTests()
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
        // An income long ago, so the user's history covers every month the tests look at.
        ctx.Transactions.Add(new Transaction
        {
            UserId = id,
            Date = new DateOnly(2023, 1, 5),
            Amount = 2500m,
            Description = "Salary",
            Type = TransactionType.Income
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Category> SeedCategoryAsync(string userId, string name, Guid? parentId = null)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var category = new Category { UserId = userId, Name = name, ParentCategoryId = parentId };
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
                Description = $"Seeded {t.Amount}",
                Type = t.Type,
                CategoryId = t.CategoryId,
                SubcategoryId = t.SubcategoryId
            });
        }

        await ctx.SaveChangesAsync();
    }

    /// <summary>One expense of <paramref name="amount"/> in each of May-October 2026 (the baseline months of November).</summary>
    private Task SeedBaselineAsync(string userId, decimal amount, Guid? categoryId, Guid? subcategoryId = null) =>
        SeedAsync(userId, Enumerable.Range(5, 6)
            .Select(month => (new DateOnly(2026, month, 10), amount, TransactionType.Expense, categoryId, subcategoryId))
            .ToArray());

    private Task SeedExpensesAsync(string userId, Guid? categoryId, Guid? subcategoryId, DateOnly date, params decimal[] amounts) =>
        SeedAsync(userId, amounts.Select(a => (date, a, TransactionType.Expense, categoryId, subcategoryId)).ToArray());

    private Task SeedExpenseAsync(string userId, DateOnly date, decimal amount, Guid? categoryId, Guid? subcategoryId = null) =>
        SeedAsync(userId, (date, amount, TransactionType.Expense, categoryId, subcategoryId));

    private async Task<InsightSignalsDto> GetNovemberAsync(string userId, DashboardViewMode viewMode = DashboardViewMode.TransactionGroups)
    {
        var result = await _sut.GetSignalsAsync(userId, November2026, viewMode);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage ?? string.Empty);
        return result.Value!;
    }

    #endregion

    #region Validation and months

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GetSignalsAsync_EmptyUserId_ReturnsInvalidUser(string userId)
    {
        // Act
        var result = await _sut.GetSignalsAsync(userId);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_USER_ID");
    }

    [Fact]
    public async Task GetSignalsAsync_FutureMonth_ReturnsInvalidMonth()
    {
        // Act
        var result = await _sut.GetSignalsAsync("user-1", new DateOnly(2027, 1, 1));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_MONTH");
    }

    [Fact]
    public async Task GetSignalsAsync_NoMonthGiven_EvaluatesTheCurrentMonthSoFar()
    {
        // Arrange
        var userId = await SeedUserAsync();

        // Act
        var result = await _sut.GetSignalsAsync(userId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Month.Should().Be(new DateOnly(2026, 12, 1));
        result.Value.CurrentMonth.Should().Be(new DateOnly(2026, 12, 1));
        result.Value.MonthInProgress.Should().BeTrue();
        result.Value.IsEmpty.Should().BeTrue();
    }

    #endregion

    #region Category spikes and drops

    [Theory]
    [InlineData(150, true)]   // +50%, +€50
    [InlineData(135, false)]  // +35%: below the ratio
    public async Task GetSignalsAsync_CategoryAboveBaseline_SpikesOnlyAboveTheRatio(decimal november, bool expectSpike)
    {
        // Arrange
        var userId = await SeedUserAsync();
        var restaurant = await SeedCategoryAsync(userId, "Restaurant");
        await SeedBaselineAsync(userId, 100m, restaurant.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 12), november, restaurant.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        if (expectSpike)
        {
            var spike = signals.Spikes.Should().ContainSingle().Subject;
            spike.CategoryId.Should().Be(restaurant.Id);
            spike.CategoryName.Should().Be("Restaurant");
            spike.Amount.Should().Be(november);
            spike.Baseline.Should().Be(100m);
            spike.DeltaAmount.Should().Be(november - 100m);
            spike.DeltaPercent.Should().Be(50m);
            spike.Impact.Should().Be(50m);
        }
        else
        {
            signals.Spikes.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task GetSignalsAsync_SmallCategoryDoubling_IsNoSpikeBelowTheMinimumAmount()
    {
        // Arrange: €20 → €40 is +100%, but only €20 more.
        var userId = await SeedUserAsync();
        var coffee = await SeedCategoryAsync(userId, "Coffee");
        await SeedBaselineAsync(userId, 20m, coffee.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 12), 40m, coffee.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        signals.Spikes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_FewerThanThreeBaselineMonths_GivesNoCategorySignal()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var travel = await SeedCategoryAsync(userId, "Travel");
        await SeedExpenseAsync(userId, new DateOnly(2026, 9, 10), 100m, travel.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 10, 10), 100m, travel.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 10), 900m, travel.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        signals.Spikes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_RefundsReduceTheMonth_NoSpike()
    {
        // Arrange: €200 spent, €80 back = €120, +20%.
        var userId = await SeedUserAsync();
        var clothes = await SeedCategoryAsync(userId, "Clothes");
        await SeedBaselineAsync(userId, 100m, clothes.Id);
        await SeedAsync(
            userId,
            (new DateOnly(2026, 11, 5), 200m, TransactionType.Expense, clothes.Id, null),
            (new DateOnly(2026, 11, 20), 80m, TransactionType.Refund, clothes.Id, null));

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        signals.Spikes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_CompletedMonthFarBelowBaseline_IsADrop()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var clothes = await SeedCategoryAsync(userId, "Clothes");
        await SeedBaselineAsync(userId, 100m, clothes.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 12), 30m, clothes.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var drop = signals.Drops.Should().ContainSingle().Subject;
        drop.Kind.Should().Be(InsightSignalKind.CategoryDrop);
        drop.Amount.Should().Be(30m);
        drop.DeltaAmount.Should().Be(-70m);
        drop.Impact.Should().Be(70m);
        signals.Spikes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_CurrentMonth_NeverHasDrops()
    {
        // Arrange: nothing spent in December yet, against a €100 baseline (June-November).
        var userId = await SeedUserAsync();
        var clothes = await SeedCategoryAsync(userId, "Clothes");
        await SeedAsync(userId, Enumerable.Range(6, 6)
            .Select(month => (new DateOnly(2026, month, 10), 100m, TransactionType.Expense, (Guid?)clothes.Id, (Guid?)null))
            .ToArray());

        // Act
        var result = await _sut.GetSignalsAsync(userId);

        // Assert
        result.Value!.MonthInProgress.Should().BeTrue();
        result.Value.Drops.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_FlaggedMainCategory_HidesItsSubcategories()
    {
        // Arrange: Restaurant and its subcategory Bistro both spike.
        var userId = await SeedUserAsync();
        var restaurant = await SeedCategoryAsync(userId, "Restaurant");
        var bistro = await SeedCategoryAsync(userId, "Bistro", restaurant.Id);
        await SeedBaselineAsync(userId, 100m, restaurant.Id, bistro.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 12), 300m, restaurant.Id, bistro.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var spike = signals.Spikes.Should().ContainSingle().Subject;
        spike.SubcategoryId.Should().BeNull();
        spike.DisplayName.Should().Be("Restaurant");
    }

    [Fact]
    public async Task GetSignalsAsync_UnflaggedMainCategory_ShowsSubcategorySpikeAndDrop()
    {
        // Arrange: Bistro +€60 and Cafe -€60 cancel out in Restaurant.
        var userId = await SeedUserAsync();
        var restaurant = await SeedCategoryAsync(userId, "Restaurant");
        var bistro = await SeedCategoryAsync(userId, "Bistro", restaurant.Id);
        var cafe = await SeedCategoryAsync(userId, "Cafe", restaurant.Id);
        await SeedBaselineAsync(userId, 100m, restaurant.Id, bistro.Id);
        await SeedBaselineAsync(userId, 100m, restaurant.Id, cafe.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 12), 160m, restaurant.Id, bistro.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 13), 40m, restaurant.Id, cafe.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var spike = signals.Spikes.Should().ContainSingle().Subject;
        spike.SubcategoryId.Should().Be(bistro.Id);
        spike.DisplayName.Should().Be("Restaurant › Bistro");
        var drop = signals.Drops.Should().ContainSingle().Subject;
        drop.SubcategoryId.Should().Be(cafe.Id);
    }

    [Fact]
    public async Task GetSignalsAsync_UncategorizedSpending_CanSpike()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedBaselineAsync(userId, 50m, null);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 12), 200m, null);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var spike = signals.Spikes.Should().ContainSingle().Subject;
        spike.CategoryId.Should().BeNull();
        spike.CategoryName.Should().Be("Uncategorized");
    }

    #endregion

    #region Unusual transactions

    [Fact]
    public async Task GetSignalsAsync_ExpenseFarAboveItsSubcategory_IsUnusual()
    {
        // Arrange: 6 earlier gadgets of €30-€40 (90th percentile €40, so unusual above €60).
        var userId = await SeedUserAsync();
        var electronics = await SeedCategoryAsync(userId, "Electronics");
        var gadgets = await SeedCategoryAsync(userId, "Gadgets", electronics.Id);
        await SeedExpensesAsync(userId, electronics.Id, gadgets.Id, new DateOnly(2026, 3, 3), 30m, 32m, 34m, 36m, 38m, 40m);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 20), 420m, electronics.Id, gadgets.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 21), 55m, electronics.Id, gadgets.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var unusual = signals.UnusualTransactions.Should().ContainSingle().Subject;
        unusual.Amount.Should().Be(420m);
        unusual.Date.Should().Be(new DateOnly(2026, 11, 20));
        unusual.CategoryName.Should().Be("Electronics");
        unusual.SubcategoryName.Should().Be("Gadgets");
        unusual.CategoryDisplayName.Should().Be("Electronics › Gadgets");
        unusual.ComparedWithSubcategory.Should().BeTrue();
        unusual.ComparedCount.Should().Be(6);
        unusual.UsualAmount.Should().Be(35m);
        unusual.ThresholdAmount.Should().Be(60m);
        unusual.Impact.Should().Be(385m);
    }

    [Fact]
    public async Task GetSignalsAsync_SubcategoryWithLittleHistory_ComparesWithTheMainCategory()
    {
        // Arrange: 2 earlier gadgets, 3 other electronics: 5 in the main category.
        var userId = await SeedUserAsync();
        var electronics = await SeedCategoryAsync(userId, "Electronics");
        var gadgets = await SeedCategoryAsync(userId, "Gadgets", electronics.Id);
        await SeedExpensesAsync(userId, electronics.Id, gadgets.Id, new DateOnly(2026, 4, 3), 30m, 30m);
        await SeedExpensesAsync(userId, electronics.Id, null, new DateOnly(2026, 5, 3), 30m, 30m, 30m);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 20), 420m, electronics.Id, gadgets.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var unusual = signals.UnusualTransactions.Should().ContainSingle().Subject;
        unusual.ComparedWithSubcategory.Should().BeFalse();
        unusual.ComparedCount.Should().Be(5);
    }

    [Fact]
    public async Task GetSignalsAsync_TooLittleHistory_IsNotEvaluated()
    {
        // Arrange: only 4 earlier expenses in the whole category.
        var userId = await SeedUserAsync();
        var electronics = await SeedCategoryAsync(userId, "Electronics");
        await SeedExpensesAsync(userId, electronics.Id, null, new DateOnly(2026, 4, 3), 30m, 30m, 30m, 30m);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 20), 420m, electronics.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        signals.UnusualTransactions.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_SmallExpense_IsNeverUnusual()
    {
        // Arrange: €45 is 9 × the usual €5, but below €50.
        var userId = await SeedUserAsync();
        var snacks = await SeedCategoryAsync(userId, "Snacks");
        await SeedExpensesAsync(userId, snacks.Id, null, new DateOnly(2026, 6, 3), 5m, 5m, 5m, 5m, 5m);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 20), 45m, snacks.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        signals.UnusualTransactions.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_ComparisonSet_IsTheTwelveMonthsBefore()
    {
        // Arrange: big purchases in October 2025 (13 months before) don't count; small ones in 2026 do.
        var userId = await SeedUserAsync();
        var electronics = await SeedCategoryAsync(userId, "Electronics");
        await SeedExpensesAsync(userId, electronics.Id, null, new DateOnly(2025, 10, 15), 500m, 500m, 500m, 500m, 500m);
        await SeedExpensesAsync(userId, electronics.Id, null, new DateOnly(2026, 2, 3), 20m, 20m, 20m, 20m, 20m);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 20), 420m, electronics.Id);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var unusual = signals.UnusualTransactions.Should().ContainSingle().Subject;
        unusual.ComparedCount.Should().Be(5);
        unusual.UsualAmount.Should().Be(20m);
    }

    [Fact]
    public async Task GetSignalsAsync_UncategorizedExpense_IsComparedWithUncategorized()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedExpensesAsync(userId, null, null, new DateOnly(2026, 7, 3), 10m, 12m, 14m, 16m, 18m);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 20), 300m, null);

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        var unusual = signals.UnusualTransactions.Should().ContainSingle().Subject;
        unusual.CategoryId.Should().BeNull();
        unusual.CategoryName.Should().Be("Uncategorized");
        unusual.UsualAmount.Should().Be(14m);
    }

    [Fact]
    public async Task GetSignalsAsync_Refunds_AreNeverUnusualTransactions()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var electronics = await SeedCategoryAsync(userId, "Electronics");
        await SeedExpensesAsync(userId, electronics.Id, null, new DateOnly(2026, 4, 3), 30m, 30m, 30m, 30m, 30m);
        await SeedAsync(userId, (new DateOnly(2026, 11, 20), 420m, TransactionType.Refund, electronics.Id, null));

        // Act
        var signals = await GetNovemberAsync(userId);

        // Assert
        signals.UnusualTransactions.Should().BeEmpty();
    }

    #endregion

    #region Ranking

    [Fact]
    public async Task TopByImpact_MixesSignalKindsByEuroImpact()
    {
        // Arrange: Restaurant spike +€100, unusual €420 purchase (impact €385), Clothes drop -€70.
        var userId = await SeedUserAsync();
        var restaurant = await SeedCategoryAsync(userId, "Restaurant");
        var clothes = await SeedCategoryAsync(userId, "Clothes");
        var electronics = await SeedCategoryAsync(userId, "Electronics");
        await SeedBaselineAsync(userId, 100m, restaurant.Id);
        await SeedBaselineAsync(userId, 100m, clothes.Id);
        await SeedBaselineAsync(userId, 35m, electronics.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 3), 200m, restaurant.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 4), 30m, clothes.Id);
        await SeedExpenseAsync(userId, new DateOnly(2026, 11, 5), 420m, electronics.Id);

        // Act
        var signals = await GetNovemberAsync(userId);
        var top = signals.TopByImpact(2);

        // Assert: Electronics' month also spikes (+€385); the purchase and that spike outrank the rest. The €200
        // restaurant bill is also unusual (usually €100, threshold €150): 2 spikes, 1 drop, 2 unusual purchases.
        top.Should().HaveCount(2);
        top.Should().OnlyContain(s => s.Impact == 385m);
        top.Should().ContainSingle(s => s.Kind == InsightSignalKind.UnusualTransaction);
        var all = signals.TopByImpact(10);
        all.Should().HaveCount(5);
        all.Select(s => s.Impact).Should().BeInDescendingOrder();
    }

    [Fact]
    public void Percentile_UsesNearestRank()
    {
        // Assert
        InsightsService.Percentile([30m, 32m, 34m, 36m, 38m, 40m], 0.9m).Should().Be(40m);
        InsightsService.Percentile([10m, 20m, 30m, 40m, 50m, 60m, 70m, 80m, 90m, 100m], 0.9m).Should().Be(90m);
        InsightsService.Percentile([], 0.9m).Should().Be(0m);
    }

    #endregion
}
