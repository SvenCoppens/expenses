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
        categories.Single(c => c.Id != existingHomeId).Necessity.Should().Be(SpendingNecessity.Discretionary, "a created main category always carries a value");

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
    public async Task ConfirmImportAsync_TransactionGroupColumn_ReusesExistingGroupAndCreatesMissingOne()
    {
        // Arrange
        var userId = "csv-user-groups-" + Guid.NewGuid();
        Guid existingGroupId;
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            var existing = new TransactionGroup { UserId = userId, Name = "Barcelona" };
            ctx.TransactionGroups.Add(existing);
            await ctx.SaveChangesAsync();
            existingGroupId = existing.Id;
        }

        var selected = new List<ParsedCsvTransaction>
        {
            new(2, new DateOnly(2026, 5, 2), 400m, "Hotel", TransactionType.Expense, TransactionGroupName: "barcelona"),
            new(3, new DateOnly(2026, 6, 3), 60m, "Payback", TransactionType.Refund, TransactionGroupName: "Barcelona"),
            new(4, new DateOnly(2026, 7, 1), 30m, "Bowling", TransactionType.Expense, TransactionGroupName: "Evening out"),
            // Income and transfers can't be in a group: imported without one.
            new(5, new DateOnly(2026, 7, 1), 15m, "Tikkie", TransactionType.Income, TransactionGroupName: "Evening out"),
            new(6, new DateOnly(2026, 7, 2), 9m, "Lunch", TransactionType.Expense)
        };

        // Act
        var result = await CreateService().ConfirmImportAsync(userId, selected, totalParsedCount: 5);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.ImportedCount.Should().Be(5);

        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var groups = await verifyCtx.TransactionGroups.Where(g => g.UserId == userId).ToListAsync();
        groups.Should().HaveCount(2);
        var eveningOut = groups.Single(g => g.Name == "Evening out");

        var transactions = await verifyCtx.Transactions.Where(t => t.UserId == userId).ToListAsync();
        transactions.Single(t => t.Description == "Hotel").TransactionGroupId.Should().Be(existingGroupId);
        transactions.Single(t => t.Description == "Payback").TransactionGroupId.Should().Be(existingGroupId);
        transactions.Single(t => t.Description == "Bowling").TransactionGroupId.Should().Be(eveningOut.Id);
        transactions.Single(t => t.Description == "Tikkie").TransactionGroupId.Should().BeNull();
        transactions.Single(t => t.Description == "Lunch").TransactionGroupId.Should().BeNull();
    }

    [Fact]
    public async Task PreviewAndConfirm_DuplicateRowWithOtherGroup_LeavesExistingTransactionInItsGroup()
    {
        // Arrange: the transaction already exists in "Weekend Ghent"; the file puts it in "Weekend Bruges".
        var userId = "csv-user-dupgroup-" + Guid.NewGuid();
        var ghent = new TransactionGroup { UserId = userId, Name = "Weekend Ghent" };
        var existing = new Transaction
        {
            UserId = userId,
            Date = new DateOnly(2026, 8, 10),
            Amount = 95m,
            Description = "Hotel",
            Type = TransactionType.Expense,
            TransactionGroup = ghent
        };
        await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
        {
            ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
            ctx.Transactions.Add(existing);
            await ctx.SaveChangesAsync();
        }

        const string csv = """
            Date,Amount,Description,Category,Subcategory,TransactionType,TransactionGroup
            2026-08-10,95.00,Hotel,,,Expense,Weekend Bruges
            2026-08-11,30.00,Museum,,,Expense,Weekend Ghent
            """;

        var service = CreateService();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act: import what the preview selects by default.
        var preview = await service.PreviewImportAsync(userId, stream, "export.csv", stream.Length);
        preview.IsSuccess.Should().BeTrue(preview.ErrorMessage);
        preview.Value!.Rows.Single(r => r.Transaction.Description == "Hotel").IsDuplicate.Should().BeTrue();
        var selected = preview.Value.Rows.Where(r => r.SelectedByDefault).Select(r => r.Transaction).ToList();
        var result = await service.ConfirmImportAsync(userId, selected, totalParsedCount: 2);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await using var verifyCtx = await _fixture.Factory.CreateDbContextAsync();
        var hotel = await verifyCtx.Transactions.SingleAsync(t => t.UserId == userId && t.Description == "Hotel");
        hotel.Id.Should().Be(existing.Id);
        hotel.TransactionGroupId.Should().Be(ghent.Id);

        var museum = await verifyCtx.Transactions.SingleAsync(t => t.UserId == userId && t.Description == "Museum");
        museum.TransactionGroupId.Should().Be(ghent.Id);

        (await verifyCtx.TransactionGroups.AnyAsync(g => g.UserId == userId && g.Name == "Weekend Bruges"))
            .Should().BeFalse("a skipped duplicate must not create its group");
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
