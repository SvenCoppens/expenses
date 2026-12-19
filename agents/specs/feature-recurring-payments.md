# Feature: Recurring Payments & Subscriptions - Architecture Plan

Status: **Done** (spec agreed 2026-12-18, built 2026-12-19)

Decisions taken with the user:
1. Results live in the **"Recurring payments" tab of the Insights page**; price increases also appear as signals (`feature-outliers.md`).
2. (2026-12-19) Moved here from `feature-outliers.md`, which became category-only: recognising one payee across transactions, the "new merchant" signal and the "price increase" signal.
3. (2026-12-19) **A payee is the category rule that matches the transaction** (not a text-based `MerchantKey`). Every expense is run through the user's enabled rules (`CategoryRuleEvaluator`, first match by priority, as on import); the matched rule is the payee and its name is the display name. Consequences:
   - Expenses that no rule matches are never detected as recurring nor as a new merchant. A broad rule ("Restaurants" with many patterns) groups many payees; such a group rarely passes the cadence and amount checks. Payee-specific rules (one rule per merchant, several conditions for its text variants) give the best results.
   - Preferences are stored per rule (`CategoryRuleId`, deleted with the rule), so the display name is the rule's name: there is no separate `DisplayName` (rename the rule instead).
   - Recipient conditions never match here, as in "Apply to existing": the recipient is not stored on transactions.
   - Wherever the text below says "MerchantKey", read "the matched rule".

Moved from the outliers spec (signals on the Outliers tab and the Home card):
- **New merchant:** a payee not seen in the previous 12 months, expense ≥ €20. Unenriched PayPal debits excluded.
- **Price increase:** latest amount of an active recurring payment ≥ 5% and ≥ €1 above its previous amount. "Netflix: €13.99 → €15.99 (+€24/year)".
- If a `MerchantKey` is chosen: build it from anonymised real descriptions the user provides per bank format (card payment with timestamp, SEPA domiciliëring, PayPal enriched and unenriched, Visa items), not from database probing; `DashboardService.BuildTopMerchants` should then group on it too (dated card payments never group today).

Depends on: `feature-outliers.md` (signals), `feature-category-trends.md` (Insights page). Uses `feature-fixed-variable-costs.md` (essential vs. discretionary, via `SpendingNecessityResolver`) for the yearly-cost split when available.

Fixed vs. variable is **not** a category setting (decided 2026-12-18): this feature is where it comes from. A detected recurring payment with a stable amount is a fixed cost; the list of active recurring payments is the fixed-cost view. It is not shown as a separate "fixed €X / variable €Y" split anywhere, to avoid a second parallel split next to essential/discretionary.

## 1. User Story

### Description

As a user, I want to see every payment that repeats (subscriptions, insurance, memberships, energy), what each costs me per year, which ones went up in price and which ones seem to have stopped, so I can decide what to cancel or renegotiate and check that cancellations really took effect.

### Detection

- Input: Expense transactions of the last 18 months, grouped by `MerchantKey` (refunds and income are ignored; salary is not a "subscription").
- A group is recurring when it has **at least 3 payments** whose intervals fit one cadence:

  | Cadence | Interval (days) | Yearly cost |
  |---|---|---|
  | Monthly | 25-35 | typical amount × 12 |
  | Quarterly | 80-100 | × 4 |
  | Yearly | 350-380 (2 payments are enough) | × 1 |

  At most one interval may be off (a skipped or doubled month), and amounts must be within ±20% of their median **or** the latest amount differs only by a price change (see below).
- Typical amount = median of the last 3 payments.
- Status: **Active** (last payment within 1.5 intervals); **Possibly stopped** (no payment for more than 1.5 intervals: confirms a cancellation, or flags a missed payment).
- Price change: latest amount vs the one before ≥ 5% and ≥ €1 different. An increase becomes a `PriceIncrease` signal for `feature-outliers.md`.
- Next expected date = last date + cadence.
- Unenriched PayPal debits (`PAYPAL`) are not detected as one big subscription: they are excluded, with a hint to run PayPal enrichment.

