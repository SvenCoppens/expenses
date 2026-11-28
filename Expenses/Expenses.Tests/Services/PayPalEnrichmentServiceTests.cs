using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.PayPal;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class PayPalEnrichmentServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public PayPalEnrichmentServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private PayPalEnrichmentService CreateService() =>
        new(_fixture.Factory, new PayPalActivityParser(), NullLogger<PayPalEnrichmentService>.Instance);

    [Fact]
    public async Task PreviewAndApplyEnrichmentAsync_MatchesWithin3Days_EnrichesDescriptionAndAppliesCategoryRules()
    {
        // Arrange
        var userId = "pp-user-" + Guid.NewGuid();
        var cashCat = new Category { UserId = userId, Name = "CASH", DisplayOrder = 1 };
        var entertainmentCat = new Category { UserId = userId, Name = "Entertainment", DisplayOrder = 2 };
        var musicSub = new Category { UserId = userId, Name = "Music", ParentCategoryId = entertainmentCat.Id, DisplayOrder = 1 };

        var spotifyBankTx = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 11, 29), // 2 days after PayPal date (2026-11-27)
            Amount = 10.99m,
            Description = "PAYPAL *35314369001",
            Type = TransactionType.Expense,
            CategoryId = cashCat.Id
        };

        var nonPayPalTx = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 11, 27),
            Amount = 10.99m,
            Description = "Local Coffee Shop",
            Type = TransactionType.Expense,
            CategoryId = cashCat.Id
        };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Categories.AddRange(cashCat, entertainmentCat, musicSub);
            ctx.Transactions.AddRange(spotifyBankTx, nonPayPalTx);
            ctx.CategoryRules.Add(new CategoryRule
            {
                UserId = userId,
                Name = "Spotify Rule",
                Priority = 1,
                IsEnabled = true,
                MatchField = RuleMatchField.Recipient,
                MatchType = RuleMatchType.Contains,
                Pattern = "Spotify",
                CategoryId = entertainmentCat.Id,
                SubcategoryId = musicSub.Id
            });
            await ctx.SaveChangesAsync();
        }

        const string payPalCsv = """
            Date,Name,Type,Status,Gross,Item Title
            27/11/2026,"Spotify AB",Subscription Payment,Completed,-10.99,"Spotify Premium"
            """;

        var service = CreateService();

        // Act - Preview
        var previewResult = await service.PreviewEnrichmentAsync(userId, payPalCsv);

        // Assert - Preview
        previewResult.IsSuccess.Should().BeTrue();
        var preview = previewResult.Value!;
        preview.TotalPayPalRecordsParsed.Should().Be(1);
        preview.MatchedRows.Should().ContainSingle();

        var row = preview.MatchedRows[0];
        row.TransactionId.Should().Be(spotifyBankTx.Id);
        row.ProposedDescription.Should().Be("PayPal - Spotify AB");
        row.ProposedCategoryId.Should().Be(entertainmentCat.Id);
        row.ProposedSubcategoryId.Should().Be(musicSub.Id);
        row.MatchedRuleName.Should().Be("Spotify Rule");
        row.ProposedNotes.Should().Contain("Bank: PAYPAL *35314369001");
        row.ProposedNotes.Should().Contain("Item: Spotify Premium");

        // Act - Apply
        var applyResult = await service.ApplyEnrichmentAsync(userId,
        [
            new PayPalEnrichApplyItem(
                row.TransactionId,
                row.ProposedDescription,
                row.ProposedNotes,
                row.ProposedCategoryId,
                row.ProposedSubcategoryId)
        ]);

        // Assert - Apply
        applyResult.IsSuccess.Should().BeTrue();
        applyResult.Value!.EnrichedCount.Should().Be(1);
        applyResult.Value.CategorizedCount.Should().Be(1);

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            var updated = await ctx.Transactions.FirstAsync(t => t.Id == spotifyBankTx.Id);
            updated.Description.Should().Be("PayPal - Spotify AB");
            updated.CategoryId.Should().Be(entertainmentCat.Id);
            updated.SubcategoryId.Should().Be(musicSub.Id);

            var untouched = await ctx.Transactions.FirstAsync(t => t.Id == nonPayPalTx.Id);
            untouched.Description.Should().Be("Local Coffee Shop");
            untouched.CategoryId.Should().Be(cashCat.Id);
        }
    }

    [Fact]
    public async Task PreviewEnrichmentAsync_PerformsOneToOneGreedyMatch_ByClosestDate()
    {
        // Arrange
        var userId = "pp-greedy-" + Guid.NewGuid();
        var txDay1 = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 11, 10),
            Amount = 15.00m,
            Description = "PAYPAL *111",
            Type = TransactionType.Expense
        };
        var txDay2 = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 11, 12),
            Amount = 15.00m,
            Description = "PAYPAL *222",
            Type = TransactionType.Expense
        };

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Transactions.AddRange(txDay1, txDay2);
            await ctx.SaveChangesAsync();
        }

        const string payPalCsv = """
            Date,Name,Type,Status,Gross
            10/11/2026,"Merchant One",Express Checkout Payment,Completed,-15.00
            12/11/2026,"Merchant Two",Express Checkout Payment,Completed,-15.00
            """;

        var service = CreateService();

        // Act
        var result = await service.PreviewEnrichmentAsync(userId, payPalCsv);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.MatchedRows.Should().HaveCount(2);
        result.Value.MatchedRows.First(r => r.TransactionId == txDay1.Id).MerchantName.Should().Be("Merchant One");
        result.Value.MatchedRows.First(r => r.TransactionId == txDay2.Id).MerchantName.Should().Be("Merchant Two");
    }
}
