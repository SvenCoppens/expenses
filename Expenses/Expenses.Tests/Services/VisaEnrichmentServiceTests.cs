using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Visa;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class VisaEnrichmentServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public VisaEnrichmentServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private VisaEnrichmentService CreateService() =>
        new(_fixture.Factory, new VisaStatementParser(), NullLogger<VisaEnrichmentService>.Instance);

    [Fact]
    public async Task PreviewAndApplyAsync_MatchesMonthlySettlement_ConvertsToTransfer_AndImportsCategorizedItems()
    {
        // Arrange
        var userId = "visa-user-" + Guid.NewGuid();
        var transportCat = new Category { UserId = userId, Name = "Transport", DisplayOrder = 1 };
        var parkingSub = new Category { UserId = userId, Name = "Parking", ParentCategoryId = transportCat.Id, DisplayOrder = 1 };

        var bankSettlementTx = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 12, 2), // Paid early next month
            Amount = 565.92m,
            Description = "Transfer to Visa account",
            Type = TransactionType.Expense
        };

        var rule = new CategoryRule
        {
            UserId = userId,
            Name = "EasyPark Rule",
            Priority = 1,
            IsEnabled = true,
            MatchField = RuleMatchField.Description,
            MatchType = RuleMatchType.Contains,
            Pattern = "EasyPark",
            CategoryId = transportCat.Id,
            SubcategoryId = parkingSub.Id
        };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.AddRange(transportCat, parkingSub);
            ctx.Transactions.Add(bankSettlementTx);
            ctx.CategoryRules.Add(rule);
            await ctx.SaveChangesAsync();
        }

        const string visaJson = """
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
                            "message": "24/11/26 EasyPark B.V.B.A         easypark.be (BE)"
                        },
                        {
                            "amount": 531.98,
                            "currency": "EUR",
                            "destAccount": "bol.com C000K70HK3       Utrecht",
                            "operationDate": "2026-11-06T18:01:42.000Z",
                            "typeOperationCode": "D",
                            "typeOperation": "Outgoing",
                            "isUpcoming": false,
                            "message": "05/11/26 bol.com C000K70HK3       Utrecht (NL)"
                        },
                        {
                            "amount": 33.16,
                            "currency": "EUR",
                            "destAccount": "Upcoming Charge",
                            "operationDate": "2026-11-28T10:00:00.000Z",
                            "typeOperationCode": "D",
                            "isUpcoming": true
                        }
                    ]
                }
            ]
        }
        """;

        var service = CreateService();

        // Act - Preview
        var previewResult = await service.PreviewEnrichmentAsync(userId, visaJson);

        // Assert - Preview
        previewResult.IsSuccess.Should().BeTrue();
        var preview = previewResult.Value!;
        preview.SkippedUpcomingCount.Should().Be(1);
        preview.TotalParsedTransactions.Should().Be(2);

        var monthPreview = preview.Months.Should().ContainSingle().Subject;
        monthPreview.StatementTotal.Should().Be(565.92m);
        monthPreview.MatchedSettlement.Should().NotBeNull();
        monthPreview.MatchedSettlement!.TransactionId.Should().Be(bankSettlementTx.Id);
        monthPreview.ConvertSettlementToTransferByDefault.Should().BeTrue();

        var easyParkRow = preview.Rows.First(r => r.Description.Contains("EasyPark"));
        easyParkRow.ProposedCategoryId.Should().Be(transportCat.Id);
        easyParkRow.ProposedSubcategoryId.Should().Be(parkingSub.Id);
        easyParkRow.MatchedRuleName.Should().Be("EasyPark Rule");

        // Act - Apply
        var applyResult = await service.ApplyEnrichmentAsync(
            userId,
            [new VisaSettlementConversion(bankSettlementTx.Id, 2026, 11, 2, 565.92m)],
            preview.Rows.Select(r => new VisaEnrichApplyItem(
                r.Date,
                r.Amount,
                r.Type,
                r.Description,
                r.Notes,
                r.ProposedCategoryId,
                r.ProposedSubcategoryId)).ToList());

        // Assert - Apply
        applyResult.IsSuccess.Should().BeTrue();
        applyResult.Value!.ImportedCount.Should().Be(2);
        applyResult.Value.CategorizedCount.Should().Be(1);
        applyResult.Value.ConvertedSettlementsCount.Should().Be(1);

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var updatedSettlement = await ctx.Transactions.FirstAsync(t => t.Id == bankSettlementTx.Id);
            updatedSettlement.Type.Should().Be(TransactionType.Transfer);
            updatedSettlement.Notes.Should().Contain("Reconciled with Visa 11/2026");

            var allTx = await ctx.Transactions.Where(t => t.UserId == userId).ToListAsync();
            allTx.Should().HaveCount(3);
            allTx.Count(t => t.Type == TransactionType.Expense).Should().Be(2);
        }
    }

    [Fact]
    public async Task PreviewEnrichmentAsync_MarkAsRefundRule_TurnsCardCreditIntoRefundButNotPurchase()
    {
        // Arrange: a returned order credited back on the card, next to the original purchase.
        var userId = "visa-refund-" + Guid.NewGuid();
        var clothing = new Category { UserId = userId, Name = "Clothing", DisplayOrder = 1 };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Categories.Add(clothing);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = userId,
                Name = "Zalando",
                Priority = 1,
                IsEnabled = true,
                MatchField = RuleMatchField.Description,
                MatchType = RuleMatchType.Contains,
                Pattern = "Zalando",
                CategoryId = clothing.Id,
                MarkAsRefund = true
            });
            await ctx.SaveChangesAsync();
        }

        const string visaJson = """
        {
            "data": [
                {
                    "month": "10",
                    "year": "2026",
                    "transactions": [
                        {
                            "amount": 107.95,
                            "destAccount": "Zalando SE Berlin",
                            "operationDate": "2026-10-02T10:00:00.000Z",
                            "typeOperationCode": "D",
                            "isUpcoming": false
                        },
                        {
                            "amount": 49.95,
                            "destAccount": "Zalando SE Berlin",
                            "operationDate": "2026-10-12T10:00:00.000Z",
                            "typeOperationCode": "C",
                            "isUpcoming": false
                        }
                    ]
                }
            ]
        }
        """;

        // Act
        var result = await CreateService().PreviewEnrichmentAsync(userId, visaJson);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var credit = result.Value!.Rows.Single(r => r.Amount == 49.95m);
        credit.Type.Should().Be(TransactionType.Refund);
        credit.ProposedCategoryId.Should().Be(clothing.Id);

        var purchase = result.Value.Rows.Single(r => r.Amount == 107.95m);
        purchase.Type.Should().Be(TransactionType.Expense, "a rule never turns a purchase into a refund");
        purchase.ProposedCategoryId.Should().Be(clothing.Id);
    }

    [Fact]
    public async Task PreviewEnrichmentAsync_FlagsAlreadyImportedVisaItemsAsDuplicates()
    {
        // Arrange
        var userId = "visa-dup-" + Guid.NewGuid();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Transactions.Add(new Transaction
            {
                UserId = userId,
                Date = new DateOnly(2026, 11, 24),
                Amount = 0.78m,
                Description = "EasyPark B.V.B.A easypark.be",
                Type = TransactionType.Expense
            });
            await ctx.SaveChangesAsync();
        }

        const string visaJson = """
        {
            "data": [
                {
                    "id": 0,
                    "month": "11",
                    "year": "2026",
                    "expends": 0.78,
                    "transactions": [
                        {
                            "amount": 0.78,
                            "destAccount": "EasyPark B.V.B.A         easypark.be",
                            "operationDate": "2026-11-24T15:08:51.000Z",
                            "typeOperationCode": "D",
                            "isUpcoming": false
                        }
                    ]
                }
            ]
        }
        """;

        var service = CreateService();

        // Act
        var result = await service.PreviewEnrichmentAsync(userId, visaJson);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var row = result.Value!.Rows.Should().ContainSingle().Subject;
        row.IsDuplicate.Should().BeTrue();
        row.SelectedByDefault.Should().BeFalse();
    }
}
