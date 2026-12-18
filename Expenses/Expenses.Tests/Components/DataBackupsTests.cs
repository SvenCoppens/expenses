using Bunit;
using Expenses.Common;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

public sealed class DataBackupsTests : BunitTestContext
{
    [Fact]
    public void DataBackups_RegularUser_ShowsCsvExportAndHidesAdminSnapshotCard()
    {
        // Default test user has no AdminOnly policy
        var cut = RenderComponent<DataBackups>();

        var csvLink = cut.Find("[data-testid='csv-export-link']");
        csvLink.GetAttribute("href").Should().Be("/api/data/export/csv");

        cut.FindAll("[data-testid='admin-snapshot-card']").Should().BeEmpty();
        cut.FindAll("[data-testid='snapshot-download-link']").Should().BeEmpty();
        cut.FindAll("[data-testid='restore-snapshot-btn']").Should().BeEmpty();
    }

    [Fact]
    public void DataBackups_AdminUser_ShowsCsvExportAndAdminSnapshotCard()
    {
        AuthContext.SetPolicies("AdminOnly");

        var cut = RenderComponent<DataBackups>();

        var csvLink = cut.Find("[data-testid='csv-export-link']");
        csvLink.GetAttribute("href").Should().Be("/api/data/export/csv");

        cut.FindAll("[data-testid='admin-snapshot-card']").Should().ContainSingle();
        var snapshotLink = cut.Find("[data-testid='snapshot-download-link']");
        snapshotLink.GetAttribute("href").Should().Be("/api/data/backup/snapshot");

        var restoreBtn = cut.Find("[data-testid='restore-snapshot-btn']");
        restoreBtn.HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void DataBackups_SettingExportDates_UpdatesCsvExportHref()
    {
        var cut = RenderComponent<DataBackups>();

        cut.Find("#export-start-date").Change("2026-11-01");
        cut.Find("#export-end-date").Change("2026-11-30");

        var csvLink = cut.Find("[data-testid='csv-export-link']");
        csvLink.GetAttribute("href").Should().Be("/api/data/export/csv?startDate=2026-11-01&endDate=2026-11-30");
    }

    [Fact]
    public void DataBackups_RegularUser_ShowsCategoryTransferCard()
    {
        var cut = RenderComponent<DataBackups>();

        cut.FindAll("[data-testid='category-transfer-card']").Should().ContainSingle();
        cut.Find("[data-testid='categories-export-link']").GetAttribute("href").Should().Be("/api/data/export/categories");
        cut.Find("[data-testid='categories-import-btn']").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public async Task DataBackups_ImportCategories_CallsServiceAndShowsSummary()
    {
        // Arrange
        MockCategoryTransferService
            .ImportAsync(DefaultUserId, Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryTransferImportSummary>.Success(new CategoryTransferImportSummary(3, 4, 1, 5, 2)));

        var cut = RenderComponent<DataBackups>();
        var inputFile = cut.FindComponent<InputFile>();

        // Act
        await cut.InvokeAsync(() => inputFile.UploadFiles(InputFileContent.CreateFromText("{}", "categories.json")));
        cut.Find("[data-testid='selected-categories-file-info']").TextContent.Should().Contain("categories.json");
        await cut.Find("[data-testid='categories-import-btn']").ClickAsync(new());

        // Assert
        await MockCategoryTransferService.Received(1).ImportAsync(DefaultUserId, Arg.Any<Stream>(), Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("3 categories and 4 subcategories added");
            cut.Markup.Should().Contain("5 rules added, 2 rules skipped");
        });
    }

    [Fact]
    public async Task DataBackups_ImportCategoriesFailure_ShowsError()
    {
        // Arrange
        MockCategoryTransferService
            .ImportAsync(DefaultUserId, Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(Result<CategoryTransferImportSummary>.Failure("Rule 'Bus' refers to category 'Transport'", "UNKNOWN_CATEGORY"));

        var cut = RenderComponent<DataBackups>();
        var inputFile = cut.FindComponent<InputFile>();

        // Act
        await cut.InvokeAsync(() => inputFile.UploadFiles(InputFileContent.CreateFromText("{}", "categories.json")));
        await cut.Find("[data-testid='categories-import-btn']").ClickAsync(new());

        // Assert
        cut.WaitForAssertion(() => cut.Find(".alert-danger").TextContent.Should().Contain("Rule 'Bus' refers to category 'Transport'"));
    }
}
