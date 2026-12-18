# Feature: Refunds & Reimbursements - Architecture Plan

Status: **Done** (2026-12-18): phase 1 built and all tests pass. Phase 2 shipped as the "Mark as refund" rule action in `feature-transaction-groups.md`.

Decisions taken for the open questions (section 4):
1. Surplus refunds: each category and subcategory is clamped at €0 and its `RefundSurplus` is shown as "Refunds exceeded spending by €X". Breakdown percentages are taken of the sum of the clamped amounts.
2. No `RefundOfTransactionId` link in this version.
3. Phase 2 is specified in `feature-transaction-groups.md` as a "Mark as refund" rule action (Income → Refund only), together with transaction groups. Transaction groups also replace open question 2: in the Transaction groups view a refund counts on the group's date.

## 1. User Story

### Description

As a user, when I pay a shared cost up front (e.g. €800 at a restaurant) and the other people later pay me back (e.g. €700), I want that money to **reduce the spending of the category it belongs to** instead of being counted as income. My dashboard must then show €100 restaurant spending, my income must not be inflated by €700, and my savings rate and monthly averages must stay correct.

The same mechanism covers returned purchases, partial refunds from shops, and health-insurance / mutualiteit paybacks on a Gezondheid cost.

### Current behaviour (why this is needed)

`DashboardService.GetDashboardSummaryAsync` (`Expenses/Expenses/Services/Dashboard/DashboardService.cs`) splits money purely by `TransactionType`:

- `totalIncome` = sum of `Income` transactions; `totalExpenses` = sum of `Expense` transactions; `netSaved = totalIncome - totalExpenses`.
- `BuildCategoryBreakdown`, `BuildTopMerchants`, `LargestExpenses` and the uncategorized count use **Expense transactions only**.
- `BuildMonthlyTrends` and `BuildPeriodComparisonAsync` also only look at Income/Expense.

So a €700 reimbursement recorded as `Income` inflates income by €700 while the restaurant category keeps showing €800. Amounts must be positive (`TransactionService` rejects `<= 0`), so a negative expense is not possible, and marking it `Transfer` removes it from income but leaves the category at €800 (net saved becomes -€800).

| | Today (refund as Income) | Wanted |
|---|---|---|
| Restaurant spending | €800 | €100 |
| Total income | +€700 | unchanged |
| Net saved | -€100 | -€100 |
| Savings rate, category %, monthly averages | distorted | correct |

### Acceptance Criteria

- [x] **New transaction type `Refund`** in `Models/Enums/TransactionType.cs` with value `4` (existing values 1-3 must not change: they are stored as integers in SQLite).
- [x] **A refund carries the category (and optional subcategory) of the expense it pays back.** A refund without a category is allowed and is netted against "Uncategorized".
- [x] **Dashboard netting** (`DashboardService`):
  - `totalExpenses` = sum(Expense) - sum(Refund). It is not clamped per period, but a category's net spend is never shown below €0 in the breakdown (clamp per category at 0; a surplus refund is reported, not hidden - see Open Questions).
  - `totalIncome` excludes refunds; `netSaved`, `SavingsRatePercent`, monthly averages, burn rate and projected monthly expenses use the netted expense total.
  - `BuildCategoryBreakdown`: per category and per subcategory, spend = expenses - refunds.
  - `BuildMonthlyTrends` and `BuildPeriodComparisonAsync`: expenses per month / previous period are netted the same way.
  - `UncategorizedCount` / `UncategorizedAmount` include uncategorized refunds (as a reduction of the amount, counted as rows to review).
  - `BuildTopMerchants` and `LargestExpenses` stay **Expense-only** (a refund is not a merchant you spend at).
- [x] **Transactions page** (`Components/Pages/Transactions.razor`):
  - `Refund` available in the type filter (`_typeFilterOptions`), the inline-edit type select, and `AddTransactionModal`.
  - Badge, amount colour and sign: shown as `+€700.00` with its own badge colour (e.g. `bg-warning-subtle`), see `GetTypeBadgeClass`, `GetAmountClass`, `FormatCurrency`.
  - Summary bar: "Total Expenses" shows the netted value; refunds are not added to "Total Income".
