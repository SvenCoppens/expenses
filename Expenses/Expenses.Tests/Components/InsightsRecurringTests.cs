using Bunit;
using Expenses.Common;
using Expenses.Components.Insights;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

/// <summary>The Insights "Recurring payments" tab and the payee signals on the Outliers tab and Home card.</summary>
public sealed class InsightsRecurringTests : BunitTestContext
{
    private static readonly Guid NetflixRuleId = Guid.NewGuid();
    private static readonly Guid InsuranceRuleId = Guid.NewGuid();
    private static readonly Guid GymRuleId = Guid.NewGuid();
    private static readonly Guid FunId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 18);
    private static readonly DateOnly December = new(2026, 12, 1);

    private static RecurringPaymentDto Payment(
        Guid ruleId,
        string name,
        decimal amount,
        RecurringCadence cadence = RecurringCadence.Monthly,
        SpendingNecessity necessity = SpendingNecessity.Discretionary,
        RecurringPaymentState state = RecurringPaymentState.Active,
        RecurringPaymentStatus? status = null,
        RecurringPriceChangeDto? priceChange = null)
    {
        var perYear = cadence switch { RecurringCadence.Monthly => 12, RecurringCadence.Quarterly => 4, _ => 1 };
        return new RecurringPaymentDto(
            ruleId, name, FunId, null, "Entertainment", "#6f42c1", necessity, cadence, amount, amount * perYear,
            new DateOnly(2026, 12, 3), new DateOnly(2027, 1, 3), state, status, priceChange,
            [new RecurringPaymentItemDto(Guid.NewGuid(), new DateOnly(2026, 12, 3), amount, $"{name.ToUpperInvariant()} 123")]);
    }

    private static RecurringPaymentsDto Data(int unenrichedPayPal = 0) => new(
        Today,
        Today.AddMonths(-18),
        [
            Payment(InsuranceRuleId, "Fire insurance", 120m, RecurringCadence.Quarterly, SpendingNecessity.Essential),
            Payment(GymRuleId, "Gym", 30m, status: RecurringPaymentStatus.Ignored),
            Payment(NetflixRuleId, "Netflix", 15.99m,
                priceChange: new RecurringPriceChangeDto(13.99m, 15.99m, new DateOnly(2026, 12, 3), 24m))
        ],
        unenrichedPayPal);

    private void SetupRecurring(RecurringPaymentsDto data) =>
        MockInsightsService
            .GetRecurringPaymentsAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<RecurringPaymentsDto>.Success(data));

    private IRenderedComponent<Insights> RenderRecurringTab()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("insights?tab=recurring");
        return RenderComponent<Insights>();
    }

    #region Recurring payments tab

    [Fact]
    public void RecurringTab_RendersTotalsRowsAndPriceChange_HidingIgnored()
    {
        // Arrange
        SetupRecurring(Data());

        // Act
        var cut = RenderRecurringTab();

        // Assert
        cut.Find("[data-testid='insights-tab-recurring']").ClassList.Should().Contain("active");
        cut.Find("[data-testid='recurring-total']").TextContent.Should().Contain("€672").And.Contain("2 active");
        cut.Find("[data-testid='recurring-essential']").TextContent.Should().Contain("€480");
        cut.Find("[data-testid='recurring-discretionary']").TextContent.Should().Contain("€192");

        var rows = cut.FindAll("[data-testid^='recurring-row-']");
        rows.Should().HaveCount(2, "ignored payments are hidden by default");
        rows[0].TextContent.Should().Contain("Fire insurance").And.Contain("quarterly").And.Contain("€480");
        rows[1].TextContent.Should().Contain("Netflix").And.Contain("€15.99");
        cut.Find($"[data-testid='recurring-price-change-{NetflixRuleId}']").TextContent
            .Should().Contain("€13.99").And.Contain("€15.99").And.Contain("+€24/year");
        cut.FindAll("[data-testid='recurring-paypal-hint']").Should().BeEmpty();
    }

    [Fact]
    public void RecurringTab_IgnoredFilter_ShowsOnlyIgnored()
    {
        // Arrange
        SetupRecurring(Data());
        var cut = RenderRecurringTab();

        // Act
        cut.Find("[data-testid='recurring-filter']").Change("Ignored");

        // Assert
        cut.FindAll("[data-testid^='recurring-row-']").Should().ContainSingle()
            .Which.TextContent.Should().Contain("Gym").And.Contain("Ignored");
    }

    [Fact]
    public void RecurringTab_SortByName_OrdersAlphabetically()
    {
        // Arrange
        SetupRecurring(Data());
        var cut = RenderRecurringTab();

        // Act
        cut.Find("[data-testid='recurring-sort']").Change("Name");

        // Assert
        var rows = cut.FindAll("[data-testid^='recurring-row-']");
        rows[0].TextContent.Should().Contain("Fire insurance");
        rows[1].TextContent.Should().Contain("Netflix");
    }

    [Fact]
    public void RecurringTab_Ignore_CallsTheServiceAndHidesTheRow()
    {
        // Arrange
        SetupRecurring(Data());
        MockInsightsService
            .SetRecurringPaymentStatusAsync(DefaultUserId, NetflixRuleId, RecurringPaymentStatus.Ignored, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var cut = RenderRecurringTab();

        // Act
        cut.Find($"[data-testid='recurring-ignore-{NetflixRuleId}']").Click();

        // Assert
        MockInsightsService.Received(1).SetRecurringPaymentStatusAsync(
            DefaultUserId, NetflixRuleId, RecurringPaymentStatus.Ignored, Arg.Any<CancellationToken>());
        cut.FindAll($"[data-testid='recurring-row-{NetflixRuleId}']").Should().BeEmpty();
        cut.Find("[data-testid='recurring-total']").TextContent.Should().Contain("€480");
    }

    [Fact]
    public void RecurringTab_ConfirmThenUndo_UpdatesTheBadge()
    {
        // Arrange
        SetupRecurring(Data());
        MockInsightsService
            .SetRecurringPaymentStatusAsync(DefaultUserId, InsuranceRuleId, Arg.Any<RecurringPaymentStatus?>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var cut = RenderRecurringTab();

        // Act
        cut.Find($"[data-testid='recurring-confirm-{InsuranceRuleId}']").Click();
        var confirmedText = cut.Find($"[data-testid='recurring-row-{InsuranceRuleId}']").TextContent;
        cut.Find($"[data-testid='recurring-undo-{InsuranceRuleId}']").Click();

        // Assert
        confirmedText.Should().Contain("Confirmed");
        cut.Find($"[data-testid='recurring-row-{InsuranceRuleId}']").TextContent.Should().NotContain("Confirmed");
        MockInsightsService.Received(1).SetRecurringPaymentStatusAsync(
            DefaultUserId, InsuranceRuleId, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void RecurringTab_SaveFailure_ShowsErrorAndKeepsTheRow()
    {
        // Arrange
        SetupRecurring(Data());
        MockInsightsService
            .SetRecurringPaymentStatusAsync(DefaultUserId, NetflixRuleId, Arg.Any<RecurringPaymentStatus?>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure("The rule of this payment no longer exists.", "RULE_NOT_FOUND"));
        var cut = RenderRecurringTab();

        // Act
        cut.Find($"[data-testid='recurring-ignore-{NetflixRuleId}']").Click();

        // Assert
        cut.Find("[data-testid='recurring-error']").TextContent.Should().Contain("no longer exists");
        cut.FindAll($"[data-testid='recurring-row-{NetflixRuleId}']").Should().ContainSingle();
    }

    [Fact]
    public void RecurringTab_ClickingAName_ShowsItsPayments()
    {
        // Arrange
        SetupRecurring(Data());
        var cut = RenderRecurringTab();

        // Act
        cut.Find($"[data-testid='recurring-toggle-{NetflixRuleId}']").Click();

        // Assert
        var items = cut.Find($"[data-testid='recurring-items-{NetflixRuleId}']");
        items.TextContent.Should().Contain("NETFLIX 123").And.Contain("2026-12-03");
        items.QuerySelector("a")!.GetAttribute("href").Should()
            .Be("transactions?startDate=2026-12-03&endDate=2026-12-03&type=Expense");
    }

    [Fact]
    public void RecurringTab_UnenrichedPayPal_ShowsHint()
    {
        // Arrange
        SetupRecurring(Data(unenrichedPayPal: 4));

        // Act
        var cut = RenderRecurringTab();

        // Assert
        cut.Find("[data-testid='recurring-paypal-hint']").TextContent.Should().Contain("4 PayPal payments");
    }

    [Fact]
    public void RecurringTab_NothingFound_ExplainsHowPayeesAreRecognised()
    {
        // Arrange
        SetupRecurring(new RecurringPaymentsDto(Today, Today.AddMonths(-18), [], 0));

        // Act
        var cut = RenderRecurringTab();

        // Assert
        cut.Find("[data-testid='recurring-empty']").TextContent.Should().Contain("category rule");
    }

    [Fact]
    public void RecurringTab_ServiceFailure_ShowsError()
    {
        // Arrange
        MockInsightsService
            .GetRecurringPaymentsAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<RecurringPaymentsDto>.Failure("Boom", "DATABASE_ERROR"));

        // Act
        var cut = RenderRecurringTab();

        // Assert
        cut.Find("[data-testid='recurring-error']").TextContent.Should().Contain("Boom");
    }

    #endregion

    #region Payee signals

    private static readonly PriceIncreaseSignalDto NetflixIncrease =
        new(NetflixRuleId, "Netflix", RecurringCadence.Monthly, new DateOnly(2026, 12, 3), 13.99m, 15.99m, 24m, "#6f42c1");

    private static readonly NewMerchantSignalDto CoolblueNew =
        new(Guid.NewGuid(), "Coolblue", Guid.NewGuid(), new DateOnly(2026, 12, 12), "COOLBLUE BV", 129m, FunId, null,
            "Entertainment", "#6f42c1");

    private void SetupPayeeSignals() =>
        MockInsightsService
            .GetSignalsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<InsightSignalsDto>.Success(new InsightSignalsDto(
                December, December, true, DashboardViewMode.TransactionGroups, [], [], [], [NetflixIncrease], [CoolblueNew])));

    [Fact]
    public void OutliersTab_ShowsPriceIncreasesAndNewPayees()
    {
        // Arrange
        SetupPayeeSignals();
        Services.GetRequiredService<NavigationManager>().NavigateTo("insights?tab=outliers");

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        var increase = cut.Find($"[data-testid='outlier-price-increase-{NetflixRuleId}']");
        increase.TextContent.Should().Contain("Netflix").And.Contain("€13.99").And.Contain("€15.99").And.Contain("+€24/year");
        increase.QuerySelector("a")!.GetAttribute("href").Should().Be("insights?tab=recurring");

        var merchant = cut.Find($"[data-testid='outlier-new-merchant-{CoolblueNew.RuleId}']");
        merchant.TextContent.Should().Contain("Coolblue").And.Contain("€129.00").And.Contain("COOLBLUE BV");
        merchant.QuerySelector("a")!.GetAttribute("href").Should()
            .Be($"transactions?startDate=2026-12-12&endDate=2026-12-12&categoryId={FunId:D}&type=Expense");
        cut.FindAll("[data-testid='outliers-empty']").Should().BeEmpty();
    }

    [Fact]
    public void ThisMonthCard_ShowsPayeeSignalsByImpact()
    {
        // Arrange
        SetupPayeeSignals();

        // Act
        var cut = RenderComponent<ThisMonthSignalsCard>(p => p.Add(c => c.UserId, DefaultUserId));

        // Assert
        var items = cut.FindAll("[data-testid='this-month-signal']");
        items.Should().HaveCount(2);
        items[0].TextContent.Should().Contain("Coolblue").And.Contain("new payee");
        items[1].TextContent.Should().Contain("Netflix").And.Contain("+€24/year");
    }

    #endregion
}
