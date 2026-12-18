using Expenses.Models.Enums;
using Expenses.Services.Json;
using FluentAssertions;

namespace Expenses.Tests.Services;

public class JsonTransactionParserTests
{
    private readonly JsonTransactionParser _parser = new();

    [Fact]
    public async Task ParseAsync_TopLevelArray_ParsesAllFields()
    {
        // Arrange
        const string json = """
            [
              {
                "date": "2026-11-27",
                "amount": 42.555,
                "description": "  Colruyt Groceries  ",
                "type": "Expense",
                "category": "Food",
                "subcategory": "Groceries",
                "notes": "Weekly shop"
              },
              {
                "date": "2026-11-25T10:30:00Z",
                "amount": "2482.93",
                "description": "Salary",
                "transactionType": "Income",
                "categoryName": "Paycheck"
              }
            ]
            """;

        // Act
        var result = await _parser.ParseAsync(json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var parsed = result.Value!;
        parsed.Warnings.Should().BeEmpty();
        parsed.Transactions.Should().HaveCount(2);

        parsed.Transactions[0].Date.Should().Be(new DateOnly(2026, 11, 27));
        parsed.Transactions[0].Amount.Should().Be(42.56m);
        parsed.Transactions[0].Description.Should().Be("Colruyt Groceries");
        parsed.Transactions[0].Type.Should().Be(TransactionType.Expense);
        parsed.Transactions[0].CategoryName.Should().Be("Food");
        parsed.Transactions[0].SubcategoryName.Should().Be("Groceries");
        parsed.Transactions[0].Notes.Should().Be("Weekly shop");

        parsed.Transactions[1].Date.Should().Be(new DateOnly(2026, 11, 25));
        parsed.Transactions[1].Amount.Should().Be(2482.93m);
        parsed.Transactions[1].Type.Should().Be(TransactionType.Income);
        parsed.Transactions[1].CategoryName.Should().Be("Paycheck");
    }

    [Theory]
    [InlineData("\"Refund\"")]
    [InlineData("\"refund\"")]
    [InlineData("4")]
    public async Task ParseAsync_PlainFormatRefundType_ParsesAsRefund(string typeValue)
    {
        var json = $$"""
            [
              { "date": "2026-11-12", "amount": 700, "description": "Friends pay back", "type": {{typeValue}}, "category": "Food" }
            ]
            """;

        var result = await _parser.ParseAsync(json);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Transactions.Should().ContainSingle()
            .Which.Type.Should().Be(TransactionType.Refund);
    }

    [Fact]
    public async Task ParseAsync_PlainFormatTransactionGroup_IsReadAndOptional()
    {
        var json = """
            [
              { "date": "2026-05-02", "amount": 400, "description": "Hotel", "type": "Expense", "transactionGroup": " Barcelona " },
              { "date": "2026-05-04", "amount": 9, "description": "Lunch", "type": "Expense" }
            ]
            """;

        var result = await _parser.ParseAsync(json);

        result.IsSuccess.Should().BeTrue();
        var transactions = result.Value!.Transactions;
        transactions.Single(t => t.Description == "Hotel").TransactionGroupName.Should().Be("Barcelona");
        transactions.Single(t => t.Description == "Lunch").TransactionGroupName.Should().BeNull();
    }

    [Fact]
    public async Task ParseAsync_WrapperObjectWithTransactionsArray_Succeeds()
    {
        // Arrange
        const string json = """
            {
              "transactions": [
                {
                  "date": "27/11/2026",
                  "amount": 15.00,
                  "description": "Coffee",
                  "type": "Transfer"
                }
              ]
            }
            """;

        // Act
        var result = await _parser.ParseAsync(json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Transactions.Should().ContainSingle();
        result.Value.Transactions[0].Type.Should().Be(TransactionType.Transfer);
        result.Value.Transactions[0].Date.Should().Be(new DateOnly(2026, 11, 27));
    }

    [Fact]
    public async Task ParseAsync_InvalidItems_AddsWarningsAndSkipsBadRows()
    {
        // Arrange
        const string json = """
            [
              { "date": "2026-11-27", "amount": -10, "description": "Negative" },
              { "date": "not-a-date", "amount": 10, "description": "Bad Date" },
              { "date": "2026-11-27", "amount": 10, "description": "" },
              { "date": "2026-11-27", "amount": 12.34, "description": "Valid" }
            ]
            """;

        // Act
        var result = await _parser.ParseAsync(json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Transactions.Should().ContainSingle(t => t.Description == "Valid");
        result.Value.Warnings.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not valid json")]
    [InlineData("{\"other\": []}")]
    public async Task ParseAsync_MalformedOrInvalidRoot_ReturnsFailure(string payload)
    {
        // Act
        var result = await _parser.ParseAsync(payload);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ParseAsync_BankApiDataTransactionsPayload_ParsesUnixTimestampsIsIncomingCategoryAndComment()
    {
        // Arrange
        const string json = """
            {
                "links": [
                    {
                        "self": "IrrelevantLocalhostUrl"
                    }
                ],
                "data": {
                    "transactions": [
                        {
                            "type": "latestTransactions",
                            "id": "IdAnonimised",
                            "category": "CASH",
                            "amount": 5.1,
                            "comment": "Comment",
                            "currency": "EUR",
                            "dateTime": 1795691111,
                            "description": "Description",
                            "transactionDateTime": 1795691111,
                            "valueDate": 1795651200,
                            "isIncoming": false,
                            "operationType": "D",
                            "transactionType": "bcmc",
                            "isBooked": true
                        },
                        {
                            "type": "latestTransactions",
                            "category": "INCOME",
                            "amount": 1250.00,
                            "comment": "Monthly payout",
                            "currency": "EUR",
                            "transactionDateTime": 1795651200,
                            "description": "Employer NV",
                            "isIncoming": true,
                            "operationType": "C",
                            "transactionType": "transfer"
                        }
                    ]
                }
            }
            """;

        // Act
        var result = await _parser.ParseAsync(json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var parsed = result.Value!;
        parsed.Warnings.Should().BeEmpty();
        parsed.Transactions.Should().HaveCount(2);

        var first = parsed.Transactions[0];
        first.Date.Should().Be(DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(1795691111).UtcDateTime));
        first.Amount.Should().Be(5.10m);
        first.Description.Should().Be("Description");
        first.Type.Should().Be(TransactionType.Expense);
        first.CategoryName.Should().BeNull("the bank's own category (CASH) is not one of the user's categories");
        first.Notes.Should().Be("Comment");

        var second = parsed.Transactions[1];
        second.Type.Should().Be(TransactionType.Income);
        second.Amount.Should().Be(1250.00m);
        second.CategoryName.Should().BeNull();
    }

    [Fact]
    public async Task ParseAsync_ExtractsRecipientFromCommonKeys()
    {
        // Arrange
        const string json = """
            [
              {
                "date": "2026-11-27",
                "amount": 19.99,
                "description": "Card payment",
                "counterPartyName": "Spotify AB"
              }
            ]
            """;

        // Act
        var result = await _parser.ParseAsync(json);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Transactions.Should().ContainSingle();
        result.Value.Transactions[0].Recipient.Should().Be("Spotify AB");
    }
}
