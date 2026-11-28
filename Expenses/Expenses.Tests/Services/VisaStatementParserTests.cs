using Expenses.Models.Enums;
using Expenses.Services.Visa;
using FluentAssertions;

namespace Expenses.Tests.Services;

public class VisaStatementParserTests
{
    private readonly VisaStatementParser _parser = new();

    [Fact]
    public async Task ParseAsync_ParsesUserVisaJsonFormat_NormalizesWhitespaceAndExtractsFields()
    {
        const string json = """
        {
            "data": [
                {
                    "id": 0,
                    "month": "11",
                    "year": "2026",
                    "expends": 565.92,
                    "transactions": [
                        {
                            "amount": 0.78,
                            "currency": "EUR",
                            "destAccount": "EasyPark B.V.B.A         easypark.be",
                            "operationDate": "2026-11-24T15:08:51.000Z",
                            "typeOperationCode": "D",
                            "typeOperation": "Outgoing",
                            "isUpcoming": false,
                            "message": "24/11/26 EasyPark B.V.B.A         easypark.be (BE)",
                            "transactionNumber": 12345,
                            "typeTransaction": "online_payment"
                        },
                        {
                            "amount": 531.98,
                            "currency": "EUR",
                            "destAccount": "bol.com C000K70HK3       Utrecht",
                            "operationDate": "2026-11-06T18:01:42.000Z",
                            "typeOperationCode": "D",
                            "typeOperation": "Outgoing",
                            "isUpcoming": true,
                            "message": "05/11/26 bol.com C000K70HK3       Utrecht (NL)",
                            "transactionNumber": 12346
                        },
                        {
                            "amount": 10.00,
                            "currency": "EUR",
                            "destAccount": "Amazon Refund",
                            "operationDate": "2026-11-10T10:00:00.000Z",
                            "typeOperationCode": "C",
                            "typeOperation": "Incoming",
                            "isUpcoming": false,
                            "message": "Refund"
                        }
                    ]
                }
            ]
        }
        """;

        var result = await _parser.ParseAsync(json);

        result.IsSuccess.Should().BeTrue();
        var stmt = result.Value!.Statements.Should().ContainSingle().Subject;
        stmt.Year.Should().Be(2026);
        stmt.Month.Should().Be(11);
        stmt.Expends.Should().Be(565.92m);
        stmt.Transactions.Should().HaveCount(3);

        var first = stmt.Transactions[0];
        first.Date.Should().Be(new DateOnly(2026, 11, 24));
        first.Amount.Should().Be(0.78m);
        first.Type.Should().Be(TransactionType.Expense);
        first.Description.Should().Be("EasyPark B.V.B.A easypark.be");
        first.Notes.Should().Be("Visa 11/2026 | 24/11/26 EasyPark B.V.B.A easypark.be (BE)");
        first.IsUpcoming.Should().BeFalse();
        first.TransactionNumber.Should().Be(12345);

        stmt.Transactions[1].IsUpcoming.Should().BeTrue();
        stmt.Transactions[2].Type.Should().Be(TransactionType.Income);
    }

    [Fact]
    public async Task ParseAsync_ReturnsFailure_WhenPayloadEmptyOrInvalidStructure()
    {
        var emptyResult = await _parser.ParseAsync("   ");
        emptyResult.IsSuccess.Should().BeFalse();
        emptyResult.ErrorCode.Should().Be("EMPTY_JSON");

        var invalidResult = await _parser.ParseAsync("""{ "unexpected": 123 }""");
        invalidResult.IsSuccess.Should().BeFalse();
        invalidResult.ErrorCode.Should().Be("INVALID_JSON_STRUCTURE");
    }
}
