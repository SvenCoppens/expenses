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

/// <summary>The Insights "Outliers" tab and the Home "This month" card.</summary>
public sealed class InsightsOutliersTests : BunitTestContext
{
    private static readonly Guid RestaurantId = Guid.NewGuid();
    private static readonly Guid BistroId = Guid.NewGuid();
    private static readonly Guid ClothesId = Guid.NewGuid();
    private static readonly Guid ElectronicsId = Guid.NewGuid();
    private static readonly Guid PurchaseId = Guid.NewGuid();
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateOnly December = new(2026, 12, 1);

    private static CategorySignalDto Spike(string name, Guid? categoryId, decimal amount, decimal baseline, Guid? subcategoryId = null, string? subName = null) =>
        new(InsightSignalKind.CategorySpike, categoryId, subcategoryId, name, subName, "#dc3545", amount, baseline, amount - baseline,
            baseline == 0m ? null : decimal.Round((amount - baseline) / baseline * 100m, 1));

    private static CategorySignalDto Drop(string name, Guid categoryId, decimal amount, decimal baseline) =>
        new(InsightSignalKind.CategoryDrop, categoryId, null, name, null, "#198754", amount, baseline, amount - baseline,
            decimal.Round((amount - baseline) / baseline * 100m, 1));

    private static UnusualTransactionSignalDto Unusual(decimal amount, decimal usual) =>
        new(PurchaseId, new DateOnly(2026, 11, 20), "MEDIAMARKT GENT", amount, ElectronicsId, null, "Electronics", null,
            "#0d6efd", usual, usual * 2m, 8, ComparedWithSubcategory: false);

    private static InsightSignalsDto Signals(
        DateOnly month,
        IReadOnlyList<CategorySignalDto>? spikes = null,
        IReadOnlyList<CategorySignalDto>? drops = null,
        IReadOnlyList<UnusualTransactionSignalDto>? unusual = null,
        IReadOnlyList<PriceIncreaseSignalDto>? priceIncreases = null,
        IReadOnlyList<NewMerchantSignalDto>? newMerchants = null) =>
        new(month, December, month == December, DashboardViewMode.TransactionGroups, spikes ?? [], drops ?? [], unusual ?? [],
            priceIncreases ?? [], newMerchants ?? []);

    private static InsightSignalsDto FullNovember() => Signals(
        November,
        spikes: [Spike("Restaurant", RestaurantId, 280m, 150m), Spike("Restaurant", RestaurantId, 160m, 100m, BistroId, "Bistro")],
        drops: [Drop("Clothes", ClothesId, 20m, 90m)],
        unusual: [Unusual(420m, 35m)]);

