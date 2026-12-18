using Bunit;
using Expenses.Common;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

public sealed class InsightsTrendsTests : BunitTestContext
{
    private static readonly Guid RestaurantId = Guid.NewGuid();
    private static readonly Guid BistroId = Guid.NewGuid();
    private static readonly Guid GroceriesId = Guid.NewGuid();
    private static readonly Guid TravelId = Guid.NewGuid();

    private static CategoryTrendRowDto Row(
        TrendRowKind kind,
        string name,
        Guid? categoryId,
        decimal october,
        decimal november,
        decimal? baseline,
        int? octoberShade = null,
        int? novemberShade = null,
        Guid? subcategoryId = null,
        IReadOnlyList<CategoryTrendRowDto>? subcategories = null) =>
        new(
            Kind: kind,
            CategoryId: categoryId,
            SubcategoryId: subcategoryId,
            Name: name,
            ColorCode: "#198754",
            Cells:
            [
                new TrendCellDto(2026, 10, october, 0m, octoberShade),
                new TrendCellDto(2026, 11, november, 0m, novemberShade)
            ],
            SelectedAmount: november,
            Baseline: baseline,
            DeltaAmount: november - baseline,
            DeltaPercent: baseline is { } b && b != 0m ? decimal.Round((november - b) / b * 100m, 1) : null,
            SameMonthLastYear: null,
            YearToDate: october + november,
            PreviousYearToDate: null,
            YearToDateDeltaPercent: null,
            Last12Months: october + november,
            Previous12Months: null,
            Last12MonthsDeltaPercent: null,
            Subcategories: subcategories ?? []);

    private static CategoryTrendsDto CreateTrends(DashboardViewMode viewMode = DashboardViewMode.TransactionGroups) => new(
        SelectedMonth: new DateOnly(2026, 11, 1),
        CurrentMonth: new DateOnly(2026, 12, 1),
        SelectedMonthInProgress: false,
        ViewMode: viewMode,
        Months:
        [
            new TrendMonthDto(2026, 10, "Oct 2026", InProgress: false, HasHistory: true),
            new TrendMonthDto(2026, 11, "Nov 2026", InProgress: false, HasHistory: true)
        ],
        Rows:
        [
            Row(TrendRowKind.Category, "Restaurant", RestaurantId, 90m, 280m, 115m, octoberShade: -1, novemberShade: 3,
                subcategories:
                [
                    Row(TrendRowKind.Subcategory, "Bistro", RestaurantId, 60m, 200m, null, subcategoryId: BistroId),
                    Row(TrendRowKind.Subcategory, "General", RestaurantId, 30m, 80m, null)
                ]),
            Row(TrendRowKind.Category, "Groceries", GroceriesId, 300m, 280m, 300m, octoberShade: 0, novemberShade: 0),
            Row(TrendRowKind.Category, "Travel", TravelId, 0m, 450m, null)
        ],
        Total: Row(TrendRowKind.Total, "Total", null, 390m, 1010m, 700m),
        Essential: Row(TrendRowKind.Essential, "Essential", null, 300m, 280m, 300m),
        Discretionary: Row(TrendRowKind.Discretionary, "Discretionary", null, 90m, 730m, 400m));

