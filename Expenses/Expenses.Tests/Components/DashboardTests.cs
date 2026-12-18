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
    private static DashboardSummaryDto CreateSampleSummary(
        int monthCount = 1,
        int uncategorizedCount = 0,
        decimal totalTransfers = 0m,
        PeriodComparisonDto? comparison = null)
    {
        var foodId = Guid.NewGuid();
        var groceriesId = Guid.NewGuid();

        return new DashboardSummaryDto(
            StartDate: new DateOnly(2026, 11, 1),
            EndDate: new DateOnly(2026, 11, 30),
            MonthCount: monthCount,
            TotalIncome: 3000m,
            TotalExpenses: 1000m,
            NetSaved: 2000m,
            TotalTransfers: totalTransfers,
            SavingsRatePercent: 66.7m,
            DailyAverageExpenses: 33.33m,
            ProjectedMonthlyExpenses: monthCount == 1 ? 1000m : null,
            UncategorizedCount: uncategorizedCount,
            UncategorizedAmount: uncategorizedCount * 50m,
            TransactionCount: 4,
            IncomeCount: 1,
            ExpenseCount: 3,
            AverageMonthlyIncome: monthCount > 1 ? 1000m : 3000m,
            AverageMonthlyExpenses: monthCount > 1 ? 333.33m : 1000m,
            AverageMonthlySaved: monthCount > 1 ? 666.67m : 2000m,
            Comparison: comparison,
            CategoryBreakdown:
            [
                new CategorySpendingDto(
                    CategoryId: foodId,
                    CategoryName: "Food",
                    ColorCode: "#198754",
                    TotalAmount: 600m,
                    Percentage: 60.0m,
                    MonthlyAverage: monthCount > 1 ? 200m : 600m,
                    TransactionCount: 2,
                    Subcategories:
                    [
                        new SubcategorySpendingDto(groceriesId, "Groceries", "#198754", 420m, 70.0m, 42.0m, 1),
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
            TopMerchants:
            [
                new MerchantSpendingDto("Supermarket", 420m, 2, 42.0m)
            ],
            LargestExpenses:
            [
                new TransactionDto(
                    Guid.NewGuid(),
                    new DateOnly(2026, 11, 15),
                    420m,
                    "Weekly Groceries",
                    TransactionType.Expense,
                    foodId,
                    "Food",
                    groceriesId,
                    "Groceries",
                    null,
                    DateTime.UtcNow)
            ],
            RecentTransactions:
            [
                new TransactionDto(
                    Guid.NewGuid(),
                    new DateOnly(2026, 11, 15),
                    420m,
                    "Weekly Groceries",
                    TransactionType.Expense,
                    foodId,
                    "Food",
                    groceriesId,
                    "Groceries",
                    null,
                    DateTime.UtcNow)
            ]);
    }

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
    public void Dashboard_WhenAuthenticated_RendersKpisCategoriesMerchantsAndRecentTransactions()
    {
        var comparison = new PeriodComparisonDto(2400m, 1250m, 1150m, 25.0m, -20.0m, 73.9m);
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary(totalTransfers: 350m, comparison: comparison)));

        var cut = RenderComponent<Home>();

        cut.Find("[data-testid='kpi-total-income']").TextContent.Should().Contain("+€3,000.00");
        cut.Find("[data-testid='kpi-income-delta']").TextContent.Should().Contain("+25.0% vs prev");
        cut.Find("[data-testid='kpi-total-expenses']").TextContent.Should().Contain("-€1,000.00");
        cut.Find("[data-testid='kpi-expenses-delta']").TextContent.Should().Contain("-20.0% vs prev");
        cut.Find("[data-testid='kpi-daily-burn']").TextContent.Should().Contain("Daily avg: €33.33");
        cut.Find("[data-testid='kpi-net-saved']").TextContent.Should().Contain("+€2,000.00");
        cut.Find("[data-testid='kpi-savings-rate']").TextContent.Should().Contain("Savings rate: 66.7%");
        cut.Find("[data-testid='kpi-transfers']").TextContent.Should().Contain("Transferred: €350.00");
        cut.Find("[data-testid='kpi-tx-count']").TextContent.Should().Contain("4");

        var categoryList = cut.Find("[data-testid='category-breakdown-list']").TextContent;
        categoryList.Should().Contain("Food");
        categoryList.Should().Contain("€600.00");
        categoryList.Should().Contain("60.0%");
        categoryList.Should().Contain("Housing");

        cut.Find("[data-testid='monthly-trends-list']").TextContent.Should().Contain("Nov 2026");
        cut.Find("[data-testid='recent-transactions-list']").TextContent.Should().Contain("Weekly Groceries");
        cut.Find("[data-testid='top-merchants-list']").TextContent.Should().Contain("Supermarket");
        cut.Find("[data-testid='largest-expenses-list']").TextContent.Should().Contain("Weekly Groceries");
    }

    [Fact]
    public void Dashboard_WhenUncategorizedExpensesExist_DisplaysReviewAlert()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary(uncategorizedCount: 3)));

        var cut = RenderComponent<Home>();

        var alert = cut.Find("[data-testid='uncategorized-alert']");
        alert.TextContent.Should().Contain("3 uncategorized expenses");
        alert.TextContent.Should().Contain("€150.00");
    }

    [Fact]
    public void Dashboard_WhenMultiMonth_DisplaysMonthlyAveragesAndMonthBadge()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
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
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        var cut = RenderComponent<Home>();

        cut.FindAll("[data-testid='subcategory-drilldown-Food']").Should().BeEmpty();

        cut.Find("[data-testid='category-row-Food']").Click();

        var drilldown = cut.Find("[data-testid='subcategory-drilldown-Food']");
        drilldown.TextContent.Should().Contain("Groceries");
        drilldown.TextContent.Should().Contain("70.0% of Food");
        drilldown.TextContent.Should().Contain("Restaurants");
        drilldown.TextContent.Should().Contain("30.0% of Food");
        drilldown.TextContent.Should().Contain("View Food transactions");

        cut.Find("[data-testid='category-row-Food']").Click();

        cut.FindAll("[data-testid='subcategory-drilldown-Food']").Should().BeEmpty();
    }

    [Fact]
    public void Dashboard_ExpandedCategory_LinksCategoryAndSubcategoriesToExpenseTransactions()
    {
        // Arrange
        var summary = CreateSampleSummary();
        var food = summary.CategoryBreakdown[0];
        var groceries = food.Subcategories[0];
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(summary));

        var cut = RenderComponent<Home>();

        // Act
        cut.Find("[data-testid='category-row-Food']").Click();
        cut.Find("[data-testid='category-row-Housing']").Click();

        // Assert
        var categoryHref = cut.Find("[data-testid='category-transactions-link-Food']").GetAttribute("href");
        categoryHref.Should().Contain($"categoryId={food.CategoryId:D}").And.Contain("type=Expense&type=Refund");

        var subcategoryHref = cut.Find("[data-testid='subcategory-link-Groceries']").GetAttribute("href");
        subcategoryHref.Should().Contain($"categoryId={groceries.SubcategoryId:D}").And.Contain("type=Expense&type=Refund");

        // "General" groups transactions without a subcategory; it has no id of its own to link to
        cut.FindAll("[data-testid='subcategory-link-General']").Should().BeEmpty();
        cut.FindAll("[data-testid='category-transactions-link-Housing']").Should().ContainSingle();
    }

    [Fact]
    public void Dashboard_ExpandedUncategorized_LinksToUncategorizedExpenseTransactions()
    {
        // Arrange
        var summary = CreateSampleSummary(uncategorizedCount: 2) with
        {
            CategoryBreakdown =
            [
                new CategorySpendingDto(
                    CategoryId: null,
                    CategoryName: "Uncategorized",
                    ColorCode: "#6c757d",
                    TotalAmount: 100m,
                    Percentage: 100m,
                    MonthlyAverage: 100m,
                    TransactionCount: 2,
                    Subcategories: [new SubcategorySpendingDto(null, "General", "#6c757d", 100m, 100m, 100m, 2)])
            ]
        };
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(summary));

        var cut = RenderComponent<Home>();

        // Act
        cut.Find("[data-testid='category-row-Uncategorized']").Click();

        // Assert
        var href = cut.Find("[data-testid='category-transactions-link-Uncategorized']").GetAttribute("href");
        href.Should().Contain("uncategorized=true").And.Contain("type=Expense&type=Refund").And.NotContain("categoryId=");

        var alertHref = cut.Find("[data-testid='uncategorized-review-link']").GetAttribute("href");
        alertHref.Should().Contain("uncategorized=true").And.Contain("type=Expense&type=Refund");
    }

    [Fact]
    public void Dashboard_WithRefunds_ShowsRefundTotalSurplusNoteAndPositiveRecentRefund()
    {
        // Arrange: only a refund in this period, so net expenses are negative and Food shows a surplus.
        var foodId = Guid.NewGuid();
        var refund = new TransactionDto(
            Guid.NewGuid(), new DateOnly(2026, 11, 12), 300m, "Dinner payback", TransactionType.Refund,
            foodId, "Food", null, null, null, DateTime.UtcNow);

        var summary = CreateSampleSummary() with
        {
            TotalExpenses = -300m,
            TotalRefunds = 300m,
            RefundCount = 1,
            CategoryBreakdown =
            [
                new CategorySpendingDto(
                    CategoryId: foodId, CategoryName: "Food", ColorCode: "#198754",
                    TotalAmount: 0m, Percentage: 0m, MonthlyAverage: 0m, TransactionCount: 1,
                    Subcategories: [new SubcategorySpendingDto(null, "General", "#198754", 0m, 0m, 0m, 1, RefundSurplus: 300m)],
                    RefundSurplus: 300m)
            ],
            MonthlyTrends = [new MonthlyTrendDto(2026, 11, "Nov 2026", 0m, -300m, 300m)],
            RecentTransactions = [refund]
        };
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(summary));

        // Act
        var cut = RenderComponent<Home>();

        // Assert
        cut.Find("[data-testid='kpi-total-expenses']").TextContent.Should().Contain("+€300.00");
        cut.Find("[data-testid='kpi-refunds']").TextContent.Should().Contain("€300.00").And.Contain("(1)");
        cut.Find("[data-testid='refund-surplus-Food']").TextContent.Should().Contain("Refunds exceeded spending by €300.00");
        cut.Find("[data-testid='recent-transactions-list']").TextContent.Should().Contain("+€300.00");
        cut.Find("[data-testid='monthly-trends-list']").TextContent.Should().Contain("+€300.00");
    }

    [Fact]
    public void Dashboard_EssentialDiscretionarySplit_ShowsKpiSharesBadgesAndTrendSplit()
    {
        // Arrange: Food is mixed (Groceries essential, Restaurants not), Housing all essential.
        var sample = CreateSampleSummary();
        var food = sample.CategoryBreakdown[0] with
        {
            EssentialAmount = 420m,
            DiscretionaryAmount = 180m,
            NecessityBadge = NecessityBadge.Mixed,
            Subcategories =
            [
                sample.CategoryBreakdown[0].Subcategories[0] with { EffectiveNecessity = SpendingNecessity.Essential },
                sample.CategoryBreakdown[0].Subcategories[1] with { EffectiveNecessity = SpendingNecessity.Discretionary }
            ]
        };
        var housing = sample.CategoryBreakdown[1] with
        {
            EssentialAmount = 400m,
            NecessityBadge = NecessityBadge.Essential
        };
        var summary = sample with
        {
            EssentialExpenses = 820m,
            DiscretionaryExpenses = 180m,
            CategoryBreakdown = [food, housing],
            MonthlyTrends = [sample.MonthlyTrends[0] with { EssentialExpenses = 820m, DiscretionaryExpenses = 180m }]
        };
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(summary));

        // Act
        var cut = RenderComponent<Home>();
        cut.Find("[data-testid='category-row-Food']").Click();

        // Assert
        cut.Find("[data-testid='kpi-essential']").TextContent.Should().Contain("€820.00").And.Contain("(82%)");
        cut.Find("[data-testid='kpi-discretionary']").TextContent.Should().Contain("€180.00").And.Contain("(18%)");
        cut.Find("[data-testid='necessity-badge-Food']").TextContent.Should().Be("Mixed");
        cut.Find("[data-testid='necessity-badge-Housing']").TextContent.Should().Be("Essential");
        cut.FindAll("[data-testid='sub-necessity-badge-Groceries']").Should().ContainSingle();
        cut.FindAll("[data-testid='sub-necessity-badge-Restaurants']").Should().BeEmpty();
        cut.Find("[data-testid='monthly-trends-list']").TextContent.Should().Contain("Essential €820.00 · Discretionary €180.00");
    }

    [Fact]
    public void Dashboard_EssentialDiscretionarySplit_HidesSharesWhenTotalIsNotPositive()
    {
        // Arrange: refunds made net spending negative.
        var summary = CreateSampleSummary() with
        {
            TotalExpenses = -100m,
            EssentialExpenses = 50m,
            DiscretionaryExpenses = -150m
        };
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(summary));

        // Act
        var cut = RenderComponent<Home>();

        // Assert
        var split = cut.Find("[data-testid='kpi-necessity-split']").TextContent;
        split.Should().Contain("Essential €50.00").And.Contain("Discretionary +€150.00");
        split.Should().NotContain("%");
    }

    [Fact]
    public void Dashboard_SplitAtZero_HidesEssentialDiscretionarySplitAndBadges()
    {
        // Arrange: the sample summary leaves both parts at 0 and no badges set.
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        // Act
        var cut = RenderComponent<Home>();

        // Assert
        cut.FindAll("[data-testid='kpi-necessity-split']").Should().BeEmpty();
        cut.FindAll("[data-testid^='necessity-badge-']").Should().BeEmpty();
    }

    [Fact]
    public void Dashboard_ViewSwitch_DefaultsToTransactionGroupsAndReloadsInItemsView()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        var cut = RenderComponent<Home>();

        cut.Find("[data-testid='view-mode-transaction-groups']").GetAttribute("aria-pressed").Should().Be("true");
        MockDashboardService.Received(1).GetDashboardSummaryAsync(
            DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());

        cut.Find("[data-testid='view-mode-items']").Click();

        cut.Find("[data-testid='view-mode-items']").GetAttribute("aria-pressed").Should().Be("true");
        MockDashboardService.Received(1).GetDashboardSummaryAsync(
            DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), DashboardViewMode.Items, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "1 transaction group extends beyond this period")]
    [InlineData(2, "2 transaction groups extend beyond this period")]
    public void Dashboard_TransactionGroupsBeyondPeriod_ShowsBoundaryHintOnlyWhenPresent(int count, string? expectedHint)
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary() with { TransactionGroupsBeyondPeriodCount = count }));

        var cut = RenderComponent<Home>();

        var hints = cut.FindAll("[data-testid='transaction-groups-boundary-hint']");
        if (expectedHint is null)
        {
            hints.Should().BeEmpty();
        }
        else
        {
            hints.Should().ContainSingle().Which.TextContent.Should().Contain(expectedHint);
        }
    }

    [Fact]
    public void Dashboard_ChangingPresetToAllTime_ReloadsWithNullDateBounds()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Success(CreateSampleSummary()));

        var cut = RenderComponent<Home>();

        cut.Find("#dashboard-preset-select").Change(DashboardFilterViewModel.PresetAllTime);

        MockDashboardService.Received(1)
            .GetDashboardSummaryAsync(DefaultUserId, null, null, DashboardViewMode.TransactionGroups, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Dashboard_WhenServiceFails_DisplaysErrorAlert()
    {
        MockDashboardService
            .GetDashboardSummaryAsync(DefaultUserId, Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<DashboardSummaryDto>.Failure("Database unavailable", "DATABASE_ERROR"));

        var cut = RenderComponent<Home>();

        cut.Find(".alert-danger").TextContent.Should().Contain("Database unavailable");
    }
}