- [x] **Home page** (`Components/Pages/Home.razor`): recent-transactions sign/colour switch (around lines 413-420) handles `Refund`. The category drill-down link (`BuildCategoryTransactionsUrl`, which always adds `type=Expense`) must also include refunds, e.g. `type=Expense&type=Refund`, or drop the type for category links - check how `Transactions.razor` `ApplyQueryParameters` parses `type` first.
- [x] **Imports**:
  - Standard CSV (`CsvTransactionParser`, `TransactionType` column) accepts `Refund` (case-insensitive) and exports it back (`CsvExportService`).
  - JSON: plain-format `"type": "Refund"` is accepted (`JsonTransactionParser.ResolveTransactionType`). Bank API items stay `Income` when `isIncoming` is true; the user turns them into refunds by editing or by a rule (see next item).
- [x] **Category rules** (`CategoryRule`, `CategoryRuleEvaluator`, `CategoryRules.razor`): `TransactionTypeFilter` can be `Refund`. **Phase 2 (optional, ask first):** an optional "Set type to" action on a rule so an incoming payment from a known friend becomes a Refund in category Restaurant automatically. This needs a new nullable column on `CategoryRules` and changes to JSON import preview, PayPal/Visa enrichment and "Apply to Existing Uncategorized".
- [x] **Category/rule JSON transfer** (`CategoryTransferService`): uses `JsonStringEnumConverter`, so `Refund` as a `TransactionTypeFilter` round-trips; add a test.
- [x] **No migration needed for the enum itself** (int column). Only the optional rule action in phase 2 needs one.

### Non-Functional Requirements

- Monetary values stay `decimal`; netting happens in the service, never in Razor components.
- Existing tests that assert totals for Income/Expense/Transfer data must keep passing unchanged (refunds are additive behaviour).
- Keep `IDbContextFactory` usage and the `Result<T>` pattern as in the rest of `Services/`.

## 2. Architecture Overview

### Affected Components / Layers

| Layer | File | Change |
|---|---|---|
| Models | `Models/Enums/TransactionType.cs` | add `Refund = 4` |
| Services | `Services/Dashboard/DashboardService.cs` | netting in totals, breakdown, trends, comparison, uncategorized |
| Services | `Services/Csv/CsvTransactionParser.cs`, `Services/Csv/CsvExportService.cs` | parse/export `Refund` |
| Services | `Services/Json/JsonTransactionParser.cs` | accept `"type": "Refund"` in plain JSON |
| Components | `Pages/Transactions.razor`, `Shared/AddTransactionModal.razor` | type options, badge, sign, summary bar |
| Components | `Pages/Home.razor` | sign/colour, drill-down URLs |
| Components | `Pages/CategoryRules.razor` | `Refund` in the type filter select |
| Tests | `Expenses.Tests/Services/DashboardServiceTests.cs` and others | see below |

### Design notes

- Netting helper: compute a signed amount once, e.g. `static decimal SpendAmount(Transaction t) => t.Type switch { Expense => t.Amount, Refund => -t.Amount, _ => 0m }`, and use it in every expense aggregation so they cannot drift apart.
- Category grouping already uses `CategoryId` (main) and `SubcategoryId`; refunds group the same way.

## 3. Tests (xUnit + FluentAssertions, SQLite in-memory, bUnit)

- `DashboardServiceTests`: the €800 / €700 restaurant example (category €100, income unchanged, net saved -€100, savings rate correct); refund larger than the expense in a period; uncategorized refund; monthly trend netting; previous-period comparison netting.
- `CsvTransactionParserTests` / `JsonTransactionParserTests`: `Refund` parsed; CSV export round-trip.
- `TransactionsFilterTests` / bUnit: `Refund` in the type filter; badge and `+€` formatting; summary bar netting.
- `CategoryTransferServiceTests`: rule with `TransactionTypeFilter = Refund` round-trips.

## 4. Open Questions (decide before or during implementation)

1. **Refund larger than the category's spend in the period** (e.g. paid in November, reimbursed in December): show the category at €0 and the surplus somewhere, or allow a negative category bar? Recommended: clamp the bar at €0 and show a small "refunds exceeded spending by €X" note.
2. **Linking a refund to its original expense** (optional `RefundOfTransactionId`) so the reduction is booked in the expense's month. Not in the first version; add only if month-boundary effects bother the user.
3. Phase 2 rule action "Set type to Refund" - build together with this feature or separately?
