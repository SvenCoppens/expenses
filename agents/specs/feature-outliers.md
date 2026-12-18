# Feature: Outliers & Signals - Architecture Plan

Status: **Planned** (spec agreed 2026-12-18, not started)

Decisions taken with the user:
1. Baseline = median of the previous 6 completed months (same as `feature-category-trends.md`).
2. Signals show on the **Insights page** ("Outliers" tab) and as a short **"This month" card on Home** with the top 3, linking to the tab.

Depends on: `feature-category-trends.md` (Insights page, `MonthlySpendingCalculator`, baseline). Price increases of recurring payments come from `feature-recurring-payments.md` and appear here once that is built.

## 1. User Story

### Description

As a user, I want the app to point out what is unusual this month (a category far above normal, a purchase much bigger than usual, a new place I paid at) instead of me having to look for it.

### Background (already built)

- No merchant field exists: `Transaction.Description` holds raw bank text such as `2026-04-15 18:13:38 - Bcmc - FRITUUR THOEKSKE WETTEREN - BE`, `PayPal - Zalando SE` (after enrichment) or `1053155471353/PAYPAL`. `DashboardService.BuildTopMerchants` groups on the trimmed description, so dated card payments never group.
- `Transaction.Notes` often holds the bank's counterparty text (`SEPA-domiciliëring PayPal Europe ...`).

### Merchant key (shared with `feature-recurring-payments.md`)

A static `MerchantKey.From(description, notes?)` in `Services/Insights/` turns bank text into a stable key and a display name:

- Remove leading/trailing date and time stamps (`2026-04-15 18:13:38 - `), card-network prefixes (`Bcmc - `, `Maestro`, `Visa`), country suffixes (` - BE`), long digit runs and reference numbers (4+ digits), and the `PayPal - ` prefix (keep the merchant after it).
- Upper-case, collapse whitespace, trim punctuation.
- Unenriched PayPal debits (`1053155471353/PAYPAL`) all become `PAYPAL`: they are reported as one merchant with a hint to run PayPal enrichment, never as separate "new merchants".
- Built from real descriptions in the user's data: the implementer asks the user for a handful of anonymised examples per bank format and turns them into tests. No database probing.

### Signals

| Signal | Rule (v1 thresholds, in one `InsightThresholds` class) | Shown as |
|---|---|---|
| Category spike | Net spend in the month > baseline × 1.4 **and** at least €25 above it; baseline needs ≥ 3 months. Main categories; subcategories only when the main category isn't itself flagged. | "Restaurant: €280, usually €150 (+87%)" |
| Category drop (positive) | Net spend < baseline × 0.6 and at least €25 below; completed months only. | "Kleding: €20, usually €90" (green) |
| Unusual transaction | Expense > 3 × the median of the same merchant's previous expenses (≥ 3 previous, last 12 months); or, for a merchant with less history, > 1.5 × the 90th percentile of its category's expenses in the last 12 months and ≥ €50. | "€420 at MEDIAMARKT, usually €35" |
| New merchant | Merchant key not seen in the previous 12 months, expense ≥ €20. `PAYPAL` excluded. | list with amounts |
| Price increase | From `feature-recurring-payments.md` (latest amount of an active recurring payment ≥ 5% and ≥ €1 above its previous amount). | "Netflix: €13.99 → €15.99 (+€24/year)" |

- Signals use **net** spending (refunds count). Category signals follow the view mode (Transaction groups by default); transaction signals always look at individual transactions.
- The current month is evaluated "so far": spikes can fire mid-month (it's already above normal), drops only for completed months.
- Ranking for Home's top 3: by € impact (difference vs baseline, or transaction amount minus usual).

### Acceptance Criteria

- [ ] `MerchantKey` with tests covering each real format the user provides.
- [ ] `IInsightsService.GetSignalsAsync(userId, month, viewMode)` returns typed signals (`CategorySpike`, `CategoryDrop`, `UnusualTransaction`, `NewMerchant`, later `PriceIncrease`) with the numbers behind them and a drill-down target.
- [ ] Insights page "Outliers" tab: month selector (default current month), signals grouped by type, each linking to Transactions (category + month, or the transaction's date and search on the merchant).
- [ ] Home: "This month" card with the top 3 signals by € impact and a "See all" link to `/insights?tab=outliers`; hidden when there are none.
- [ ] Thresholds live in `InsightThresholds` (constants, one place); not user-editable in v1.

### Non-Functional Requirements

- Same single-query approach as the trends feature; merchant keys computed in memory.
- No persistence in v1 (signals are recomputed on each load).

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Services | `Services/Insights/MerchantKey.cs`, `InsightThresholds.cs`, `InsightsService.cs` (signals) | merchant key, rules |
| Models | `Models/DTOs/InsightsDtos.cs` | signal DTOs |
| Components | `Pages/Insights.razor` (Outliers tab), `Pages/Home.razor` (card) | UI |

## 3. Tests

- `MerchantKeyTests`: each bank format (card payment with timestamp, SEPA domiciliëring, PayPal enriched and unenriched, Visa items), same merchant on different days → same key.
- `InsightsServiceTests` (signals): spike fires above both thresholds and not below either; needs 3 baseline months; drop only for completed months; unusual transaction via merchant history and via category percentile; new merchant (seen 13 months ago = new, 11 months ago = not new); `PAYPAL` never a new merchant; refunds reduce a spike; Transaction groups view vs Items.
- bUnit: Outliers tab renders each signal type with its link; Home card shows top 3 by impact and is hidden without signals.

## 4. Open Questions

1. Dismiss a signal ("I know, it was a one-off")? Needs a small persisted table; add if the list gets noisy.
2. User-editable thresholds (settings page)? Later, if the defaults don't fit.
