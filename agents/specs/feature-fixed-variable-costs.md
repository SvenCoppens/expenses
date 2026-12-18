# Feature: Fixed vs. Variable Costs - Architecture Plan

Status: **Planned** (spec agreed 2026-12-18, not started)

Decisions taken with the user:
1. Set on the **main category**; a **subcategory may override** it (Wonen = fixed, Wonen / Meubels = variable).
2. Everything downstream (dashboard, trends, outliers, recurring payments, budgets) reads one resolver, so the rule lives in one place.

## 1. User Story

### Description

As a user who wants to know where I can save money, I want each cost marked as **fixed** (rent, insurance, subscriptions: things I renegotiate or cancel) or **variable** (groceries, restaurants, shopping: things I control month to month), so the dashboard can show how much of my spending is which and I know where to act.

### Background (already built)

- `Models/Entities/Category.cs`: `Id`, `UserId`, `Name`, `ParentCategoryId` (null = main category), `ColorCode`, `Icon`, `DisplayOrder`. Two tiers only.
- `Services/Categories/CategoryService.cs`: create/update/delete, move a subcategory to another main category, move a main category under another (its subcategories are lifted). `Components/Pages/Categories.razor` is the management UI.
- `Services/Categories/CategoryTransferService.cs`: category & rule JSON export/import (`CurrentFormatVersion = 1`, `JsonStringEnumConverter`).
- `Services/Dashboard/DashboardService.cs`: totals use `TransactionTypeExtensions.SpendAmount` (Expense = +, Refund = -). In the Transaction groups view a group is one synthesized entry in its **effective category** (`TransactionGroupCalculator.ResolveCategory`).

### Agreed behaviour

| Topic | Decision |
|---|---|
| Values | New enum `CostNature { Variable = 0, Fixed = 1 }` in `Models/Enums/`. |
| Storage | `Category.CostNature` as `CostNature?`. Main category: never null (default `Variable`). Subcategory: null = **inherit** from its main category; a value overrides it. |
| Resolution | `CostNatureResolver.Resolve(main, sub)` = `sub?.CostNature ?? main?.CostNature ?? Variable`. Uncategorized spending is **Variable**. |
| Which money | Only spending (Expense and Refund, via `SpendAmount`). Income and Transfer have no cost nature. A refund reduces the fixed or variable total of its category. |
| Transaction groups view | A group entry uses its effective (sub)category. |
| Move subcategory to another main category | An override stays an override; "inherit" now inherits from the new parent. |
| Move main category under another | Its value becomes the subcategory's override only if it differs from the new parent's value; otherwise it becomes "inherit". |
| No guessing | Existing categories start as Variable; the user marks fixed ones. (See open question 1.) |

### Acceptance Criteria

- [ ] Enum `CostNature` and nullable `Category.CostNature`; migration sets every existing main category to `Variable` (0) and every subcategory to null.
- [ ] `CostNatureResolver` (static, in `Services/Categories/`) used by every consumer; no other code compares `CostNature` values on categories directly.
- [ ] `CategoryService`: create/update accept the value (main: `Fixed`/`Variable`; subcategory: `Fixed`/`Variable`/null). A main category can't be set to null. Move operations follow the table above.
- [ ] `CategoryDto` carries `CostNature` (raw) and `EffectiveCostNature` (resolved).
- [ ] `Categories.razor`: a Fixed/Variable toggle per main category; a select per subcategory "Inherit (Fixed)" / "Fixed" / "Variable", showing what "inherit" currently means. A "Fixed" badge in the category list.
- [ ] `DashboardService` / `DashboardSummaryDto`: `FixedExpenses` and `VariableExpenses` (net, sum = `TotalExpenses`), `MonthlyTrendDto` gets `FixedExpenses`/`VariableExpenses`, `CategorySpendingDto` gets `EffectiveCostNature`. Both view modes.
- [ ] `Home.razor`: the expenses KPI shows "Fixed €X · Variable €Y" with each share of total expenses; the category breakdown shows a small "Fixed" badge; the monthly trends list shows both parts.
- [ ] `CategoryTransferService`: exports `costNature` per category (null for inheriting subcategories); an older file without it imports as Variable/inherit. No format-version bump needed (additive property).

### Non-Functional Requirements

- Resolution happens in services; Razor only displays.
- Existing dashboard tests keep passing (everything Variable by default: `FixedExpenses = 0`, `VariableExpenses = TotalExpenses`).

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Models | `Models/Enums/CostNature.cs` (new), `Models/Entities/Category.cs`, `Models/DTOs/CategoryDtos.cs`, `Models/DTOs/DashboardDtos.cs`, `Models/DTOs/CategoryTransferDtos.cs` | enum, column, DTO fields |
| Data | `Data/Configurations/CategoryConfiguration.cs`, migration | column + data migration |
| Services | `Services/Categories/CostNatureResolver.cs` (new), `CategoryService.cs`, `CategoryTransferService.cs`, `Services/Dashboard/DashboardService.cs` | resolver, CRUD, moves, export, totals |
| Components | `Pages/Categories.razor`, `Pages/Home.razor` | toggle/select, KPI split, badges |

## 3. Tests

- `CostNatureResolver`: main only; subcategory override both ways; inherit; uncategorized = Variable.
- `CategoryServiceTests`: create/update with values; main can't be null; move subcategory keeps override / re-inherits; move main under another (same value → inherit, different → override).
- `DashboardServiceTests`: fixed/variable split with an override; a refund reduces the fixed total; Transaction groups view uses the group's effective category; split sums to `TotalExpenses`; monthly trends split.
- `CategoryTransferServiceTests`: round trip; older file without `costNature`.
- bUnit: `Categories.razor` toggle/select calls the service; `Home.razor` shows the split and the badge.

## 4. Open Questions

1. Pre-mark common fixed categories by name (Wonen, Huur, Verzekeringen, Abonnementen, Energie, Internet) once, as a suggestion the user confirms? Recommended: a one-time "Suggest fixed categories" button on the Categories page, not automatic.
2. Should a transaction-level override ever exist (one variable purchase in a fixed category)? Not in v1.