    private void SetupSignals(InsightSignalsDto signals) =>
        MockInsightsService
            .GetSignalsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<InsightSignalsDto>.Success(signals));

    private IRenderedComponent<Insights> RenderOutliersTab()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("insights?tab=outliers");
        return RenderComponent<Insights>();
    }

    #region Outliers tab

    [Fact]
    public void Insights_TabQuery_OpensTheOutliersTabForTheCurrentMonth()
    {
        // Arrange
        SetupSignals(Signals(December));

        // Act
        var cut = RenderOutliersTab();

        // Assert
        cut.Find("[data-testid='insights-tab-outliers']").ClassList.Should().Contain("active");
        MockInsightsService.Received(1).GetSignalsAsync(DefaultUserId, null, DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());
        cut.Find("[data-testid='outliers-month']").GetAttribute("value").Should().Be("2026-12");
        cut.Find("[data-testid='outliers-in-progress']").TextContent.Should().Contain("December 2026");
        cut.Find("[data-testid='outliers-empty']").TextContent.Should().Contain("Nothing unusual");
    }

    [Fact]
    public void Insights_ClickingTheOutliersTab_ShowsIt()
    {
        // Arrange
        SetupSignals(Signals(December));
        MockInsightsService
            .GetCategoryTrendsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<int>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryTrendsDto>.Failure("not needed", "TEST"));
        var cut = RenderComponent<Insights>();

        // Act
        cut.Find("[data-testid='insights-tab-outliers']").Click();

        // Assert
        cut.FindAll("[data-testid='outliers-empty']").Should().ContainSingle();
    }

    [Fact]
    public void OutliersTab_RendersEachSignalTypeWithItsLink()
    {
        // Arrange
        SetupSignals(FullNovember());

        // Act
        var cut = RenderOutliersTab();

        // Assert
        var restaurant = cut.Find("[data-testid='outliers-spikes'] [data-testid='outlier-category-Restaurant']");
        restaurant.TextContent.Should().Contain("€280").And.Contain("usually €150").And.Contain("+€130").And.Contain("+87%");
        restaurant.QuerySelector("a")!.GetAttribute("href").Should()
            .Be($"transactions?startDate=2026-11-01&endDate=2026-11-30&categoryId={RestaurantId:D}&type=Expense&type=Refund");

        cut.Find("[data-testid='outlier-category-Restaurant › Bistro'] a").GetAttribute("href").Should()
            .Contain($"categoryId={BistroId:D}");

        var clothes = cut.Find("[data-testid='outliers-drops'] [data-testid='outlier-category-Clothes']");
        clothes.TextContent.Should().Contain("€20").And.Contain("usually €90").And.Contain("-€70");

        var purchase = cut.Find($"[data-testid='outlier-unusual-{PurchaseId}']");
        purchase.TextContent.Should().Contain("MEDIAMARKT GENT").And.Contain("€420.00").And.Contain("usually €35").And.Contain("Electronics");
        purchase.QuerySelector("a")!.GetAttribute("href").Should()
            .Be($"transactions?startDate=2026-11-20&endDate=2026-11-20&categoryId={ElectronicsId:D}&type=Expense");

        cut.FindAll("[data-testid='outliers-in-progress']").Should().BeEmpty();
    }

    [Fact]
    public void OutliersTab_UncategorizedSpike_LinksToUncategorized()
    {
        // Arrange
        SetupSignals(Signals(November, spikes: [Spike("Uncategorized", null, 200m, 50m)]));

        // Act
        var cut = RenderOutliersTab();

        // Assert
        cut.Find("[data-testid='outlier-category-Uncategorized'] a").GetAttribute("href").Should()
            .Contain("uncategorized=true").And.NotContain("categoryId");
    }

    [Fact]
    public void OutliersTab_ChangingMonthAndView_Requeries()
    {
        // Arrange
        SetupSignals(Signals(December));
        var cut = RenderOutliersTab();

        // Act
        cut.Find("[data-testid='outliers-month']").Change("2026-08");
        cut.Find("[data-testid='view-mode-items']").Click();

        // Assert
        MockInsightsService.Received(1).GetSignalsAsync(
            DefaultUserId, new DateOnly(2026, 8, 1), DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());
        MockInsightsService.Received(1).GetSignalsAsync(
            DefaultUserId, December, DashboardViewMode.Items, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void OutliersTab_ServiceFailure_ShowsError()
    {
        // Arrange
        MockInsightsService
            .GetSignalsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<InsightSignalsDto>.Failure("Boom", "DATABASE_ERROR"));

        // Act
        var cut = RenderOutliersTab();

        // Assert
        cut.Find("[data-testid='outliers-error']").TextContent.Should().Contain("Boom");
    }

    #endregion

    #region Home "This month" card

    [Fact]
    public void ThisMonthCard_ShowsTheTopThreeByImpactWithSeeAllLink()
    {
        // Arrange: impacts 385 (purchase), 130 (Restaurant), 70 (Clothes), 60 (Bistro).
        SetupSignals(FullNovember() with { Month = December, MonthInProgress = true });

        // Act
        var cut = RenderComponent<ThisMonthSignalsCard>(p => p.Add(c => c.UserId, DefaultUserId));

        // Assert
        var items = cut.FindAll("[data-testid='this-month-signal']");
        items.Should().HaveCount(3);
        items[0].TextContent.Should().Contain("MEDIAMARKT GENT");
        items[1].TextContent.Should().Contain("Restaurant").And.Contain("€280").And.Contain("usually €150");
        items[2].TextContent.Should().Contain("Clothes");
        cut.Markup.Should().NotContain("Bistro");
        cut.Find("[data-testid='this-month-signals-see-all']").GetAttribute("href").Should().Be("insights?tab=outliers");
        MockInsightsService.Received(1).GetSignalsAsync(DefaultUserId, null, DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ThisMonthCard_WithoutSignals_IsHidden()
    {
        // Arrange
        SetupSignals(Signals(December));

        // Act
        var cut = RenderComponent<ThisMonthSignalsCard>(p => p.Add(c => c.UserId, DefaultUserId));

        // Assert
        cut.FindAll("[data-testid='this-month-signals']").Should().BeEmpty();
    }

    [Fact]
    public void ThisMonthCard_ServiceFailure_IsHidden()
    {
        // Arrange
        MockInsightsService
            .GetSignalsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<InsightSignalsDto>.Failure("Boom", "DATABASE_ERROR"));

        // Act
        var cut = RenderComponent<ThisMonthSignalsCard>(p => p.Add(c => c.UserId, DefaultUserId));

        // Assert
        cut.FindAll("[data-testid='this-month-signals']").Should().BeEmpty();
    }

    [Fact]
    public void ThisMonthCard_FollowsTheViewMode()
    {
        // Arrange
        SetupSignals(Signals(December));
        var cut = RenderComponent<ThisMonthSignalsCard>(p => p.Add(c => c.UserId, DefaultUserId));

        // Act
        cut.SetParametersAndRender(p => p.Add(c => c.ViewMode, DashboardViewMode.Items));

        // Assert
        MockInsightsService.Received(1).GetSignalsAsync(DefaultUserId, null, DashboardViewMode.Items, Arg.Any<CancellationToken>());
    }

    #endregion
}
