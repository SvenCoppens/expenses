using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Insights;
using FluentAssertions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class MonthlySpendingCalculatorTests
{
    private static readonly Category Food = new() { Name = "Food", Necessity = SpendingNecessity.Essential };
    private static readonly Category Restaurants = new() { Name = "Restaurants", ParentCategoryId = Food.Id, Necessity = SpendingNecessity.Discretionary };
    private static readonly Category Travel = new() { Name = "Travel", Necessity = SpendingNecessity.Discretionary };

    private static Transaction Entry(DateOnly date, decimal amount, TransactionType type, Category? category = null, Category? subcategory = null) => new()
    {
        Date = date,
        Amount = amount,
        Type = type,
        CategoryId = category?.Id,
        Category = category,
        SubcategoryId = subcategory?.Id,
        Subcategory = subcategory
    };

    [Fact]
    public void Calculate_SumsNetSpendPerMonthAndCategory()
    {
        // Arrange
        Transaction[] entries =
        [
            Entry(new DateOnly(2026, 10, 3), 40m, TransactionType.Expense, Food),
            Entry(new DateOnly(2026, 10, 20), 60m, TransactionType.Expense, Food),
            Entry(new DateOnly(2026, 11, 2), 25m, TransactionType.Expense, Food),
            Entry(new DateOnly(2026, 11, 9), 300m, TransactionType.Expense, Travel)
        ];

        // Act
        var cells = MonthlySpendingCalculator.Calculate(entries);

        // Assert
        cells.Should().HaveCount(3);
        cells.Should().ContainSingle(c => c.Year == 2026 && c.Month == 10 && c.CategoryId == Food.Id)
            .Which.Should().Match<MonthlySpendingCalculator.Cell>(c => c.Net == 100m && c.EntryCount == 2);
        cells.Should().ContainSingle(c => c.Month == 11 && c.CategoryId == Food.Id).Which.Net.Should().Be(25m);
        cells.Should().ContainSingle(c => c.Month == 11 && c.CategoryId == Travel.Id).Which.Net.Should().Be(300m);
    }

    [Fact]
    public void Calculate_RefundReducesItsCategory_AndIncomeAndTransfersAreIgnored()
    {
        // Arrange
        Transaction[] entries =
        [
            Entry(new DateOnly(2026, 11, 2), 100m, TransactionType.Expense, Food),
            Entry(new DateOnly(2026, 11, 5), 30m, TransactionType.Refund, Food),
            Entry(new DateOnly(2026, 11, 6), 3000m, TransactionType.Income),
            Entry(new DateOnly(2026, 11, 7), 500m, TransactionType.Transfer)
        ];

        // Act
        var cells = MonthlySpendingCalculator.Calculate(entries);

        // Assert
        var cell = cells.Should().ContainSingle().Subject;
        cell.Net.Should().Be(70m);
        cell.EntryCount.Should().Be(2);
    }

    [Fact]
    public void Calculate_MoreRefundsThanExpenses_ClampsShownAmountAndReportsSurplus()
    {
        // Arrange
        Transaction[] entries =
        [
            Entry(new DateOnly(2026, 11, 2), 40m, TransactionType.Expense, Travel),
            Entry(new DateOnly(2026, 11, 5), 100m, TransactionType.Refund, Travel)
        ];

        // Act
        var cell = MonthlySpendingCalculator.Calculate(entries).Should().ContainSingle().Subject;

        // Assert
        cell.Net.Should().Be(-60m);
        cell.Shown.Should().Be(0m);
        cell.RefundSurplus.Should().Be(60m);
    }

    [Fact]
    public void Calculate_SplitsSubcategories_AndResolvesNecessityPerSubcategory()
    {
        // Arrange
        Transaction[] entries =
        [
            Entry(new DateOnly(2026, 11, 2), 80m, TransactionType.Expense, Food),
            Entry(new DateOnly(2026, 11, 3), 45m, TransactionType.Expense, Food, Restaurants),
            Entry(new DateOnly(2026, 11, 4), 15m, TransactionType.Expense)
        ];

        // Act
        var cells = MonthlySpendingCalculator.Calculate(entries);

        // Assert
        cells.Should().HaveCount(3);
        cells.Single(c => c.CategoryId == Food.Id && c.SubcategoryId is null).Necessity.Should().Be(SpendingNecessity.Essential);
        cells.Single(c => c.SubcategoryId == Restaurants.Id).Necessity.Should().Be(SpendingNecessity.Discretionary);
        cells.Single(c => c.CategoryId is null).Necessity.Should().Be(SpendingNecessity.Discretionary, "uncategorized spending is discretionary");
    }

    [Fact]
    public void Calculate_TransactionGroupEntry_CountsInItsGroupDateMonth()
    {
        // Arrange: SpendingEntryBuilder synthesizes a group as one entry on its group date (May), even though one
        // member is dated in June; the Items view passes the members themselves.
        var groupEntry = Entry(new DateOnly(2026, 5, 1), 460m, TransactionType.Expense, Travel);
        groupEntry.TransactionGroupId = Guid.NewGuid();
        Transaction[] items =
        [
            Entry(new DateOnly(2026, 5, 1), 520m, TransactionType.Expense, Travel),
            Entry(new DateOnly(2026, 6, 3), 60m, TransactionType.Refund, Travel)
        ];

        // Act
        var grouped = MonthlySpendingCalculator.Calculate([groupEntry]);
        var itemized = MonthlySpendingCalculator.Calculate(items);

        // Assert
        grouped.Should().ContainSingle().Which.Should().Match<MonthlySpendingCalculator.Cell>(c => c.Month == 5 && c.Net == 460m);
        itemized.Should().HaveCount(2);
        itemized.Single(c => c.Month == 5).Net.Should().Be(520m);
        itemized.Single(c => c.Month == 6).Net.Should().Be(-60m);
    }

    [Theory]
    [InlineData(2026, 1, 2026 * 12)]
    [InlineData(2026, 12, (2026 * 12) + 11)]
    public void MonthKey_RoundTripsWithFirstDayOf(int year, int month, int expectedKey)
    {
        // Act
        var key = MonthlySpendingCalculator.MonthKey(year, month);

        // Assert
        key.Should().Be(expectedKey);
        MonthlySpendingCalculator.FirstDayOf(key).Should().Be(new DateOnly(year, month, 1));
        MonthlySpendingCalculator.FirstDayOf(key - 1).Should().Be(new DateOnly(year, month, 1).AddMonths(-1));
    }
}
