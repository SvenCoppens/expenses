using Bunit;
using Expenses.Components.Pages;
using Expenses.Tests.Fixtures;
using FluentAssertions;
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
}
