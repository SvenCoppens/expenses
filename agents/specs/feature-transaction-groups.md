# Feature: Transaction Groups & Refund Rules (Refunds phase 2) - Architecture Plan

Status: **Done** (2026-12-18). Services live in `Services/TransactionGroups/`. The Home "Paid with" any-member rule is built with `feature-dashboard-payment-method-filter.md`.

Tests added after the first test run (2026-12-18; full suite green, 415 tests):
- [x] `DashboardServiceTests`: a group straddling the period boundary (Transaction groups view: existing May/June test; Items view: `..._ItemsView_GroupStraddlingPeriod_...`).
- [x] `MarkAsRefund` applied during JSON import preview (`JsonImportServiceTests`), PayPal enrichment preview and apply (`PayPalEnrichmentServiceTests`) and Visa enrichment preview (`VisaEnrichmentServiceTests`).
- [x] `CategoryTransferServiceTests`: `markAsRefund` round trip, and an older file without the property imports as `false`.
- [x] `JsonImportServiceTests`: `"transactionGroup"` reuses (case-insensitive) or creates groups; Income imports without one.
- [x] Re-importing duplicates leaves existing groups untouched (`CsvImportServiceTests` and `JsonImportServiceTests`).
- [x] bUnit: "Paid with" any-member rule for group rows on Transactions (`TransactionGroupsViewTests`); Home view switch and boundary hint (`DashboardTests`).
- [x] `DatabaseBackupServiceTests`: snapshot and restore with groups, a refund and a `MarkAsRefund` rule.

Builds on `feature-refunds.md` (phase 1: `TransactionType.Refund` and `TransactionTypeExtensions.SpendAmount`).
## 1. User Story

### Description

As a user, I want to **group** related transactions (an evening out, a trip, a renovation) so the expenses and the refunds paid back by others are linked. I want to see a group either as **one item** with its net cost, or as **separate items** in their own categories, on the dashboard and on the Transactions page.

As a user, I want a category rule to **mark an incoming payment as a refund**, so a payback from a known friend automatically becomes a Refund in category Restaurant instead of Income.

Example: "Barcelona trip" = hotel €600 (Travel), flights €400 (Travel), dinners €200 (Restaurant), paybacks from friends €450 (Refunds). Shown as one item it is "Barcelona trip · 5 items · -€750".

### Naming

- One term everywhere: **Transaction group**. UI labels say "Transaction group" / "Transaction groups" (short form in tight spots such as badges and column headers: "Group"), the view switch on Home and Transactions reads "Transaction groups | Items", the page is `/transaction-groups`, and the CSV column / JSON field is `TransactionGroup` / `"transactionGroup"`.
- Code: entity `TransactionGroup`, table `TransactionGroups`, FK `Transaction.TransactionGroupId`, service `ITransactionGroupService`, query parameter `transactionGroupId`. Never use a bare `Group` type name: it collides with LINQ `GroupBy`/`IGrouping` naming in the services.
- The rest of this spec says "group" for short; it always means transaction group.

### Agreed behaviour

| Topic | Decision |
|---|---|
| Membership | A transaction belongs to **at most one** group (`Transaction.TransactionGroupId`, nullable). No many-to-many: a transaction must never count twice. |
| Allowed types | Expense and Refund. Adding an **Income** transaction offers to convert it to a Refund (confirm in UI). Transfers can't be added. |
| Group amount | Not stored. Net = sum of `SpendAmount` over its members (expenses - refunds). |
| Group date | Not stored. The **date of its earliest Expense** member (if there are only refunds: the earliest member). |
| Group category | `CategoryId`/`SubcategoryId` nullable on the group. **Null = derived from the category of the largest Expense member** (computed live, so it follows edits). A value set by the user overrides it. |
| Refund without a category | When added to a group, it gets the group's effective category, so it doesn't show as Uncategorized in the Items view. |
| Empty group | Deleted automatically when its last member is removed or deleted. |
| Delete group | Dissolves it: members get `TransactionGroupId = null`; transactions are **never** deleted. FK `ON DELETE SET NULL`. |
| "Paid with" filter | Any member matches: a group is shown (and counted with its full net) if at least one member was paid with a selected method. Same rule on Transactions and on the Home filter from `feature-dashboard-payment-method-filter.md`. |
| Default view | **Groups** view on both Home and Transactions. Not remembered (no persistence); resets on page load. |

### Two views

A single switch **Transaction groups | Items** on Home and on Transactions. Totals for income, expenses, net saved and savings rate over the **whole selected period** are calculated the same way in both views. Only *where* and *on which date* a group's amount is counted differs.

