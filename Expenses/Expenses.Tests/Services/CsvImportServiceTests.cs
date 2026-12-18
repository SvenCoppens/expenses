using System.Text;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Csv;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expenses.Tests.Services;

public class CsvImportServiceTests : IClassFixture<SqliteTestDbFixture>
{
    private readonly SqliteTestDbFixture _fixture;

    public CsvImportServiceTests(SqliteTestDbFixture fixture)
    {
        _fixture = fixture;
    }

    private CsvImportService CreateService() =>
        new(_fixture.Factory, new CsvTransactionParser(), NullLogger<CsvImportService>.Instance);

    [Fact]
    public async Task PreviewImportAsync_FlagsDuplicatesWithinOneDayWindow_AndIsolatesByUser()
    {
        // Arrange
        var userA = "csv-user-a-" + Guid.NewGuid();
        var userB = "csv-user-b-" + Guid.NewGuid();

        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userA, UserName = userA, Email = $"{userA}@test.local" });
            ctx.Users.Add(new ApplicationUser { Id = userB, UserName = userB, Email = $"{userB}@test.local" });
            ctx.Categories.Add(new Category { UserId = userA, Name = "Home", DisplayOrder = 1 });
            ctx.Transactions.Add(new Transaction
            {
                UserId = userA,
                Date = new DateOnly(2025, 3, 2), // 1 day before 3/3/2025
                Amount = 366.15m,
                Description = "Elektrabel jaarafrekening",
                Type = TransactionType.Expense
            });
            ctx.Transactions.Add(new Transaction
            {
                UserId = userB, // Different user — must NOT trigger duplicate for User A
                Date = new DateOnly(2025, 2, 28),
                Amount = 2482.93m,
                Description = "Loon",
                Type = TransactionType.Income
            });
            await ctx.SaveChangesAsync();
        }

        const string csv = """
            ,Expenses,,,,,Income,,,,,Payment methods,
            ,Date,Amount,Description,Category,,Date,Amount,Description,Category,,Color,Meaning
            ,3/3/2025,$366.15,Elektrabel jaarafrekening,Home,,28/2/2025,"$2,482.93",Loon,Paycheck,,,Paypal
            """;

        var service = CreateService();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await service.PreviewImportAsync(userA, stream, "budget.csv", stream.Length);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var preview = result.Value!;
        preview.Rows.Should().HaveCount(2);

        var expenseRow = preview.Rows.Single(r => r.Transaction.Type == TransactionType.Expense);
        expenseRow.IsDuplicate.Should().BeTrue();
        expenseRow.SelectedByDefault.Should().BeFalse();

        var incomeRow = preview.Rows.Single(r => r.Transaction.Type == TransactionType.Income);
        incomeRow.IsDuplicate.Should().BeFalse();
        incomeRow.SelectedByDefault.Should().BeTrue();

        // "Home" already exists for userA; only "Paycheck" should be listed to create
        preview.CategoriesToCreate.Should().ContainSingle().Which.Should().Be("Paycheck");
    }

    [Fact]
    public async Task ConfirmImportAsync_AutoCreatesMissingCategories_ReusesExistingCaseInsensitively_AndInsertsTransactions()
    {
        // Arrange
        var userId = "csv-user-commit-" + Guid.NewGuid();

        Guid existingHomeId;
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            var home = new Category { UserId = userId, Name = "Home", DisplayOrder = 1 };
            ctx.Categories.Add(home);
            await ctx.SaveChangesAsync();
            existingHomeId = home.Id;
        }

        var selected = new List<ParsedCsvTransaction>
        {
            new(5, new DateOnly(2025, 3, 3), 366.15m, "Elektrabel jaarafrekening", TransactionType.Expense, "home"),
            new(5, new DateOnly(2025, 2, 28), 2482.93m, "Loon", TransactionType.Income, "Paycheck")
        };

        var service = CreateService();

        // Act
        var result = await service.ConfirmImportAsync(userId, selected, totalParsedCount: 2);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.ImportedCount.Should().Be(2);
        result.Value.CreatedCategoriesCount.Should().Be(1);
        result.Value.SkippedCount.Should().Be(0);

        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var categories = await verifyCtx.Categories.Where(c => c.UserId == userId).ToListAsync();
        categories.Should().HaveCount(2);

        var transactions = await verifyCtx.Transactions.Where(t => t.UserId == userId).ToListAsync();
        transactions.Should().HaveCount(2);
        transactions.Single(t => t.Type == TransactionType.Expense).CategoryId.Should().Be(existingHomeId);
        transactions.Single(t => t.Type == TransactionType.Income).CategoryId.Should().NotBeNull();
    }

    [Fact]
    public async Task ConfirmImportAsync_StoresPaymentMethodPerRow_DefaultingToBank()
    {
        // Arrange
        var userId = "csv-user-pm-" + Guid.NewGuid();
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            await ctx.SaveChangesAsync();
        }

        var selected = new List<ParsedCsvTransaction>
        {
            new(2, new DateOnly(2026, 11, 3), 9.80m, "Colruyt", TransactionType.Expense, PaymentMethod: PaymentMethod.MealVouchers),
            new(3, new DateOnly(2026, 11, 4), 40m, "Elektrabel", TransactionType.Expense)
        };

        // Act
        var result = await CreateService().ConfirmImportAsync(userId, selected, totalParsedCount: 2);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var transactions = await verifyCtx.Transactions.Where(t => t.UserId == userId).ToListAsync();
        transactions.Single(t => t.Description == "Colruyt").PaymentMethod.Should().Be(PaymentMethod.MealVouchers);
        transactions.Single(t => t.Description == "Elektrabel").PaymentMethod.Should().Be(PaymentMethod.Bank);
    }

    [Fact]
    public async Task PreviewImportAsync_InvalidFileExtension_ReturnsFailure()
    {
        // Arrange
        var service = CreateService();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("test"));

        // Act
        var result = await service.PreviewImportAsync("user-1", stream, "budget.xlsx", 4);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_FILE_TYPE");
    }
}
