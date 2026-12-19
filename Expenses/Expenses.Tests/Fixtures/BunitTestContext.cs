using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Services.Backup;
using Expenses.Services.Categories;
using Expenses.Services.Csv;
using Expenses.Services.Dashboard;
using Expenses.Services.Insights;
using Expenses.Services.Json;
using Expenses.Services.PayPal;
using Expenses.Services.Rules;
using Expenses.Services.TransactionGroups;
using Expenses.Services.Transactions;
using Expenses.Services.Visa;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Expenses.Tests.Fixtures;

public abstract class BunitTestContext : TestContext
{
    protected TestAuthorizationContext AuthContext { get; }
    protected ICategoryService MockCategoryService { get; }
    protected ICategoryRuleService MockCategoryRuleService { get; }
    protected ICategoryTransferService MockCategoryTransferService { get; }
    protected ITransactionService MockTransactionService { get; }
    protected ICsvImportService MockCsvImportService { get; }
    protected ICsvExportService MockCsvExportService { get; }
    protected IJsonImportService MockJsonImportService { get; }
    protected IPayPalEnrichmentService MockPayPalEnrichmentService { get; }
    protected IVisaEnrichmentService MockVisaEnrichmentService { get; }
    protected IDashboardService MockDashboardService { get; }
    protected IDatabaseBackupService MockDatabaseBackupService { get; }
    protected ITransactionGroupService MockTransactionGroupService { get; }
    protected IInsightsService MockInsightsService { get; }

    public const string DefaultUserId = "test-user-guid-123";

    protected BunitTestContext()
    {
        AuthContext = this.AddTestAuthorization();
        AuthContext.SetAuthorized("testuser@example.com");
        AuthContext.SetClaims(new Claim(ClaimTypes.NameIdentifier, DefaultUserId));

        MockCategoryService = Substitute.For<ICategoryService>();
        MockCategoryRuleService = Substitute.For<ICategoryRuleService>();
        MockCategoryTransferService = Substitute.For<ICategoryTransferService>();
        MockTransactionService = Substitute.For<ITransactionService>();
        MockCsvImportService = Substitute.For<ICsvImportService>();
        MockCsvExportService = Substitute.For<ICsvExportService>();
        MockJsonImportService = Substitute.For<IJsonImportService>();
        MockPayPalEnrichmentService = Substitute.For<IPayPalEnrichmentService>();
        MockVisaEnrichmentService = Substitute.For<IVisaEnrichmentService>();
        MockDashboardService = Substitute.For<IDashboardService>();
        MockDatabaseBackupService = Substitute.For<IDatabaseBackupService>();
        MockTransactionGroupService = Substitute.For<ITransactionGroupService>();
        MockInsightsService = Substitute.For<IInsightsService>();

        // Pages ask for the user's transaction groups; default to none so existing tests behave as before.
        MockTransactionGroupService.GetTransactionGroupsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<TransactionGroupDto>>.Success([]));
        MockTransactionGroupService.GetTransactionGroupsByIdsAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<TransactionGroupDto>>.Success([]));

        // Home shows the "This month" signals card; default to nothing unusual so it stays hidden.
        MockInsightsService.GetSignalsAsync(Arg.Any<string>(), Arg.Any<DateOnly?>(), Arg.Any<DashboardViewMode>(), Arg.Any<CancellationToken>())
            .Returns(Result<InsightSignalsDto>.Success(new InsightSignalsDto(
                new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1), true, DashboardViewMode.TransactionGroups, [], [], [], [], [])));

        Services.AddSingleton(MockCategoryService);
        Services.AddSingleton(MockCategoryRuleService);
        Services.AddSingleton(MockCategoryTransferService);
        Services.AddSingleton(MockTransactionService);
        Services.AddSingleton(MockCsvImportService);
        Services.AddSingleton(MockCsvExportService);
        Services.AddSingleton(MockJsonImportService);
        Services.AddSingleton(MockPayPalEnrichmentService);
        Services.AddSingleton(MockVisaEnrichmentService);
        Services.AddSingleton(MockDashboardService);
        Services.AddSingleton(MockDatabaseBackupService);
        Services.AddSingleton(MockTransactionGroupService);
        Services.AddSingleton(MockInsightsService);

        // Suppress JSInterop calls by default
        JSInterop.Mode = JSRuntimeMode.Loose;
    }
}
