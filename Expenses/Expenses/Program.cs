using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Expenses.Components;
using Expenses.Components.Account;
using Expenses.Data;
using Expenses.Endpoints;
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

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddHubOptions(options =>
    {
        options.MaximumReceiveMessageSize = 6 * 1024 * 1024; // 6 MB to support 5 MB JSON paste + SignalR framing overhead
    });

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.AddAuthorization(options =>
{
    var allowedEmails = builder.Configuration
        .GetSection("Admin:AllowedEmails")
        .Get<string[]>() ?? [];

    options.AddPolicy("AdminOnly", policy =>
        policy.RequireAssertion(context =>
        {
            if (context.User.Identity?.IsAuthenticated != true)
            {
                return false;
            }

            if (context.User.IsInRole("Admin"))
            {
                return true;
            }

            var email = context.User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
                ?? context.User.Identity?.Name;

            return !string.IsNullOrWhiteSpace(email) &&
                   allowedEmails.Contains(email, StringComparer.OrdinalIgnoreCase);
        }));
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ??
                       throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false; // Set to false to allow login without email confirmation

        // --- Password Requirements ---
        options.Password.RequireDigit = false;          // Default: true
        options.Password.RequireLowercase = false;      // Default: true
        options.Password.RequireUppercase = false;      // Default: true
        options.Password.RequireNonAlphanumeric = false; // Default: true
        options.Password.RequiredLength = 6;            // Default: 6
        options.Password.RequiredUniqueChars = 0;       // Default: 1

        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

// Application domain services
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<ICategoryRuleService, CategoryRuleService>();
builder.Services.AddScoped<ICategoryTransferService, CategoryTransferService>();
builder.Services.AddScoped<ITransactionService, TransactionService>();
builder.Services.AddScoped<ITransactionGroupService, TransactionGroupService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IInsightsService, InsightsService>();
builder.Services.AddSingleton<ICsvTransactionParser, CsvTransactionParser>();
builder.Services.AddScoped<ICsvImportService, CsvImportService>();
builder.Services.AddScoped<ICsvExportService, CsvExportService>();
builder.Services.AddScoped<IDatabaseBackupService, DatabaseBackupService>();
builder.Services.AddSingleton<IJsonTransactionParser, JsonTransactionParser>();
builder.Services.AddScoped<IJsonImportService, JsonImportService>();
builder.Services.AddSingleton<IPayPalActivityParser, PayPalActivityParser>();
builder.Services.AddScoped<IPayPalEnrichmentService, PayPalEnrichmentService>();
builder.Services.AddSingleton<IVisaStatementParser, VisaStatementParser>();
builder.Services.AddScoped<IVisaEnrichmentService, VisaEnrichmentService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    // Apply pending EF Core migrations so a fresh or reset SQLite file always has the schema.
    var dbFactory = app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
    await using (var db = await dbFactory.CreateDbContextAsync())
    {
        await db.Database.MigrateAsync();
    }

    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();
app.MapDataBackupEndpoints();

await app.RunAsync();