# Feature: Budgets per Category - Architecture Plan

Status: **Planned** (spec agreed 2026-12-18, not started)

Decisions taken with the user:
1. **Monthly budgets per main category.** Irregular yearly costs (insurance) are budgeted as a monthly share; a year-to-date column keeps them readable.

Depends on: `feature-category-trends.md` (`MonthlySpendingCalculator`, baseline for budget suggestions). Does **not** depend on `feature-fixed-variable-costs.md` (essential vs. discretionary): the projection uses each category's own history instead of a fixed/variable flag (decided 2026-12-18).

## 1. User Story

### Description

As a user, I want to set a monthly budget per main category, see during the month how I'm doing and where I'll probably end, and look back at past months against their budget, so I can steer my spending instead of only reviewing it afterwards.

### Agreed behaviour

| Topic | Decision |
|---|---|
| Scope | One monthly amount per **main** category. Subcategories count towards their main category. Uncategorized spending is shown separately (never budgeted). |
| History | A budget has a **valid-from month**. Changing it from March on keeps January and February judged against the old amount. Entity `CategoryBudget` (Id, UserId, CategoryId, MonthlyAmount `decimal`, ValidFromMonth `DateOnly` = first of month, CreatedAtUtc), unique (UserId, CategoryId, ValidFromMonth). The budget for a month = the row with the latest ValidFromMonth ≤ that month. "No budget from month X" = a row with amount null (or a separate flag), so a budget can be stopped. |
| Spending measured | Net spend (Expense - Refund) per main category per month from `MonthlySpendingCalculator`, same view mode switch as Home (default Transaction groups). |
| Progress colours | < 80% green, 80-100% amber, > 100% red. |
| Projection (current month only) | Per category, from its own history: projection = spent so far + the **median "rest of month"** of the 6 completed months before (for each of those months: month total - spent up to the same day, day clipped to that month's length). Rent paid on the 1st then adds €0, groceries add their usual remainder. Fewer than 3 history months with data: fall back to spent so far ÷ elapsed days × days in month. Shown as "on track for €X". |
| Year to date | Per category: budget × months so far this year vs net spend this year. Handles yearly bills (a €600 insurance with a €50/month budget is red in its month but on track year to date). |
| Suggestions | "Suggest budgets" fills empty budgets with the 6-month median from the trends feature, rounded up to €5 (< €100) or €10 (≥ €100); the user reviews and saves. |
| Category deleted | Its budgets are deleted (cascade). Moving a main category under another: its budgets are removed (subcategories have no budget) after a confirmation that says so. |

### Acceptance Criteria

- [ ] Entity, configuration and migration for `CategoryBudget`; cascade delete with the category.
- [ ] `IBudgetService`: get budgets for a month, set/stop a budget from a month, suggest budgets, budget overview for a month (per category: budget, spent, remaining, percentage, projection for the current month, YTD budget vs YTD spent; totals; uncategorized spend). Result pattern, user-scoped, rejects subcategories and negative amounts.
- [ ] `Components/Pages/Budgets.razor` at `/budgets`, nav item "Budgets": month selector (default current month), view switch, list of main categories with budget input, progress bar, remaining, projection, YTD columns; categories without a budget listed below with their spend and a "Set budget" action; totals row (budgeted categories) and an "unbudgeted spending" line.
- [ ] Home: a "Budgets" card with total budget vs spent this month, the categories over or projected over budget (max 3), and a link to `/budgets`; hidden when no budgets are set.
- [ ] Category transfer (`CategoryTransferService`): budgets are **not** exported in v1 (see open question 2).

### Non-Functional Requirements

- All calculations in `BudgetService` (and the shared calculator); Razor only renders.
- One spending query per page load, as in the trends feature. The projection needs spend per day for the 6 history months; take it from the same query (the calculator's monthly output is not enough).

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Models | `Models/Entities/CategoryBudget.cs` (new), `Models/DTOs/BudgetDtos.cs` (new) | entity, DTOs |
| Data | configuration + migration, `ApplicationDbContext` | table |
| Services | `Services/Budgets/IBudgetService.cs` + `BudgetService.cs` (new), `Services/Categories/CategoryService.cs` (move/delete effects) | budgets |
| Components | `Pages/Budgets.razor` (new), `Pages/Home.razor` (card), `Layout/NavMenu.razor`, `Pages/Categories.razor` (move confirmation text) | UI |
| Program | `Program.cs` | register `IBudgetService` |

## 3. Tests

- `BudgetServiceTests`: budget for a month picks the latest valid-from; stopping a budget; subcategory rejected; overview numbers (net spend with a refund, uncategorized separate); projection mid-month (a category paid on the 1st projects to what's spent; a steady category adds its usual remainder; fallback to daily pace with fewer than 3 history months); YTD; suggestions rounding; user isolation; cascade on category delete; move main under another removes budgets.
- bUnit `BudgetsTests`: progress colour thresholds; setting a budget calls the service with the selected month; suggestions fill only empty budgets; Home card hidden without budgets and shows over-budget categories.

## 4. Open Questions

1. Roll over unspent budget to the next month? Not in v1 (the YTD column shows the cumulative picture).
2. Include budgets in the category & rule JSON export? Recommended later, once the budget model has settled.
3. Alerts (a toast or Home banner at 80% / 100%)? The Home card covers it for now.
