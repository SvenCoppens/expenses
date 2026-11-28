using Expenses.Models.Enums;
using Expenses.Services.PayPal;
using FluentAssertions;

namespace Expenses.Tests.Services;

public class PayPalActivityParserTests
{
    private readonly PayPalActivityParser _parser = new();

    [Fact]
    public async Task ParseAsync_ParsesStandardPayPalCsv_AndSkipsFundingAndCancelledRows()
    {
        // Arrange
        const string csv = """
            "Date","Name","Type","Status","Gross","Item Title","Note"
            "27/11/2026","Spotify AB","Subscription Payment","Completed","-10,99","Spotify Premium",""
            "26/11/2026","","Bank Deposit to PP Account","Completed","10,99","",""
            "25/11/2026","Cancelled Shop","Express Checkout Payment","Cancelled","-25,00","",""
            "24/11/2026","eBay Refund","Payment Refund","Completed","15,50","Keyboard","Partial refund"
            """;

        // Act
        var result = await _parser.ParseAsync(csv);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var activities = result.Value!.Activities;
        activities.Should().HaveCount(2);

        activities[0].Date.Should().Be(new DateOnly(2026, 11, 27));
        activities[0].MerchantName.Should().Be("Spotify AB");
        activities[0].Amount.Should().Be(10.99m);
        activities[0].Type.Should().Be(TransactionType.Expense);
        activities[0].ItemTitle.Should().Be("Spotify Premium");

        activities[1].Date.Should().Be(new DateOnly(2026, 11, 24));
        activities[1].MerchantName.Should().Be("eBay Refund");
        activities[1].Amount.Should().Be(15.50m);
        activities[1].Type.Should().Be(TransactionType.Income);
        activities[1].Notes.Should().Be("Partial refund");
    }

    [Fact]
    public async Task ParseAsync_ParsesPayPalJson_IncludingTransactionDetailsShape()
    {
        // Arrange
        const string json = """
            {
              "transaction_details": [
                {
                  "transaction_info": {
                    "transaction_id": "TXN-123",
                    "transaction_initiation_date": "2026-11-27T10:15:00Z",
                    "transaction_amount": { "value": "-42.50" },
                    "transaction_status": "S",
                    "transaction_note": "Order #999"
                  },
                  "payer_info": {
                    "payer_name": { "alternate_full_name": "Steam Games" }
                  }
                }
              ]
            }
            """;

        // Act
        var result = await _parser.ParseAsync(json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Activities.Should().ContainSingle();
        var act = result.Value.Activities[0];
        act.Date.Should().Be(new DateOnly(2026, 11, 27));
        act.Amount.Should().Be(42.50m);
        act.Type.Should().Be(TransactionType.Expense);
        act.MerchantName.Should().Be("Steam Games");
        act.Notes.Should().Be("Order #999");
        act.PayPalTransactionId.Should().Be("TXN-123");
    }
}
