using Expenses.Data;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Insights;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

/// <summary>Recurring payments and the payee signals (price increases, new merchants) of <see cref="InsightsService"/>.</summary>
public sealed class InsightsServiceRecurringTests : IDisposable
{
    // "Today" is 18 December 2026.
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly November2026 = new(2026, 11, 1);

    private readonly SqliteTestDbFixture _fixture = new();
    private readonly InsightsService _sut;

    public InsightsServiceRecurringTests()
    {
        _sut = new InsightsService(_fixture.Factory, new FixedTimeProvider(Now), NullLogger<InsightsService>.Instance);
    }

    public void Dispose() => _fixture.Dispose();

    #region Seeding

    private async Task<string> SeedUserAsync()
    {
        var id = "recurring-" + Guid.NewGuid();
        await using var ctx = await _fixture.CreateContextAsync();
        ctx.Users.Add(new ApplicationUser { Id = id, UserName = id, Email = $"{id}@test.local" });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Category> SeedCategoryAsync(string userId, string name, SpendingNecessity necessity)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var category = new Category { UserId = userId, Name = name, Necessity = necessity };
        ctx.Categories.Add(category);
        await ctx.SaveChangesAsync();
        return category;
    }

    private async Task<CategoryRule> SeedRuleAsync(string userId, string name, string pattern, Guid categoryId, int priority = 1)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        var rule = new CategoryRule
        {
            UserId = userId,
            Name = name,
            Priority = priority,
            Conditions = TestRules.Include(pattern),
            CategoryId = categoryId
        };
        ctx.CategoryRules.Add(rule);
        await ctx.SaveChangesAsync();
        return rule;
    }

    private async Task SeedAsync(
        string userId,
        params (DateOnly Date, decimal Amount, string Description, TransactionType Type, Guid? CategoryId)[] transactions)
    {
        await using var ctx = await _fixture.CreateContextAsync();
        foreach (var t in transactions)
        {
            ctx.Transactions.Add(new Transaction
            {
                UserId = userId,
                Date = t.Date,
                Amount = t.Amount,
                Description = t.Description,
                Type = t.Type,
                CategoryId = t.CategoryId
            });
        }

        await ctx.SaveChangesAsync();
    }

    /// <summary>One expense a month on the 3rd, from <paramref name="first"/> on.</summary>
    private Task SeedMonthlyAsync(string userId, DateOnly first, int count, decimal amount, string description, Guid? categoryId) =>
        SeedAsync(userId, Enumerable.Range(0, count)
            .Select(i => (first.AddMonths(i), amount, description, TransactionType.Expense, categoryId))
            .ToArray());

    /// <summary>An income transaction long ago, so the user's history covers the new-merchant lookback.</summary>
    private Task SeedLongHistoryAsync(string userId) =>
        SeedAsync(userId, (new DateOnly(2023, 1, 5), 2500m, "Salary", TransactionType.Income, (Guid?)null));

    #endregion

    #region Recurring payments

    [Fact]
    public async Task GetRecurringPaymentsAsync_EmptyUserId_ReturnsInvalidUserId()
    {
        // Act
        var result = await _sut.GetRecurringPaymentsAsync(" ");

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_USER_ID");
    }

    [Fact]
    public async Task GetRecurringPaymentsAsync_PaymentsOfOneRule_AreOnePayeeWhateverTheirText()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var fun = await SeedCategoryAsync(userId, "Entertainment", SpendingNecessity.Discretionary);
        var netflix = await SeedRuleAsync(userId, "Netflix", "NETFLIX", fun.Id);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 3), 3, 13.99m, "NETFLIX.COM 866-579", fun.Id);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 10, 3), 3, 13.99m, "Bcmc Netflix Amsterdam", fun.Id);
        // Monthly too, but no rule matches it: no payee.
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 10), 6, 40m, "GYM LOCAL", null);

        // Act
        var result = await _sut.GetRecurringPaymentsAsync(userId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var payment = result.Value!.Payments.Should().ContainSingle().Subject;
        payment.RuleId.Should().Be(netflix.Id);
        payment.Name.Should().Be("Netflix");
        payment.Cadence.Should().Be(RecurringCadence.Monthly);
        payment.TypicalAmount.Should().Be(13.99m);
        payment.YearlyCost.Should().Be(167.88m);
        payment.CategoryId.Should().Be(fun.Id);
        payment.CategoryDisplayName.Should().Be("Entertainment");
        payment.Necessity.Should().Be(SpendingNecessity.Discretionary);
        payment.State.Should().Be(RecurringPaymentState.Active);
        payment.Status.Should().BeNull();
        payment.Items.Should().HaveCount(6);
        payment.Items[0].Date.Should().Be(new DateOnly(2026, 12, 3), "items are newest first");
    }

    [Fact]
    public async Task GetRecurringPaymentsAsync_IncomeAndRefunds_AreNotPayments()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var work = await SeedCategoryAsync(userId, "Work", SpendingNecessity.Essential);
        await SeedRuleAsync(userId, "Employer", "ACME", work.Id);
        await SeedAsync(userId, Enumerable.Range(0, 6)
            .Select(i => (new DateOnly(2026, 6, 25).AddMonths(i), 3000m, "ACME SALARY", TransactionType.Income, (Guid?)work.Id))
            .Concat(Enumerable.Range(0, 3)
                .Select(i => (new DateOnly(2026, 9, 1).AddMonths(i), 20m, "ACME REFUND", TransactionType.Refund, (Guid?)work.Id)))
            .ToArray());

        // Act
        var result = await _sut.GetRecurringPaymentsAsync(userId);

        // Assert
        result.Value!.Payments.Should().BeEmpty();
    }

    [Fact]
    public async Task GetRecurringPaymentsAsync_UnenrichedPayPal_IsLeftOutAndCounted()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var fun = await SeedCategoryAsync(userId, "Entertainment", SpendingNecessity.Discretionary);
        await SeedRuleAsync(userId, "PayPal", "PAYPAL", fun.Id, priority: 2);
        var spotify = await SeedRuleAsync(userId, "Spotify", "SPOTIFY", fun.Id, priority: 1);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 3), 5, 25m, "PAYPAL EUROPE S.A.R.L. 1043", fun.Id);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 8), 5, 10.99m, "PayPal - Spotify AB", fun.Id);

        // Act
        var result = await _sut.GetRecurringPaymentsAsync(userId);

        // Assert
        result.Value!.UnenrichedPayPalCount.Should().Be(5);
        result.Value.Payments.Should().ContainSingle().Which.RuleId.Should().Be(spotify.Id);
    }

    [Fact]
    public async Task GetRecurringPaymentsAsync_Totals_SplitEssentialAndDiscretionaryAndLeaveOutIgnoredAndStopped()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var fun = await SeedCategoryAsync(userId, "Entertainment", SpendingNecessity.Discretionary);
        var home = await SeedCategoryAsync(userId, "Housing", SpendingNecessity.Essential);
        await SeedRuleAsync(userId, "Netflix", "NETFLIX", fun.Id);
        await SeedRuleAsync(userId, "Fire insurance", "AXA", home.Id);
        var gym = await SeedRuleAsync(userId, "Gym", "BASIC FIT", fun.Id);
        var magazine = await SeedRuleAsync(userId, "Magazine", "KNACK", fun.Id);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 3), 6, 15m, "NETFLIX", fun.Id);        // 180/year
        await SeedAsync(userId, Enumerable.Range(0, 4)
            .Select(i => (new DateOnly(2026, 3, 10).AddMonths(i * 3), 120m, "AXA BELGIUM", TransactionType.Expense, (Guid?)home.Id))
            .ToArray());                                                                              // 480/year
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 5), 6, 30m, "BASIC FIT", fun.Id);      // ignored
        await SeedMonthlyAsync(userId, new DateOnly(2026, 3, 5), 5, 8m, "KNACK", fun.Id);           // stopped in July
        (await _sut.SetRecurringPaymentStatusAsync(userId, gym.Id, RecurringPaymentStatus.Ignored)).IsSuccess.Should().BeTrue();

        // Act
        var result = await _sut.GetRecurringPaymentsAsync(userId);

        // Assert
        var data = result.Value!;
        data.Payments.Should().HaveCount(4, "ignored and stopped payments are still listed");
        data.Payments.Single(p => p.RuleId == gym.Id).Status.Should().Be(RecurringPaymentStatus.Ignored);
        data.Payments.Single(p => p.RuleId == magazine.Id).State.Should().Be(RecurringPaymentState.PossiblyStopped);
        data.Counted.Should().HaveCount(2);
        data.YearlyCost.Should().Be(660m);
        data.EssentialYearlyCost.Should().Be(480m);
        data.DiscretionaryYearlyCost.Should().Be(180m);
        data.Payments[0].Name.Should().Be("Fire insurance", "highest yearly cost first");
    }

    [Fact]
    public async Task SetRecurringPaymentStatusAsync_PerUser_AndNullRemovesTheVerdict()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var otherUserId = await SeedUserAsync();
        var fun = await SeedCategoryAsync(userId, "Entertainment", SpendingNecessity.Discretionary);
        var netflix = await SeedRuleAsync(userId, "Netflix", "NETFLIX", fun.Id);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 7, 3), 6, 15m, "NETFLIX", fun.Id);

        // Act
        var confirmed = await _sut.SetRecurringPaymentStatusAsync(userId, netflix.Id, RecurringPaymentStatus.Confirmed);
        var afterConfirm = await _sut.GetRecurringPaymentsAsync(userId);
        var otherUser = await _sut.SetRecurringPaymentStatusAsync(otherUserId, netflix.Id, RecurringPaymentStatus.Ignored);
        var cleared = await _sut.SetRecurringPaymentStatusAsync(userId, netflix.Id, null);
        var afterClear = await _sut.GetRecurringPaymentsAsync(userId);

        // Assert
        confirmed.IsSuccess.Should().BeTrue();
        afterConfirm.Value!.Payments.Single().Status.Should().Be(RecurringPaymentStatus.Confirmed);
        otherUser.ErrorCode.Should().Be("RULE_NOT_FOUND");
        cleared.IsSuccess.Should().BeTrue();
        afterClear.Value!.Payments.Single().Status.Should().BeNull();
        await using var ctx = await _fixture.CreateContextAsync();
        (await ctx.RecurringPaymentPreferences.CountAsync(p => p.CategoryRuleId == netflix.Id)).Should().Be(0);
    }

    [Fact]
    public async Task SetRecurringPaymentStatusAsync_DeletingTheRule_DeletesTheVerdict()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var fun = await SeedCategoryAsync(userId, "Entertainment", SpendingNecessity.Discretionary);
        var netflix = await SeedRuleAsync(userId, "Netflix", "NETFLIX", fun.Id);
        await _sut.SetRecurringPaymentStatusAsync(userId, netflix.Id, RecurringPaymentStatus.Ignored);

        // Act
        await using (var ctx = await _fixture.CreateContextAsync())
        {
            ctx.CategoryRules.Remove(await ctx.CategoryRules.SingleAsync(r => r.Id == netflix.Id));
            await ctx.SaveChangesAsync();
        }

        // Assert
        await using var check = await _fixture.CreateContextAsync();
        (await check.RecurringPaymentPreferences.CountAsync(p => p.UserId == userId)).Should().Be(0);
    }

    #endregion

    #region Payee signals

    [Fact]
    public async Task GetSignalsAsync_PriceIncreaseInTheMonth_IsASignalUnlessIgnored()
    {
        // Arrange
        var userId = await SeedUserAsync();
        var fun = await SeedCategoryAsync(userId, "Entertainment", SpendingNecessity.Discretionary);
        var netflix = await SeedRuleAsync(userId, "Netflix", "NETFLIX", fun.Id);
        await SeedMonthlyAsync(userId, new DateOnly(2026, 6, 3), 5, 13.99m, "NETFLIX", fun.Id);
        await SeedAsync(userId, (new DateOnly(2026, 11, 3), 15.99m, "NETFLIX", TransactionType.Expense, fun.Id));

        // Act
        var november = await _sut.GetSignalsAsync(userId, November2026);
        var october = await _sut.GetSignalsAsync(userId, new DateOnly(2026, 10, 1));
        await _sut.SetRecurringPaymentStatusAsync(userId, netflix.Id, RecurringPaymentStatus.Ignored);
        var ignored = await _sut.GetSignalsAsync(userId, November2026);

        // Assert
        var increase = november.Value!.PriceIncreases.Should().ContainSingle().Subject;
        increase.RuleId.Should().Be(netflix.Id);
        increase.Name.Should().Be("Netflix");
        increase.PreviousAmount.Should().Be(13.99m);
        increase.LatestAmount.Should().Be(15.99m);
        increase.YearlyImpact.Should().Be(24m);
        increase.Impact.Should().Be(24m);
        october.Value!.PriceIncreases.Should().BeEmpty();
        ignored.Value!.PriceIncreases.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSignalsAsync_PayeeNotPaidInTheYearBefore_IsANewMerchant()
    {
        // Arrange
        var userId = await SeedUserAsync();
        await SeedLongHistoryAsync(userId);
        var shopping = await SeedCategoryAsync(userId, "Shopping", SpendingNecessity.Discretionary);
        var coolblue = await SeedRuleAsync(userId, "Coolblue", "COOLBLUE", shopping.Id);
        await SeedRuleAsync(userId, "Ikea", "IKEA", shopping.Id);
        await SeedRuleAsync(userId, "Kiosk", "KIOSK", shopping.Id);
        await SeedAsync(
            userId,
            (new DateOnly(2026, 11, 12), 129m, "COOLBLUE BV", TransactionType.Expense, shopping.Id),
            (new DateOnly(2026, 3, 2), 80m, "IKEA GENT", TransactionType.Expense, shopping.Id),       // seen this year
            (new DateOnly(2026, 11, 20), 210m, "IKEA GENT", TransactionType.Expense, shopping.Id),
            (new DateOnly(2026, 11, 8), 12m, "KIOSK", TransactionType.Expense, shopping.Id));          // below €20

        // Act
        var result = await _sut.GetSignalsAsync(userId, November2026);

        // Assert
        var merchant = result.Value!.NewMerchants.Should().ContainSingle().Subject;
        merchant.RuleId.Should().Be(coolblue.Id);
        merchant.Amount.Should().Be(129m);
        merchant.Description.Should().Be("COOLBLUE BV");
        merchant.CategoryDisplayName.Should().Be("Shopping");
        result.Value.TopByImpact(3).Should().Contain(merchant);
    }

    [Fact]
    public async Task GetSignalsAsync_HistoryShorterThanTheLookback_HasNoNewMerchants()
    {
        // Arrange: the user's data starts in June 2026.
        var userId = await SeedUserAsync();
        var shopping = await SeedCategoryAsync(userId, "Shopping", SpendingNecessity.Discretionary);
        await SeedRuleAsync(userId, "Coolblue", "COOLBLUE", shopping.Id);
        await SeedAsync(
            userId,
            (new DateOnly(2026, 6, 1), 10m, "Something", TransactionType.Expense, (Guid?)null),
            (new DateOnly(2026, 11, 12), 129m, "COOLBLUE BV", TransactionType.Expense, shopping.Id));

        // Act
        var result = await _sut.GetSignalsAsync(userId, November2026);

        // Assert
        result.Value!.NewMerchants.Should().BeEmpty();
    }

    #endregion
}
