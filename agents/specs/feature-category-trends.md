# Feature: Category Trends & Comparison (Insights page) - Architecture Plan

Status: **Done** 2026-12-18 (build and tests green)

Implementation notes:
- `Services/Insights/SpendingEntryBuilder.cs` holds the "Transaction groups | Items" entry logic moved out of `DashboardService`; `MonthlySpendingCalculator` turns those entries into net spend per (month, category, subcategory). The dashboard uses both (its monthly figures come from the calculator), so a month's numbers match on both pages.
- "History" starts at the user's first transaction (one scalar query): months before it show "–", are left out of the baseline, and make last-year / previous-12-months comparisons "–" instead of a misleading €0. Months without spending in a category, after that, count as €0 in its median.
- Cells are shaded against the row's baseline for the selected month; the current (in-progress) month is never shaded.
- No `subcategoryId` query parameter was needed: `Transactions.razor`'s `categoryId` already accepts a subcategory id. The "General" row links to its main category.
- `CategoryColorResolver` (Services/Categories) is shared by the dashboard and Insights. `TimeProvider` is registered for "today".

Decisions taken with the user:
1. "Normal spending" for a category = the **median of its previous 6 completed months**. Same month last year is shown next to it for seasonal costs.
2. Findings live on a new **Insights page** (tabs: Trends, Outliers, Recurring payments). This spec creates the page and the Trends tab; `feature-outliers.md` and `feature-recurring-payments.md` add their tabs. Home gets a short summary card in `feature-outliers.md`.

Depends on: `feature-fixed-variable-costs.md` (essential/discretionary subtotal rows, via `SpendingNecessityResolver`). Can be built without it if needed: then leave the subtotal rows out and add them when #2 lands.

## 1. User Story

### Description

As a user, I want to see each category's spending month by month and compared with what is normal for me, so I can spot where spending is drifting up (Restaurant from €150 to €280 over a year) and compare months and years.

### Background (already built)

- `DashboardService` computes one period: totals, `BuildCategoryBreakdown` (net per category/subcategory, clamped at €0 with `RefundSurplus`), `BuildMonthlyTrends` (income/expenses per month), and Transaction groups / Items view handling in `ApplyTransactionGroupsAsync` (a group counts in full on its group date, in its effective category).
- `Transactions.razor` accepts `startDate`, `endDate`, `categoryId`, `uncategorized`, `type`, `transactionGroupId` query parameters (drill-down target).
- No chart library is used; Home renders lists and CSS bars.

### Agreed behaviour

| Topic | Decision |
|---|---|
| Unit | Net spend per category per calendar month (Expense - Refund via `SpendAmount`), main categories with expandable subcategories. Uncategorized is its own row. |
| Clamping | A category-month with more refunds than expenses shows €0 and its surplus in a tooltip (same rule as the dashboard). |
| View mode | Same "Transaction groups \| Items" switch and semantics as Home (default Transaction groups). |
| Selected month | Defaults to the **last completed month**. The current month can be selected and is marked "in progress" (no pro-rating in the table). |
| Baseline | Median of the 6 completed months before the selected month. Needs at least 3 of those months with any data for that category; otherwise "-". |
| Comparisons per category | selected month; baseline; difference € and % vs baseline; same month last year; year-to-date vs same period last year; last 12 months vs the 12 before. |
| Table | Category × month for the last 12 months (6/12/24 selectable), totals row, essential and discretionary subtotal rows. Cells shaded against the category's own baseline: below = green tint, within ±15% = neutral, above = red tint, stronger with the size of the difference. |
| Sorting | Default: largest increase vs baseline (€) first. Also by total of the selected month, or by name. |
| Drill-down | A cell links to Transactions filtered on that category (or subcategory) and month. |

### Acceptance Criteria

- [x] Shared monthly aggregation extracted from `DashboardService` into `Services/Insights/MonthlySpendingCalculator.cs` (or similar): input = transactions + view mode, output = net spend per (month, category, subcategory) with surplus. `DashboardService` and this feature use the same code, so numbers match the dashboard for the same month.
- [x] `IInsightsService.GetCategoryTrendsAsync(userId, selectedMonth, monthCount, viewMode)` returns rows (category, subcategories, per-month amounts, baseline, deltas, same month last year, YTD vs last YTD, 12 vs previous 12) and the totals / essential / discretionary rows. One query for the needed date range (selected month back 24 months, to have last year's data) plus the group-member query from the groups logic.
- [x] `Components/Pages/Insights.razor` at `/insights` with tabs (Trends active; Outliers and Recurring payments tabs added by their specs), nav item "Insights" in `NavMenu.razor`.
- [x] Trends tab: month selector, period length (6/12/24), view switch (`TransactionGroupViewSwitch`), sort select, the table with shading, expandable subcategories, an "in progress" marker on the current month, "-" when there's no baseline.
- [x] Drill-down URLs to `Transactions` use the existing query parameters (`categoryId`, `startDate`, `endDate`; subcategory: check `Transactions.razor` `ApplyQueryParameters` and add a `subcategoryId` parameter if missing).

### Non-Functional Requirements

- Aggregation in services; the component only renders.
- Monetary values `decimal`; medians computed on `decimal`.
- One page load = one transactions query (+ group members); no per-category queries.

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Services | `Services/Insights/MonthlySpendingCalculator.cs` (new), `Services/Insights/IInsightsService.cs` + `InsightsService.cs` (new), `Services/Dashboard/DashboardService.cs` (use the shared calculator) | aggregation, trends |
| Models | `Models/DTOs/InsightsDtos.cs` (new) | trend rows |
| Components | `Pages/Insights.razor` (new), `Layout/NavMenu.razor`, possibly `Pages/Transactions.razor` (`subcategoryId` query) | page, nav, drill-down |
| Program | `Program.cs` | register `IInsightsService` |

## 3. Tests

- `MonthlySpendingCalculatorTests`: net per month and category; refund reduces; clamping + surplus; Transaction groups view moves a group to its group date; Items view per member date.
- `InsightsServiceTests`: median of 6 months (odd/even counts, a one-off big month doesn't move it much); fewer than 3 months → no baseline; same month last year; YTD vs last YTD; 12 vs previous 12; current month flagged in progress; uncategorized row; numbers equal `DashboardService` for the same month.
- `DashboardServiceTests` keep passing after the extraction.
- bUnit `InsightsTrendsTests`: default month = last completed; sort by increase; shading class per cell; drill-down URL; switching view re-queries.

## 4. Open Questions

1. A small inline sparkline per row (CSS/SVG, no library)? Nice to have; not required for v1.
2. Compare two arbitrary months or years side by side (e.g. "2025 vs 2026")? The YTD and 12-vs-12 columns cover most of it; add later if needed.