| | Items view | Transaction groups view (default) |
|---|---|---|
| Category breakdown | Each member in its own (sub)category | Group net counted once in the group's effective (sub)category; members aren't counted separately |
| Date / month | Each member on its own date | Whole group counted on the **group date** (a refund in December for a November dinner lands in November) |
| Period filter | Per member date | A group is in the period if its group date is; all its members count, even those dated outside the period |
| Monthly trends, period comparison | Per member date | Per group date |
| Top merchants | Expense members individually | A group is one entry named after the group, at its net amount (only when net > 0) |
| Largest expenses | Expense members individually | A group is one entry at its net amount |
| Recent transactions | Individual rows | Group shown as one row at the group date |
| Transactions list | Flat rows; members show a group badge (click filters to that group) | One collapsible row "Name · N items · net"; expanding it shows the members |
| Uncategorized count | Per row | Group counts as uncategorized only if its effective category is null |
| Surplus (refunds > expenses) | Per (sub)category, as in phase 1 | A group with negative net: clamped at €0 in its category, surplus reported as in phase 1 |

Because the Transaction groups view moves whole groups to their group date, **period totals can differ between the views when a group straddles the period boundary**. Show a small hint on Home when that happens: "N transaction groups extend beyond this period".

### Filters on the Transactions page (Transaction groups view)

- A group row is shown if **any member** matches the active filters (type, category, payment method, search, date).
- The group row shows the **full net** of the group, e.g. "Barcelona trip · 5 items · -€750".
- When a filter is active and only some members match, the **matching members are listed directly under the group row without expanding it**, each with its own date, description, category, type and **amount**, e.g.:
  ```
  Barcelona trip · 5 items · -€750
     2026-06-03  Tapas bar       Restaurant  -€120.00
     2026-06-05  Paella dinner   Restaurant   -€80.00
     Show all 5 items
  ```
- "Show all N items" (or expanding the row) also shows the non-matching members, dimmed, each with its amount too.
- No filter active, or every member matches: the group row is collapsed as usual and expanding it shows all members with their amounts.
- The summary bar counts each shown group with its full net.
- Items view: filters work on individual rows as today.

### Managing groups

- **Transactions page:** select rows → **"Add to transaction group"**: create a new transaction group (name required) or add to an existing one. A row that is already in another group is moved (confirm).
- **Inline edit:** a "Transaction group" select (None / existing groups / "New transaction group…").
- **Add Transaction modal:** optional "Transaction group" select.
- **New Transaction groups page** (`/transaction-groups`, nav item "Transaction groups"): list with name, date range, item count, net amount and effective category; rename, set or clear the category override, dissolve. The row links to Transactions filtered on that group (`?transactionGroupId=`).

### Phase 2 of refunds: "Mark as refund" rule action

- New nullable/bool column `CategoryRules.MarkAsRefund` (default false).
- Only applies to **incoming** money: when a rule with `MarkAsRefund` matches an **Income** transaction, it sets `Type = Refund` as well as the rule's category/subcategory. On Expense/Transfer matches the flag is ignored (never turn an outflow into a refund).
- `CategoryRules.razor`: a "Mark incoming payments as refund" checkbox; when checked, the type filter is limited to Any/Income. The rule list shows a "→ Refund" badge. The rule tester shows the resulting type.
- Apply it everywhere rules run: JSON import (incl. preview), PayPal and Visa enrichment, and "Apply to Existing Uncategorized". (CSV import does not run rules: a CSV row carries its own category and type.)
- Category/rule JSON transfer (`CategoryTransferService`) exports and imports `markAsRefund`. A missing property in an older file means `false`. Bump `CurrentFormatVersion` only if the importer needs it to stay backward compatible.
- Rules **never** assign groups (groups are ad hoc).

### Imports & exports (must keep working)

