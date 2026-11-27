using Bunit;
using Expenses.Common;
using Expenses.Components.Shared;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using NSubstitute;

namespace Expenses.Tests.Components;

public class CsvImportModalTests : BunitTestContext
{
    [Fact]
    public void CsvImportModal_Show_DisplaysUploadInput()
    {
        // Arrange
        var cut = RenderComponent<CsvImportModal>(p => p
            .Add(x => x.UserId, DefaultUserId));

        // Act
        cut.InvokeAsync(() => cut.Instance.Show());

        // Assert
        cut.Find(".csv-import-modal").Should().NotBeNull();
        cut.Find("#csv-file-input").Should().NotBeNull();
    }

    [Fact]
    public async Task CsvImportModal_UploadAndConfirm_CallsServiceAndInvokesCallback()
    {
        // Arrange
        var stagedNew = new CsvStagedRow(
            Guid.NewGuid(),
            new ParsedCsvTransaction(5, new DateOnly(2025, 3, 3), 366.15m, "Elektrabel", TransactionType.Expense, "Home"),
            IsDuplicate: false,
            DuplicateReason: null,
            SelectedByDefault: true);

        var stagedDup = new CsvStagedRow(
            Guid.NewGuid(),
            new ParsedCsvTransaction(6, new DateOnly(2025, 2, 28), 2482.93m, "Loon", TransactionType.Income, "Paycheck"),
            IsDuplicate: true,
            DuplicateReason: "Matches existing transaction",
            SelectedByDefault: false);

        MockCsvImportService
            .PreviewImportAsync(DefaultUserId, Arg.Any<Stream>(), "budget.csv", Arg.Any<long?>(), Arg.Any<CancellationToken>())
            .Returns(Result<CsvImportPreviewResult>.Success(new CsvImportPreviewResult(
                CsvImportFormat.SideBySideBudgetSheet,
                [stagedNew, stagedDup],
                ["Home"],
                [])));

        MockCsvImportService
            .ConfirmImportAsync(DefaultUserId, Arg.Any<IReadOnlyList<ParsedCsvTransaction>>(), 2, Arg.Any<CancellationToken>())
            .Returns(Result<CsvImportResult>.Success(new CsvImportResult(1, 1, 1)));

        CsvImportResult? callbackResult = null;
        var cut = RenderComponent<CsvImportModal>(p => p
            .Add(x => x.UserId, DefaultUserId)
            .Add(x => x.OnImportCompleted, r => callbackResult = r));

        await cut.InvokeAsync(() => cut.Instance.Show());

        var inputFile = cut.FindComponent<InputFile>();

        // Act: Upload file
        await cut.InvokeAsync(() => inputFile.UploadFiles(InputFileContent.CreateFromText("dummy", "budget.csv")));

        // Assert staging view
        cut.Markup.Should().Contain("Elektrabel");
        cut.Markup.Should().Contain("Loon");
        cut.Markup.Should().Contain("Duplicate");
        cut.Markup.Should().Contain("Confirm Import (1)");

        // Act: Confirm import
        await cut.Find("button.btn-primary").ClickAsync(new());

        // Assert
        callbackResult.Should().NotBeNull();
        callbackResult!.ImportedCount.Should().Be(1);
        await MockCsvImportService.Received(1).ConfirmImportAsync(
            DefaultUserId,
            Arg.Is<IReadOnlyList<ParsedCsvTransaction>>(list => list.Count == 1 && list[0].Description == "Elektrabel"),
            2,
            Arg.Any<CancellationToken>());
    }
}
