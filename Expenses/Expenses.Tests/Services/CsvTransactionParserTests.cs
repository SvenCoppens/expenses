using System.Text;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Services.Csv;
using FluentAssertions;

namespace Expenses.Tests.Services;

public class CsvTransactionParserTests
{
    private readonly CsvTransactionParser _parser = new();

    [Fact]
    public async Task ParseAsync_SideBySideBudgetSheet_CommaSeparated_ParsesExpensesAndIncomeAndIgnoresPaymentMethods()
    {
        // Arrange
        const string csv = """
            Change or add categories by updating the Expenses and Income tables in the Summary sheet.,,,,,,,,,,,,
            ,Expenses,,,,,Income,,,,,Payment methods,
            ,,,,,,,,,,,,
            ,Date,Amount,Description,Category,,Date,Amount,Description,Category,,Color,Meaning
            ,3/3/2025,$366.15,Elektrabel jaarafrekening,Home,,28/2/2025,"$2,482.93",Loon,Paycheck,,,Paypal
            """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await _parser.ParseAsync(stream);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.DetectedFormat.Should().Be(CsvImportFormat.SideBySideBudgetSheet);
        result.Value.Warnings.Should().BeEmpty();
        result.Value.Transactions.Should().HaveCount(2);

        var expense = result.Value.Transactions.Single(t => t.Type == TransactionType.Expense);
        expense.Date.Should().Be(new DateOnly(2025, 3, 3));
        expense.Amount.Should().Be(366.15m);
        expense.Description.Should().Be("Elektrabel jaarafrekening");
        expense.CategoryName.Should().Be("Home");

        var income = result.Value.Transactions.Single(t => t.Type == TransactionType.Income);
        income.Date.Should().Be(new DateOnly(2025, 2, 28));
        income.Amount.Should().Be(2482.93m);
        income.Description.Should().Be("Loon");
        income.CategoryName.Should().Be("Paycheck");
    }

    [Fact]
    public async Task ParseAsync_SideBySideBudgetSheet_TabSeparatedWithUnevenRows_ParsesAllNonEmptyBlocks()
    {
        // Arrange
        const string tsv =
            "Change or add categories by updating the Expenses and Income tables in the Summary sheet.\t\t\t\t\t\t\t\t\t\t\t\n" +
            "\tExpenses\t\t\t\t\tIncome\t\t\t\t\tPayment methods\t\n" +
            "\tDate\tAmount\tDescription\tCategory\t\tDate\tAmount\tDescription\tCategory\t\tColor\tMeaning\n" +
            "\t3/3/2025\t$366.15\tElektrabel jaarafrekening\tHome\t\t28/2/2025\t$2,482.93\tLoon\tPaycheck\t\t\tPaypal\n" +
            "\t4/3/2025\t$45.00\tColruyt\tGroceries\t\t\t\t\t\t\t\t\n";

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(tsv));

        // Act
        var result = await _parser.ParseAsync(stream);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.DetectedFormat.Should().Be(CsvImportFormat.SideBySideBudgetSheet);
        result.Value.Transactions.Should().HaveCount(3);
        result.Value.Transactions.Count(t => t.Type == TransactionType.Expense).Should().Be(2);
        result.Value.Transactions.Count(t => t.Type == TransactionType.Income).Should().Be(1);
    }

    [Fact]
    public async Task ParseAsync_StandardSingleTableCsv_SemicolonAndEuropeanAmounts_ParsesCorrectly()
    {
        // Arrange
        const string csv = """
            Date;Amount;Description;Category;Subcategory;TransactionType
            2025-03-01;"€1.234,56";Rent March;Housing;Rent;Expense
            02/03/2025;2500,00;Salary;Income;;Income
            05/03/2025;100.00;Savings Transfer;Savings;;Transfer
            """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await _parser.ParseAsync(stream);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.DetectedFormat.Should().Be(CsvImportFormat.StandardSingleTable);
        result.Value.Transactions.Should().HaveCount(3);

        result.Value.Transactions[0].Amount.Should().Be(1234.56m);
        result.Value.Transactions[0].CategoryName.Should().Be("Housing");
        result.Value.Transactions[0].SubcategoryName.Should().Be("Rent");
        result.Value.Transactions[0].Type.Should().Be(TransactionType.Expense);

        result.Value.Transactions[1].Amount.Should().Be(2500.00m);
        result.Value.Transactions[1].Type.Should().Be(TransactionType.Income);

        result.Value.Transactions[2].Type.Should().Be(TransactionType.Transfer);
    }

    [Fact]
    public async Task ParseAsync_StandardSingleTableCsv_RefundTypeIsCaseInsensitive()
    {
        // Arrange
        const string csv = """
            Date,Amount,Description,Category,Subcategory,TransactionType
            2026-11-12,700.00,Friends pay back,Food,Restaurant,refund
            2026-11-13,25.00,Shop return,Clothing,,REFUND
            """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await _parser.ParseAsync(stream);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Warnings.Should().BeEmpty();
        result.Value.Transactions.Should().HaveCount(2);
        result.Value.Transactions.Should().OnlyContain(t => t.Type == TransactionType.Refund);
        result.Value.Transactions[0].CategoryName.Should().Be("Food");
        result.Value.Transactions[0].SubcategoryName.Should().Be("Restaurant");
    }

    [Fact]
    public async Task ParseAsync_WithMalformedRow_CollectsWarningAndContinues()
    {
        // Arrange
        const string csv = """
            Date,Amount,Description,Category,Subcategory,TransactionType
            2025-03-01,25.50,Coffee,Food,Cafe,Expense
            not-a-date,10.00,Bad Row,Food,,Expense
            2025-03-02,abc,Bad Amount,Food,,Expense
            """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await _parser.ParseAsync(stream);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.Transactions.Should().HaveCount(1);
        result.Value.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task ParseAsync_EmptyFile_ReturnsFailure()
    {
        // Arrange
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("   \n  "));

        // Act
        var result = await _parser.ParseAsync(stream);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("EMPTY_FILE");
    }
}