- **CSV export** (`CsvExportService`): append a `TransactionGroup` column after `TransactionType` (group name, empty if none). Optionally add `PaymentMethod` too if it isn't exported yet: check first.
- **CSV import** (`CsvTransactionParser` standard format): `TransactionGroup` is an **optional** column; files without it import as today. `ParsedCsvTransaction` gets `string? TransactionGroupName = null`. `CsvImportService` finds an existing group by name (case-insensitive, per user) or creates one, in one batch (no N+1: load the user's groups once).
- **JSON import**: plain format accepts an optional `"transactionGroup"` string (`ParsedJsonTransaction.TransactionGroupName`), handled the same way. Bank API payloads have no group.
- **Round trip:** export → import into an empty user recreates the groups and their membership. Test it.
- **Duplicates:** rows skipped as duplicates by `ImportDuplicateDetector` are left untouched (their group isn't changed). Re-importing a file is safe and doesn't move existing transactions between groups.
- Group category override is **not** in the CSV (it's derived by default). Acceptable loss; document it.
- SQLite snapshot backup/restore covers groups automatically. The restore validation (`INVALID_SCHEMA`) must accept the new table and columns: check `DatabaseBackupService`.

### Acceptance Criteria

- [x] Migration: `TransactionGroups` table (Id, UserId, Name ≤ 100, CategoryId?, SubcategoryId?, Notes?, CreatedAtUtc), `Transactions.TransactionGroupId` nullable FK `ON DELETE SET NULL` with an index, `CategoryRules.MarkAsRefund` bool default false. Group name unique per user (case-insensitive).
- [x] `ITransactionGroupService` (Result pattern, `IDbContextFactory`): create, rename, set category, add/remove members, dissolve, list with computed net/date/effective category. All of it is scoped to the user; adding another user's transaction fails.
- [x] Income → Refund conversion when added to a group, only after confirmation in the UI (service takes an explicit flag).
- [x] `DashboardService` takes a view mode (`Groups` / `Items`) and applies the table above; the totals for both views come from the same `SpendAmount` helper.
- [x] Home: "Transaction groups | Items" switch (default Transaction groups), boundary hint, group entries in merchants/largest/recent, drill-down links that keep working in both views.
- [x] Transactions: switch, collapsible group rows (full net; when filtered, matching members listed under the group row, each with its own amount), group badge in Items view, "Add to transaction group" bulk action, "Transaction group" select in inline edit and Add modal, `transactionGroupId` query parameter.
- [x] Transaction groups page with rename / category override / dissolve.
- [x] "Paid with" filter uses the any-member-matches rule for groups.
- [x] Rule action `MarkAsRefund` as described, in all rule entry points and in the category/rule JSON transfer.
- [x] CSV/JSON import and CSV export handle groups; old files without a group column still import unchanged.

### Non-Functional Requirements

- Monetary values stay `decimal`; all netting lives in services, never in Razor.
- Existing tests keep passing. Note: dashboard numbers only differ from today when groups exist, so existing dashboard tests (no groups) must pass in **both** views.
- Grouping in the dashboard happens on the already-loaded transaction list (one query, plus the members of groups that straddle the period: load those with one extra query, not per group).

## 2. Architecture Overview

| Layer | File | Change |
|---|---|---|
| Models | `Models/Entities/TransactionGroup.cs` (new), `Transaction.cs`, `CategoryRule.cs` | entity, `TransactionGroupId` + nav, `MarkAsRefund` |
| Data | `Data/Configurations/TransactionGroupConfiguration.cs` (new), `TransactionConfiguration.cs`, `CategoryRuleConfiguration.cs`, migration | schema |
| Models | `Models/DTOs/TransactionGroupDtos.cs` (new), `TransactionDtos.cs` (`TransactionGroupId`, `TransactionGroupName` on `TransactionDto`, filter `TransactionGroupId`), `DashboardDtos.cs` (view mode, boundary hint count, group entries) | DTOs |
| Services | `Services/TransactionGroups/` (new): `TransactionGroupService`, `TransactionGroupCalculator`, `TransactionListBuilder`, `TransactionGroupImportResolver`, `TransactionGroupCleanup` | group management, netting, list rows, import lookup |
| Services | `Services/Dashboard/DashboardService.cs` | view mode |
| Services | `Services/Transactions/TransactionService.cs` | group fields, filter, auto-delete empty groups |
| Services | `CategoryRuleEvaluator`, `CategoryRuleService`, `JsonImportService`, `PayPalEnrichmentService`, `VisaEnrichmentService`, `CategoryTransferService` | `MarkAsRefund` |
| Services | `CsvTransactionParser`, `CsvExportService`, `JsonTransactionParser`, `CsvImportService`, `JsonImportService` | group column/field |
| Components | `Home.razor`, `Transactions.razor`, `AddTransactionModal.razor`, `CategoryRules.razor`, `TransactionGroups.razor` (new, `/transaction-groups`), `TransactionGroupViewSwitch.razor` (new), `NavMenu.razor` | UI |

## 3. Tests (xUnit + FluentAssertions, SQLite in-memory, bUnit)

- `TransactionGroupServiceTests`: create/add/remove/dissolve; one group per transaction (move); user isolation; empty group auto-deleted; Income→Refund only with the flag; Transfer rejected; uncategorized refund takes the group category; effective category = largest expense when no override.
- `DashboardServiceTests`: the Barcelona example in both views; a refund in the next month counted in the group date's month (Transaction groups view) vs its own month (Items); a group straddling the period boundary (all members counted in the Transaction groups view, hint count); a group with negative net (clamp + surplus); totals identical in both views when no group straddles the boundary; existing tests run in both modes.
- `TransactionsFilterTests` / bUnit: switch default Transaction groups; collapsed row with net and item count; expand shows each member's amount; filter matches 2 of 5 members → group row with full net and exactly those 2 members listed under it, each with its own amount, without expanding; "Show all 5 items" reveals the other 3 dimmed with their amounts; no filter → collapsed, no members listed; "Paid with" any-member rule; "Add to transaction group" flow; `transactionGroupId` query.
- Rule tests: `MarkAsRefund` turns Income into Refund + category; ignored on Expense; applied during CSV/JSON import, enrichment and "Apply to Existing Uncategorized"; JSON transfer round trip, and an old file without the property.
- Import/export: CSV export contains `TransactionGroup`; export → import round trip recreates groups; a CSV without a `TransactionGroup` column imports as before; JSON `"transactionGroup"`; duplicates leave existing groups untouched.
- Backup: restore validation accepts a snapshot with the new schema.

## 4. Open Questions

1. Should the Transaction groups page show a per-category split of each group (how much of the trip was Travel vs Restaurant)? Nice to have, not required for v1.
