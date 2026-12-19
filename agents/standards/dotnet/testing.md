# Testing Standards & Verification Guidelines

## 1. Test Stack

- **Framework**: xUnit (`net10.0`), project `Expenses/Expenses.Tests` (`InternalsVisibleTo` is set, so `internal` helpers are testable).
- **Assertions**: FluentAssertions.
- **Mocking**: NSubstitute.
- **Components**: bUnit.
- **Database**: SQLite in-memory through `SqliteTestDbFixture` (never the EF Core in-memory provider, so SQLite's SQL dialect is exercised).

Layout: `Services/` for service and helper tests, `Components/` for page and modal tests, `Fixtures/` for shared test infrastructure, `Integration/` for end-to-end UI flows.

---

## 2. Shared Fixtures (use these, don't hand-roll)

| Fixture | Use for |
|---|---|
| `SqliteTestDbFixture` | Service tests: `IClassFixture<SqliteTestDbFixture>`, then `new XService(_fixture.Factory, NullLogger<XService>.Instance)`. The database is shared by the class's tests, so every test seeds its **own user** (`var userId = "feature-" + Guid.NewGuid();` plus an `ApplicationUser` row) and only queries that user's data. |
| `BunitTestContext` | Component tests: derive from it. It signs in `DefaultUserId` and registers an NSubstitute mock for every service interface (`MockTransactionService`, `MockCategoryService`, ...). Stub with `.Returns(Result<...>.Success(...))`. |
| `TestData` | Building `CategoryDto` / `TransactionDto` in tests: `TestData.Category("Food", color: "#059669")`, `TestData.Transaction("Lunch", 9m, new DateOnly(2026, 5, 4), TransactionType.Expense, categoryId: foodId, categoryName: "Food")`. Name only the fields the test is about; set anything else with `with { }`. Don't call the positional DTO constructors directly: when a DTO gains a field, only `TestData` should change. |
| `TestRules` | Rule conditions: `TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "COLRUYT")`. |
| `FixedTimeProvider` | Any service that takes a `TimeProvider` ("today", "this month"): `new FixedTimeProvider(new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero))`. |

The fixture creates the schema with `EnsureCreated`, so migrations (including data migrations) are not exercised by tests.

---

## 3. AAA Pattern (Arrange, Act, Assert)

Every test has `// Arrange`, `// Act`, `// Assert` sections, named `Subject_Condition_ExpectedOutcome`:

```csharp
[Fact]
public async Task CreateRuleAsync_WithSubcategoryAsMainCategory_ReturnsNotAMainCategory()
{
    // Arrange
    var userId = "rule-" + Guid.NewGuid();
    var food = new Category { UserId = userId, Name = "Food", DisplayOrder = 1 };
    var groceries = new Category { UserId = userId, Name = "Groceries", ParentCategory = food, DisplayOrder = 1 };
    await using (var ctx = await _fixture.Factory.CreateDbContextAsync())
    {
        ctx.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@test.local" });
        ctx.Categories.AddRange(food, groceries);
        await ctx.SaveChangesAsync();
    }

    // Act
    var result = await CreateService().CreateRuleAsync(userId, new CreateCategoryRuleRequest(
        "Colruyt", TestRules.Include(RuleMatchField.Description, RuleMatchType.Contains, "COLRUYT"), groceries.Id));

    // Assert
    result.IsSuccess.Should().BeFalse();
    result.ErrorCode.Should().Be("NOT_A_MAIN_CATEGORY");
}
```

Assert on `ErrorCode`, not on the message text, unless the test is about the message.

---

## 4. Scenarios Worth Covering

- **Parsers**: delimiters (comma vs semicolon), decimal separators (`.` vs `,`), currency symbols, missing optional columns, invalid rows reported per row.
- **Imports/enrichment**: preview writes nothing; confirm reuses existing categories and groups case-insensitively; duplicates within `ImportDuplicateDetector.WindowDays`; text truncated to the column limits.
- **Rules**: priority order, include/exclude conditions, transaction-type filter, disabled rules ignored.
- **Category assignment**: the `CategoryAssignmentValidator` codes, other users' categories reported as not found.
- **Analytics**: groups vs items view, refunds netted against expenses, month boundaries with `FixedTimeProvider`.
