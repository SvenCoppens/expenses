using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Expenses.Services.Backup;
using Expenses.Services.Categories;
using Expenses.Services.Csv;
using Expenses.Services.Dashboard;
using Expenses.Services.Json;
using Expenses.Services.PayPal;
using Expenses.Services.Rules;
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

        // Suppress JSInterop calls by default
        JSInterop.Mode = JSRuntimeMode.Loose;
    }
}
