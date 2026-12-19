# Development Standards & Engineering Lifecycle

## 1. Dependency Injection Lifetimes

All registrations live in `Program.cs`.

| Service Type | Lifetime | Rationale |
|---|---|---|
| `IDbContextFactory<ApplicationDbContext>` (`AddDbContextFactory`) | Singleton factory | Every service method creates its own short-lived context: `await using var context = await _contextFactory.CreateDbContextAsync(ct);`. Never inject `ApplicationDbContext` into our services; only Identity's stores use the scoped context. |
| Parsers (`CsvTransactionParser`, `JsonTransactionParser`, `PayPalActivityParser`, `VisaStatementParser`) | Singleton | Stateless; no database access. |
| Feature services (`TransactionService`, `CategoryService`, `CategoryRuleService`, import/enrichment services, `DashboardService`, ...) | Scoped | One per circuit; each registered against its `I<Name>Service` interface. |
| Shared helpers (`CategoryRuleEvaluator`, `CategoryAssignmentValidator`, `ImportCategoryResolver`, ...) | Not registered | Static classes or classes created per call; see `@agents/standards/dotnet/layers.md` section 3. |
| `TimeProvider` | Singleton (`TimeProvider.System`) | Inject it for "today"/"now" so tests can use `FixedTimeProvider`. |

---

## 2. Result & Operation Outcome Pattern

Do not use exceptions for expected business errors (e.g., category not found, unrecognized CSV delimiter, invalid rule). Return `Result` / `Result<T>` from `Expenses.Common` with a human-readable `ErrorMessage` (the UI shows it as is) and an UPPER_SNAKE `ErrorCode` (tests assert on it). Reuse an existing code for the same situation; the shared category codes are listed in `@agents/standards/dotnet/layers.md` section 3.

```csharp
namespace Expenses.Common;

public sealed record Result<T>
{
    public bool IsSuccess { get; init; }
    public T? Value { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ErrorCode { get; init; }

    public static Result<T> Success(T value) => 
        new() { IsSuccess = true, Value = value };

    public static Result<T> Failure(string errorMessage, string? errorCode = null) => 
        new() { IsSuccess = false, ErrorMessage = errorMessage, ErrorCode = errorCode };
}

public sealed record Result
{
    public bool IsSuccess { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ErrorCode { get; init; }

    public static Result Success() => new() { IsSuccess = true };
    public static Result Failure(string errorMessage, string? errorCode = null) =>
        new() { IsSuccess = false, ErrorMessage = errorMessage, ErrorCode = errorCode };
}
```

---

## 3. Import & Enrichment Pattern

Each source has its own folder (`Services/Csv`, `Json`, `PayPal`, `Visa`) with two parts:

1. **A parser**: `I<Source>Parser` with `Task<Result<<Source>ParseResult>> ParseAsync(<Stream or string> input, CancellationToken ct)`. It only turns the file into rows with per-row errors; no database access. There is no shared generic parser interface, because each parse result carries source-specific fields.
2. **An import or enrichment service** with two steps that the modal calls in order:
   - `PreviewImportAsync` / `PreviewEnrichmentAsync`: parse, apply rules, flag duplicates and list new categories. Writes nothing.
   - `ConfirmImportAsync` / `ApplyEnrichmentAsync`: write the rows the user kept in one `SaveChangesAsync`.

Both steps use the shared helpers instead of their own copies: `CategoryRuleQueries.LoadEnabledAsync` + `CategoryRuleEvaluator`, `ImportDuplicateDetector`, `ImportCategoryResolver`, `TransactionGroupImportResolver` and `ImportText`. Load what you need once per import (no queries inside the row loop).

Adding a new source: copy the shape of the closest existing folder; don't add a new duplicate check, category upsert or truncation.

---

## 4. Feature Implementation Checklist

Before completing any feature or bug fix:
1. **Reuse first**: check the owners table in `@agents/standards/dotnet/layers.md` section 3 before writing a query, validation or calculation another feature already has.
2. **Domain & Data Design**: Define entities, DTOs, and relationships. Put new column limits as public consts on the entity's configuration.
3. **EF Core Migrations**: If models change, create a migration and verify it runs cleanly against SQLite.
4. **Service Logic**: Implement business operations with `Result<T>` behind an `I<Name>Service` interface.
5. **Presentation**: Build or update Blazor Razor components with interactive UI state and validation feedback.
6. **Tests**: Service tests on `SqliteTestDbFixture`, component tests on `BunitTestContext`, DTOs built with `TestData` (see `@agents/standards/dotnet/testing.md`).
7. **Self-Verification**: Run `dotnet build Expenses.sln` and `dotnet test` with zero errors.
