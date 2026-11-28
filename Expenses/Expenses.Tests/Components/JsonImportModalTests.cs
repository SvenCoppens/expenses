using Bunit;
using Expenses.Common;
using Expenses.Components.Shared;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using NSubstitute;

namespace Expenses.Tests.Components;

public class JsonImportModalTests : BunitTestContext
{
    [Fact]
    public void JsonImportModal_Show_DisplaysTextareaAndFileInput()
    {
        // Arrange
        var cut = RenderComponent<JsonImportModal>(p => p
            .Add(x => x.UserId, DefaultUserId));

        // Act
        cut.InvokeAsync(() => cut.Instance.Show());

        // Assert
        cut.Find(".json-import-modal").Should().NotBeNull();
        cut.Find("#json-payload-input").Should().NotBeNull();
        cut.Find("#json-file-input").Should().NotBeNull();
    }

    [Fact]
    public async Task JsonImportModal_PasteAndConfirm_CallsServiceAndInvokesCallback()
    {
        // Arrange
        var stagedNew = new JsonStagedRow(
            Guid.NewGuid(),
            new ParsedJsonTransaction(1, new DateOnly(2026, 11, 27), 42.50m, "Colruyt", TransactionType.Expense, "Food", "Groceries"),
            IsDuplicate: false,
            DuplicateReason: null,
            SelectedByDefault: true);

        var stagedDup = new JsonStagedRow(
            Guid.NewGuid(),
            new ParsedJsonTransaction(2, new DateOnly(2026, 11, 26), 2482.93m, "Salary", TransactionType.Income, "Paycheck"),
            IsDuplicate: true,
            DuplicateReason: "Matches existing transaction",
            SelectedByDefault: false);

        MockJsonImportService
            .PreviewImportAsync(DefaultUserId, Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Result<JsonImportPreviewResult>.Success(new JsonImportPreviewResult(
                [stagedNew, stagedDup],
                ["Food"],
                [])));

        MockJsonImportService
            .ConfirmImportAsync(DefaultUserId, Arg.Any<IReadOnlyList<ParsedJsonTransaction>>(), 2, Arg.Any<CancellationToken>())
            .Returns(Result<JsonImportResult>.Success(new JsonImportResult(1, 1, 1)));

        JsonImportResult? callbackResult = null;
        var cut = RenderComponent<JsonImportModal>(p => p
            .Add(x => x.UserId, DefaultUserId)
            .Add(x => x.OnImportCompleted, r => callbackResult = r));

        await cut.InvokeAsync(() => cut.Instance.Show());

        // Act: Paste JSON and click Preview Import
        await cut.Find("#json-payload-input").InputAsync(new() { Value = "[{\"date\":\"2026-11-27\",\"amount\":42.50,\"description\":\"Colruyt\"}]" });
        await cut.Find("button.btn-primary").ClickAsync(new());

        // Assert staging view
        cut.Markup.Should().Contain("Colruyt");
        cut.Markup.Should().Contain("Salary");
        cut.Markup.Should().Contain("Duplicate");
        cut.Markup.Should().Contain("Confirm Import (1)");

        // Act: Confirm import
        await cut.Find("button.btn-primary").ClickAsync(new());

        // Assert callback invoked and modal closed
        callbackResult.Should().NotBeNull();
        callbackResult!.ImportedCount.Should().Be(1);
        cut.FindAll(".json-import-modal").Should().BeEmpty();
    }

    [Fact]
    public async Task JsonImportModal_PreviewError_DisplaysErrorAlert()
    {
        // Arrange
        MockJsonImportService
            .PreviewImportAsync(DefaultUserId, Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Result<JsonImportPreviewResult>.Failure("Invalid JSON syntax", "INVALID_JSON"));

        var cut = RenderComponent<JsonImportModal>(p => p
            .Add(x => x.UserId, DefaultUserId));

        await cut.InvokeAsync(() => cut.Instance.Show());

        // Act
        await cut.Find("#json-payload-input").InputAsync(new() { Value = "{bad" });
        await cut.Find("button.btn-primary").ClickAsync(new());

        // Assert
        cut.Find(".alert-danger").TextContent.Should().Contain("Invalid JSON syntax");
    }
}
