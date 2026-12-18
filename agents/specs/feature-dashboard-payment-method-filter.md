# Feature: Payment Method Filter on the Dashboard - Architecture Plan

Status: **Planned** (not started)

## 1. User Story

### Description

As a user who imports both bank transactions and the transactions of my meal-voucher (Maaltijdcheques) and mobility-budget (Mobiliteitsbudget) apps, I want to filter the Home dashboard by payment method, so I can see my bank money on its own or everything together.

### Background (already built)

- `Models/Enums/PaymentMethod.cs`: `Bank = 0`, `MealVouchers = 1`, `MobilityBudget = 2`, `Cash = 3`, with `ToDisplayName()` (Bank, Maaltijdcheques, Mobiliteitsbudget, Cash).
- `Transaction.PaymentMethod` (int column, default Bank; migration `AddPaymentMethodToTransactions`).
- `TransactionFilter.PaymentMethods` is already applied by `TransactionService.GetTransactionsAsync` and `CsvExportService`.
- `Transactions.razor` has a "Paid with" `MultiSelectDropdown` (`#payment-method-select`, option ids `payment-method-select-opt-{EnumName}`); CSV/JSON import dialogs and `AddTransactionModal` set it.
- Voucher/mobility top-ups are `Income` in `Inkomen / Maaltijdcheques` and `Inkomen / Mobiliteitsbudget`; purchases are categorized by what was bought (e.g. Eten & drinken), not by how they were paid.

### Acceptance Criteria

- [ ] `IDashboardService.GetDashboardSummaryAsync` gains an optional `IReadOnlyList<PaymentMethod>? paymentMethods = null` parameter (null or empty = all methods). Apply it to the main query **and** to `BuildPeriodComparisonAsync`'s previous-period query so comparisons stay like-for-like.
- [ ] `Home.razor` shows a "Paid with" multi-select next to the existing date controls, reusing `MultiSelectDropdown<PaymentMethod>` the same way `Transactions.razor` does. Default: all.
- [ ] The selection survives drill-downs: `BuildTransactionsUrl` / `BuildCategoryTransactionsUrl` add the selected methods as query parameters, and `Transactions.razor` reads them (new `[SupplyParameterFromQuery]`, e.g. `paymentMethod`, repeated or comma-separated - pick one and parse with `Enum.TryParse`, ignore unknown values).
- [ ] Optional: a small "Spending by payment method" card (sum of expenses per method in the period).

### Non-Functional Requirements

- Filtering happens in the service query (`IQueryable`), not in the component.
- Existing dashboard tests stay green: the new parameter defaults to "all".

## 2. Affected Components

| File | Change |
|---|---|
| `Services/Dashboard/IDashboardService.cs`, `DashboardService.cs` | new parameter, applied in main and comparison queries |
| `Components/Pages/Home.razor` | filter control, URL building |
| `Components/Pages/Transactions.razor` | read payment methods from the query string into `_filterVm.SelectedPaymentMethods` |

## 3. Tests

- `DashboardServiceTests`: totals with a Bank-only filter vs all methods; comparison period honours the filter.
- bUnit `DashboardTests`: selecting a method re-queries `GetDashboardSummaryAsync` with it; category drill-down URL carries the methods.
- `TransactionsFilterTests`: query-string payment methods preselect the filter.