    private void SetupTrends(CategoryTrendsDto? trends = null) =>
        MockInsightsService
            .GetCategoryTrendsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<int>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryTrendsDto>.Success(trends ?? CreateTrends()));

    private static IEnumerable<string?> CategoryRowOrder(IRenderedComponent<Insights> cut) =>
        cut.FindAll("[data-testid='trends-table'] tbody tr").Select(tr => tr.GetAttribute("data-testid"));

    [Fact]
    public void Insights_FirstLoad_AsksForTheDefaultMonthAndShowsTheSelectedMonth()
    {
        // Arrange
        SetupTrends();

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        MockInsightsService.Received(1).GetCategoryTrendsAsync(
            DefaultUserId, null, 12, DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());
        cut.Find("[data-testid='trends-month']").GetAttribute("value").Should().Be("2026-11");
        cut.Find("[data-testid='trends-month']").GetAttribute("max").Should().Be("2026-12");
        cut.Find("[data-testid='insights-tab-trends']").ClassList.Should().Contain("active");
    }

    [Fact]
    public void Insights_DefaultSort_IsLargestIncreaseFirst_AndNameSortReorders()
    {
        // Arrange
        SetupTrends();
        var cut = RenderComponent<Insights>();

        // Assert (default)
        CategoryRowOrder(cut).Should().Equal("trend-row-Restaurant", "trend-row-Groceries", "trend-row-Travel");

        // Act
        cut.Find("[data-testid='trends-sort']").Change(nameof(CategoryTrendSort.Name));

        // Assert
        CategoryRowOrder(cut).Should().Equal("trend-row-Groceries", "trend-row-Restaurant", "trend-row-Travel");
    }

    [Fact]
    public void Insights_Cells_AreShadedAgainstTheBaseline()
    {
        // Arrange
        SetupTrends();

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        cut.Find("[data-testid='trend-cell-Restaurant-2026-11']").ClassList.Should().Contain("trend-shade-up-3");
        cut.Find("[data-testid='trend-cell-Restaurant-2026-10']").ClassList.Should().Contain("trend-shade-down-1");
        cut.Find("[data-testid='trend-cell-Groceries-2026-11']").ClassList.Should().Contain("trend-shade-0");
        cut.Find("[data-testid='trend-cell-Travel-2026-11']").ClassList.Should().NotContain(c => c.StartsWith("trend-shade"));
    }

    [Fact]
    public void Insights_RowWithoutBaseline_ShowsDashes()
    {
        // Arrange
        SetupTrends();

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        cut.Find("[data-testid='trend-baseline-Travel']").TextContent.Trim().Should().Be("–");
        cut.Find("[data-testid='trend-delta-Travel']").TextContent.Trim().Should().Be("–");
        cut.Find("[data-testid='trend-baseline-Restaurant']").TextContent.Should().Contain("€115");
        cut.Find("[data-testid='trend-delta-Restaurant']").TextContent.Should().Contain("+€165");
    }

    [Fact]
    public void Insights_Cell_LinksToTheCategorysTransactionsInThatMonth()
    {
        // Arrange
        SetupTrends();

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        var href = cut.Find("[data-testid='trend-cell-Restaurant-2026-11'] a").GetAttribute("href");
        href.Should().Be($"transactions?startDate=2026-11-01&endDate=2026-11-30&categoryId={RestaurantId:D}&type=Expense&type=Refund");
    }

    [Fact]
    public void Insights_ExpandingACategory_ShowsSubcategoryRowsLinkingToTheSubcategory()
    {
        // Arrange
        SetupTrends();
        var cut = RenderComponent<Insights>();
        cut.FindAll("[data-testid='trend-row-Bistro']").Should().BeEmpty();

        // Act
        cut.Find("[data-testid='trend-toggle-Restaurant']").Click();

        // Assert
        cut.FindAll("[data-testid='trend-row-Bistro']").Should().ContainSingle();
        cut.Find("[data-testid='trend-cell-Bistro-2026-11'] a").GetAttribute("href")
            .Should().Contain($"categoryId={BistroId:D}");
        cut.Find("[data-testid='trend-cell-General-2026-11'] a").GetAttribute("href")
            .Should().Contain($"categoryId={RestaurantId:D}", "the General row has no subcategory of its own");
        cut.FindAll("[data-testid='trend-toggle-Groceries']").Should().BeEmpty("Groceries has no subcategories");
    }

    [Fact]
    public void Insights_SwitchingView_RequeriesInItemsView()
    {
        // Arrange
        SetupTrends();
        var cut = RenderComponent<Insights>();

        // Act
        cut.Find("[data-testid='view-mode-items']").Click();

        // Assert
        MockInsightsService.Received(1).GetCategoryTrendsAsync(
            DefaultUserId, new DateOnly(2026, 11, 1), 12, DashboardViewMode.Items, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Insights_ChangingMonthAndPeriod_RequeriesWithThem()
    {
        // Arrange
        SetupTrends();
        var cut = RenderComponent<Insights>();

        // Act
        cut.Find("[data-testid='trends-month']").Change("2026-08");
        cut.Find("[data-testid='trends-month-count']").Change("24");

        // Assert
        MockInsightsService.Received(1).GetCategoryTrendsAsync(
            DefaultUserId, new DateOnly(2026, 8, 1), 12, DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Insights_CurrentMonthSelected_ShowsInProgressNotice()
    {
        // Arrange
        var trends = CreateTrends() with
        {
            SelectedMonth = new DateOnly(2026, 12, 1),
            SelectedMonthInProgress = true,
            Months =
            [
                new TrendMonthDto(2026, 11, "Nov 2026", InProgress: false, HasHistory: true),
                new TrendMonthDto(2026, 12, "Dec 2026", InProgress: true, HasHistory: true)
            ]
        };
        SetupTrends(trends);

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        cut.Find("[data-testid='trends-in-progress']").TextContent.Should().Contain("Dec 2026 is still in progress");
    }

    [Fact]
    public void Insights_NoSpending_ShowsEmptyState()
    {
        // Arrange
        SetupTrends(CreateTrends() with { Rows = [] });

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        cut.Find("[data-testid='trends-empty']").TextContent.Should().Contain("No spending");
        cut.FindAll("[data-testid='trends-table']").Should().BeEmpty();
    }

    [Fact]
    public void Insights_ServiceFailure_ShowsError()
    {
        // Arrange
        MockInsightsService
            .GetCategoryTrendsAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<int>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryTrendsDto>.Failure("Boom", "DATABASE_ERROR"));

        // Act
        var cut = RenderComponent<Insights>();

        // Assert
        cut.Find("[data-testid='trends-error']").TextContent.Should().Contain("Boom");
    }
}
