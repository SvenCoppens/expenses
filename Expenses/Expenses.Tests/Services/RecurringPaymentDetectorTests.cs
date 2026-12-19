using Expenses.Models.Enums;
using Expenses.Services.Insights;
using FluentAssertions;
using Xunit;
using Payment = Expenses.Services.Insights.RecurringPaymentDetector.Payment;

namespace Expenses.Tests.Services;

public sealed class RecurringPaymentDetectorTests
{
    private static Payment Pay(DateOnly date, decimal amount) => new(Guid.NewGuid(), date, amount, "Seeded");

    /// <summary>One payment per <paramref name="months"/> months from <paramref name="first"/>.</summary>
    private static List<Payment> Every(int months, DateOnly first, int count, decimal amount) =>
        Enumerable.Range(0, count).Select(i => Pay(first.AddMonths(i * months), amount)).ToList();

    [Fact]
    public void Detect_MonthlyPayments_AreMonthlyAndActive()
    {
        // Arrange
        var payments = Every(1, new DateOnly(2026, 6, 3), 6, 12.99m);

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 11, 20));

        // Assert
        detection.Should().NotBeNull();
        detection!.Cadence.Should().Be(RecurringCadence.Monthly);
        detection.State.Should().Be(RecurringPaymentState.Active);
        detection.TypicalAmount.Should().Be(12.99m);
        detection.YearlyCost.Should().Be(155.88m);
        detection.LastPaymentDate.Should().Be(new DateOnly(2026, 11, 3));
        detection.NextExpectedDate.Should().Be(new DateOnly(2026, 12, 3));
        detection.PriceChange.Should().BeNull();
    }

    [Fact]
    public void Detect_QuarterlyPayments_AreQuarterly()
    {
        // Arrange
        var payments = Every(3, new DateOnly(2026, 2, 15), 4, 90m);

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 12, 1));

        // Assert
        detection!.Cadence.Should().Be(RecurringCadence.Quarterly);
        detection.YearlyCost.Should().Be(360m);
        detection.NextExpectedDate.Should().Be(new DateOnly(2027, 2, 15));
    }

    [Fact]
    public void Detect_TwoPaymentsAYearApart_AreYearly()
    {
        // Arrange
        var payments = new[] { Pay(new DateOnly(2025, 9, 1), 450m), Pay(new DateOnly(2026, 9, 3), 460m) };

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 12, 1));

        // Assert
        detection!.Cadence.Should().Be(RecurringCadence.Yearly);
        detection.State.Should().Be(RecurringPaymentState.Active);
        detection.YearlyCost.Should().Be(455m);
    }

    [Fact]
    public void Detect_TwoMonthlyPayments_AreNotEnough()
    {
        // Arrange
        var payments = Every(1, new DateOnly(2026, 10, 1), 2, 10m);

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 11, 15));

        // Assert
        detection.Should().BeNull();
    }

    [Fact]
    public void Detect_OneSkippedMonth_IsTolerated()
    {
        // Arrange: January to June without March.
        var payments = Every(1, new DateOnly(2026, 1, 5), 6, 20m).Where(p => p.Date.Month != 3).ToList();

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 6, 20));

        // Assert
        detection!.Cadence.Should().Be(RecurringCadence.Monthly);
    }

    [Fact]
    public void Detect_TwoSkippedMonths_AreNotRecurring()
    {
        // Arrange: January to July without March and May.
        var payments = Every(1, new DateOnly(2026, 1, 5), 7, 20m).Where(p => p.Date.Month is not (3 or 5)).ToList();

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 7, 20));

        // Assert
        detection.Should().BeNull();
    }

    [Fact]
    public void Detect_IrregularAmounts_AreNotRecurring()
    {
        // Arrange: a monthly rhythm, but amounts all over the place (a shop visited once a month).
        var dates = Every(1, new DateOnly(2026, 4, 10), 6, 0m).Select(p => p.Date).ToList();
        decimal[] amounts = [12m, 48m, 25m, 90m, 31m, 64m];
        var payments = dates.Zip(amounts, Pay).ToList();

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 9, 20));

        // Assert
        detection.Should().BeNull();
    }

    [Fact]
    public void Detect_WeeklyPayments_AreNotRecurring()
    {
        // Arrange: weekly cadence is not in v1.
        var payments = Enumerable.Range(0, 10).Select(i => Pay(new DateOnly(2026, 9, 1).AddDays(i * 7), 8m)).ToList();

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 11, 15));

        // Assert
        detection.Should().BeNull();
    }

    [Fact]
    public void Detect_PriceIncreaseOnTheLatestPayment_IsReportedAndBecomesTheTypicalAmount()
    {
        // Arrange
        var payments = Every(1, new DateOnly(2026, 6, 3), 5, 13.99m);
        payments.Add(Pay(new DateOnly(2026, 11, 3), 15.99m));

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 11, 20));

        // Assert
        detection!.PriceChange.Should().NotBeNull();
        detection.PriceChange!.PreviousAmount.Should().Be(13.99m);
        detection.PriceChange.LatestAmount.Should().Be(15.99m);
        detection.PriceChange.ChangedOn.Should().Be(new DateOnly(2026, 11, 3));
        detection.PriceChange.YearlyImpact.Should().Be(24m);
        detection.PriceChange.IsIncrease.Should().BeTrue();
        detection.TypicalAmount.Should().Be(15.99m);
    }

    [Fact]
    public void Detect_LargePriceChange_IsToleratedForDetection()
    {
        // Arrange: +50%, far beyond the ±20% amount tolerance.
        var payments = Every(1, new DateOnly(2026, 3, 1), 4, 10m);
        payments.AddRange(Every(1, new DateOnly(2026, 7, 1), 3, 15m));

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 9, 10));

        // Assert
        detection!.Cadence.Should().Be(RecurringCadence.Monthly);
        detection.PriceChange.Should().BeNull("the latest payment costs the same as the one before");
        detection.TypicalAmount.Should().Be(15m);
    }

    [Fact]
    public void Detect_SmallDifference_IsNoPriceChange()
    {
        // Arrange: +€0.50 is below €1.
        var payments = Every(1, new DateOnly(2026, 6, 3), 4, 9.99m);
        payments.Add(Pay(new DateOnly(2026, 10, 3), 10.49m));

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 10, 20));

        // Assert
        detection!.PriceChange.Should().BeNull();
    }

    [Fact]
    public void Detect_NothingPaidForMoreThanOneAndAHalfIntervals_IsPossiblyStopped()
    {
        // Arrange: last payment 3 June, 46 days before 19 July.
        var payments = Every(1, new DateOnly(2026, 1, 3), 6, 30m);

        // Act
        var active = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 7, 18));
        var stopped = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 7, 19));

        // Assert
        active!.State.Should().Be(RecurringPaymentState.Active);
        stopped!.State.Should().Be(RecurringPaymentState.PossiblyStopped);
    }

    [Fact]
    public void Detect_PaymentsAfterAsOf_AreIgnored()
    {
        // Arrange
        var payments = Every(1, new DateOnly(2026, 6, 3), 6, 12m);

        // Act
        var detection = RecurringPaymentDetector.Detect(payments, new DateOnly(2026, 9, 10));

        // Assert
        detection!.LastPaymentDate.Should().Be(new DateOnly(2026, 9, 3));
    }
}
