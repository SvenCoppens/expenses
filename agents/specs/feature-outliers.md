# Feature: Outliers & Signals - Architecture Plan

Status: **Done** (spec agreed 2026-12-18, rescoped to categories only and implemented 2026-12-19; build and tests green)

Decisions taken with the user:
1. Baseline = median of the previous 6 completed months (same as `feature-category-trends.md`).
2. Signals show on the **Insights page** ("Outliers" tab) and as a short **"This month" card on Home** with the top 3, linking to the tab.
3. **Category only** (2026-12-19): every signal is measured against categories, never against a merchant. Bank descriptions change over time (prefixes, timestamps, branch names), so a text-based `MerchantKey` would silently split one merchant in two. "New merchant" and "price increase" move to `feature-recurring-payments.md`, together with the question of how to recognise one payee (a `MerchantKey` or the category rule that matched; see the multi-pattern rules step in `NEXT_STEPS.md`).
4. "Unusual transaction" means an unusually large purchase for its category (a budgeting signal), not fraud detection.

Depends on: `feature-category-trends.md` (Insights page, `MonthlySpendingCalculator`, baseline).

## 1. User Story

### Description

As a user, I want the app to point out what is unusual this month (a category far above normal, a purchase much bigger than what I usually spend in that category) instead of me having to look for it.

### Signals

| Signal | Rule (v1 thresholds, in `InsightThresholds`) | Shown as |
|---|---|---|
| Category spike | Spend in the month > baseline × 1.4 **and** at least €25 above it; the baseline needs ≥ 3 months with data (same baseline as the Trends tab). Main categories and Uncategorized; a subcategory only when its main category isn't itself flagged. | "Restaurant: €280, usually €150 (+87%)" |
| Category drop (positive) | Spend < baseline × 0.6 and at least €25 below; completed months only. Same main/subcategory rule. | "Kleding: €20, usually €90" (green) |
| Unusual transaction | An expense in the month > 1.5 × the 90th percentile of the expenses in its subcategory over the 12 months before the month, and ≥ €50. Compared with the subcategory when that has ≥ 5 expenses in those 12 months, else with the main category (≥ 5), else not evaluated. Uncategorized expenses are compared with the other uncategorized expenses. | "€420 - MEDIAMARKT GENT (Electronics), usually €35" |

- Category signals use the same amounts as the Trends tab: expenses minus refunds, at least €0, and follow the view mode (Transaction groups by default). The "General" subcategory row (no subcategory) is not a signal of its own.
- Unusual transactions always look at individual expenses (not groups, not refunds), in their own category. "Usually" is the median of the comparison set.
- The current month is evaluated "so far": spikes and unusual transactions can fire mid-month, drops only for completed months.
- Impact (for ranking): spike or drop = |amount - baseline|; unusual transaction = amount - usual. Home's top 3 = the 3 with the largest impact.

### Acceptance Criteria

- [x] `IInsightsService.GetSignalsAsync(userId, month?, viewMode)` (default month = current month) returns `InsightSignalsDto` with typed signals (`CategorySignalDto` for spikes and drops, `UnusualTransactionSignalDto`), the numbers behind them, and `TopByImpact(n)`.
- [x] Insights page "Outliers" tab (`/insights?tab=outliers`): month selector (default current month), view switch, signals grouped by type, each linking to Transactions (category + month, or the transaction's date and description).
- [x] Home: "This month" card with the top 3 signals of the current month by impact and a "See all" link to `/insights?tab=outliers`; hidden when there are none.
- [x] Thresholds live in `InsightThresholds` (constants, one place); not user-editable in v1.

### Non-Functional Requirements

- Same single-query approach as the trends feature (one load of 24 months serves both the baseline and the 12-month comparison sets).
- No persistence in v1 (signals are recomputed on each load).

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Services | `Services/Insights/InsightThresholds.cs` (new), `InsightsService.cs`, `IInsightsService.cs` | rules, shared period loading |
| Models | `Models/DTOs/InsightsDtos.cs` | signal DTOs |
| Components | `Components/Insights/OutliersTab.razor` (new), `Components/Insights/ThisMonthSignalsCard.razor` (new), `Pages/Insights.razor` (tab + `?tab=`), `Pages/Home.razor` (card) | UI |

## 3. Tests

- `InsightsServiceTests` (signals): spike fires above both thresholds and not below either; needs 3 baseline months; subcategory only when its main category isn't flagged; drop only for completed months; refunds reduce a spike; Transaction groups view vs Items; unusual transaction vs subcategory, fallback to main category, skipped with too little history, below €50 never; comparison set limited to the 12 months before; top by impact.
- bUnit: Outliers tab renders each signal type with its link and an empty state; Home card shows the top 3 by impact and is hidden without signals.

## 4. Open Questions

1. Dismiss a signal ("I know, it was a one-off")? Needs a small persisted table; add if the list gets noisy.
2. User-editable thresholds (settings page)? Later, if the defaults don't fit.