### User actions (persisted)

- **Confirm** ("yes, this is a subscription") and **Ignore** ("not recurring", e.g. the weekly bakery) per rule; ignored ones are hidden behind a "show ignored" toggle and left out of the totals and price-increase signals. "Undo" removes the preference.
- The display name is the rule's name (decision 3).
- New table `RecurringPaymentPreferences` (Id, UserId, CategoryRuleId → `CategoryRules` cascade, Status Confirmed/Ignored, CreatedAtUtc), unique (UserId, CategoryRuleId). No row = no preference.

### The tab

- Summary: total yearly cost of active recurring payments, split essential/discretionary (by the payment's category), and count.
- "Easy savings" line (optional in v1): yearly cost of active **discretionary** recurring payments, expandable to the payments themselves; one cancellation saves that amount every period.
- Table: name, category, cadence, typical amount, yearly cost, last payment, next expected, status, price change (badge with old → new and the yearly impact), actions.
- Sorting by yearly cost (default), name, next expected date. Filters: active / possibly stopped / ignored.
- A row links to Transactions searched on that merchant over the last 18 months.

### Acceptance Criteria

- [x] `RecurringPaymentDetector` (pure, in `Services/Insights/`) implementing the rules above, fully unit-tested without a database. Payees come from `RulePayees` (rule matching, unenriched PayPal left out).
- [x] `IInsightsService.GetRecurringPaymentsAsync(userId)` and `SetRecurringPaymentStatusAsync(userId, ruleId, status)` (Result pattern, user-scoped; `RULE_NOT_FOUND` for another user's or a deleted rule; null status removes the verdict).
- [x] Migration `AddRecurringPaymentPreferences`; SQLite snapshot restore keeps working (`DatabaseBackupService` only requires the core tables).
- [x] Insights page "Recurring payments" tab as described (`?tab=recurring`); a row expands to its payments instead of linking to a text search.
- [x] `PriceIncrease` and `NewMerchant` signals feed the Outliers tab and Home card.

Implementation notes: the amount check accepts all amounts within ±20% of their median, or two runs (before and after one price change) that each are. After a price change on the latest payment, the typical amount is that latest amount (not the median of the last 3), so the yearly cost uses the new price.

### Non-Functional Requirements

- Detection in memory on one query of 18 months of expenses.
- Thresholds in `InsightThresholds` with the other insight constants.

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Models | `Models/Entities/RecurringPaymentPreference.cs` (new), `Models/Enums/RecurringPaymentStatus.cs` (new), `Models/DTOs/InsightsDtos.cs` | entity, DTOs |
| Data | configuration + migration, `ApplicationDbContext` | table |
| Services | `Services/Insights/RecurringPaymentDetector.cs` (new), `InsightsService.cs`, `InsightThresholds.cs` | detection, preferences, signals |
| Components | `Pages/Insights.razor` (tab) | UI |

## 3. Tests

- `RecurringPaymentDetectorTests`: monthly/quarterly/yearly detected; 2 payments only for yearly; one skipped month tolerated, two not; irregular amounts rejected; price increase detected and also tolerated for detection; possibly stopped after 1.5 intervals; `PAYPAL` excluded; refunds ignored; next expected date.
- `InsightsServiceTests`: preferences are per user; ignored hidden by default; display name used; yearly totals and essential/discretionary split; "easy savings" sums only discretionary active payments.
- bUnit: tab renders rows, price-change badge, ignore/confirm calls the service.

## 4. Open Questions

1. ~~Should a confirmed subscription automatically count as fixed?~~ Settled: fixed vs. variable is no category setting; recurring detection itself is the fixed-cost view. Essential vs. discretionary always comes from the payment's category.
2. Weekly cadence (e.g. a weekly meal box)? Not in v1.
