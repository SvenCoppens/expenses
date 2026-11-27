using Bunit;
using Expenses.Common;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Models.ViewModels;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

public sealed class DashboardTests : BunitTestContext
{
    private static DashboardSummaryDto CreateSampleSummary(int monthCount = 1) => new(
        StartDate: new DateOnly(2026, 11, 1),
        EndDate: new DateOnly(2026, 11, 30),
        MonthCount: monthCount,
        TotalIncome: 3000m,
        TotalExpenses: 1000m,
        NetSaved: 2000m,
        TotalTransfers: 0m,
        TransactionCount: 4,
        IncomeCount: 1,
        ExpenseCount: 3,
        AverageMonthlyIncome: monthCount > 1 ? 1000m : 3000m,
        AverageMonthlyExpenses: monthCount > 1 ? 333.33m : 1000m,
        AverageMonthlySaved: monthCount > 1 ? 666.67m : 2000m,
        CategoryBreakdown:
        [
            new CategorySpendingDto(
                CategoryId: Guid.NewGuid(),
                CategoryName: "Food",
                ColorCode: "#198754",
                TotalAmount: 600m,
                Percentage: 60.0m,
                MonthlyAverage: monthCount > 1 ? 200m : 600m,
                TransactionCount: 2,
                Subcategories:
                [
                    new SubcategorySpendingDto(Guid.NewGuid(), "Groceries", "#198754", 420m, 70.0m, 42.0m, 1),
                    new SubcategorySpendingDto(Guid.NewGuid(), "Restaurants", "#198754", 180m, 30.0m, 18.0m, 1)
                ]),
            new CategorySpendingDto(
                CategoryId: Guid.NewGuid(),
                CategoryName: "Housing",
                ColorCode: "#0d6efd",
                TotalAmount: 400m,
                Percentage: 40.0m,
                MonthlyAverage: monthCount > 1 ? 133.33m : 400m,
                TransactionCount: 1,
                Subcategories:
                [
                    new SubcategorySpendingDto(null, "General", "#0d6efd", 400m, 100.0m, 40.0m, 1)
                ])
        ],
        MonthlyTrends:
        [
            new MonthlyTrendDto(2026, 11, "Nov 2026", 3000m, 1000m, 2000m)
        ],
        RecentTransactions:
        [
            new TransactionDto(
                Guid.NewGuid(),
                new DateOnly(2026, 11, 15),
                420m,
                "Weekly Groceries",
                TransactionType.Expense,
                Guid.NewGuid(),
                "Food",
                Guid.NewGuid(),
                "Groceries",
                null,
                DateTime.UtcNow)
        ]);

    [Fact]
    public void Dashboard_WhenUnauthenticated_ShowsSignInPromptAndDoesNotCallService()
    {
        AuthContext.SetNotAuthorized();

        var cut = RenderComponent<Home>();

        cut.Markup.Should().Contain("Personal Expense Tracker");
        cut.FindAll("a[href='Account/Login']").Should().ContainSingle();
        cut.FindAll("a[href='Account/Register']").Should().ContainSingle();
        MockDashboardService.DidNotReceiveWithAnyArgs()
            .GetDashboardSummaryAsync(default!, default, default, default);
    }

    [Fact]
    public void Dashboard_WhenAuthenticated_RendersKpisCategoriesAndRecentTransactions()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        var cut = RenderComponent<Home>();

        cut.Find("[data-testid='kpi-total-income']").TextContent.Should().Contain("+€3,000.00");
        cut.Find("[data-testid='kpi-total-expenses']").TextContent.Should().Contain("-€1,000.00");
        cut.Find("[data-testid='kpi-net-saved']").TextContent.Should().Contain("+€2,000.00");
        cut.Find("[data-testid='kpi-tx-count']").TextContent.Should().Contain("4");

        var categoryList = cut.Find("[data-testid='category-breakdown-list']").TextContent;
        categoryList.Should().Contain("Food");
        categoryList.Should().Contain("€600.00");
        categoryList.Should().Contain("60.0%");
        categoryList.Should().Contain("Housing");

        cut.Find("[data-testid='monthly-trends-list']").TextContent.Should().Contain("Nov 2026");
        cut.Find("[data-testid='recent-transactions-list']").TextContent.Should().Contain("Weekly Groceries");
    }

    [Fact]
    public void Dashboard_WhenMultiMonth_DisplaysMonthlyAveragesAndMonthBadge()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary(monthCount: 3)));

        var cut = RenderComponent<Home>();

        cut.Find("[data-testid='kpi-avg-income']").TextContent.Should().Contain("Avg: €1,000.00 / mo");
        cut.Find("[data-testid='kpi-avg-expenses']").TextContent.Should().Contain("Avg: €333.33 / mo");
        cut.Find("[data-testid='kpi-avg-saved']").TextContent.Should().Contain("Avg: +€666.67 / mo");
        cut.Find("[data-testid='kpi-month-count']").TextContent.Should().Contain("3 months");
    }

    [Fact]
    public void Dashboard_ClickingCategory_TogglesSubcategoryDrillDown()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        var cut = RenderComponent<Home>();

        cut.FindAll("[data-testid='subcategory-drilldown-Food']").Should().BeEmpty();

        cut.Find("[data-testid='category-row-Food']").Click();

        var drilldown = cut.Find("[data-testid='subcategory-drilldown-Food']");
        drilldown.TextContent.Should().Contain("Groceries");
        drilldown.TextContent.Should().Contain("70.0% of Food");
        drilldown.TextContent.Should().Contain("Restaurants");
        drilldown.TextContent.Should().Contain("30.0% of Food");

        cut.Find("[data-testid='category-row-Food']").Click();

        cut.FindAll("[data-testid='subcategory-drilldown-Food']").Should().BeEmpty();
    }

    [Fact]
    public void Dashboard_ChangingPresetToAllTime_ReloadsWithNullDateBounds()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        var cut = RenderComponent<Home>();

        cut.Find("#dashboard-preset-select").Change(DashboardFilterViewModel.PresetAllTime);

        MockDashboardService.Received(1)
            .GetDashboardSummaryAsync(DefaultUserId, null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Dashboard_WhenServiceFails_DisplaysErrorAlert()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Failure("Database unavailable", "DATABASE_ERROR"));

        var cut = RenderComponent<Home>();

        cut.Find(".alert-danger").TextContent.Should().Contain("Database unavailable");
    }
}
