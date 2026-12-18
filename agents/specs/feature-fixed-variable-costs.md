# Feature: Essential vs. Discretionary Spending - Architecture Plan

Status: **Done** (2026-12-18: build and full test suite green. The migration `20261218200000_AddCategoryNecessity` was written by hand, without a target model.)

> File name kept from the first version of this spec ("fixed vs. variable costs"); the feature itself is essential vs. discretionary.

Decisions taken with the user:
1. The manual flag is **essential vs. discretionary** ("can I cut this without big life changes?"), not fixed vs. variable. Fixed vs. variable is a payment pattern that `feature-recurring-payments.md` derives from the transactions; it is **not** a category setting.
2. Set on the **main category**; a **subcategory may override** it (Boodschappen = Essential, Boodschappen / Snacks = Discretionary).
3. Everything downstream (dashboard, trends, recurring payments) reads one resolver, so the rule lives in one place. Budgets do **not** depend on this feature.
4. Only one split is shown in the main UI (essential/discretionary), to avoid two parallel splits.

## 1. User Story

### Description

As a user who wants to know where I can save money, I want each cost marked as **essential** (rent, energy, insurance, groceries: things I have to pay without big life changes) or **discretionary** (restaurants, shopping, hobbies, most subscriptions: things I can cut), so the dashboard shows how much of my spending I can actually lower.

### Background (already built)

- `Models/Entities/Category.cs`: `Id`, `UserId`, `Name`, `ParentCategoryId` (null = main category), `ColorCode`, `Icon`, `DisplayOrder`. Two tiers only.
- `Services/Categories/CategoryService.cs`: create/update/delete; `UpdateCategoryAsync` can also change `ParentCategoryId` (a subcategory can become a main category and vice versa); `MoveSubcategoryAsync`; `MoveMainCategoryUnderAsync` (its subcategories are lifted to the new parent). `Components/Pages/Categories.razor` + `Models/ViewModels/CategoryFormModel.cs` are the management UI.
- Main categories are also created by `Services/Csv/CsvImportService.cs`, `Services/Json/JsonImportService.cs` and `Services/Categories/CategoryTransferService.cs` (import).
- `Services/Categories/CategoryTransferService.cs`: category & rule JSON export/import (`CurrentFormatVersion = 1`, `JsonStringEnumConverter`). A category matched by name keeps its own colour and icon.
- `Services/Dashboard/DashboardService.cs`: totals use `TransactionTypeExtensions.SpendAmount` (Expense = +, Refund = -), not clamped. Every entry carries its `Category` and `Subcategory` entities, also the synthesized Transaction groups entries (effective category via `TransactionGroupCalculator.ResolveCategory`), so the split needs no extra queries.

### Agreed behaviour

| Topic | Decision |
|---|---|
| Values | New enum `SpendingNecessity { Discretionary = 0, Essential = 1 }` in `Models/Enums/`. |
| Storage | `Category.Necessity` as `SpendingNecessity?`. Main category: never null. Subcategory: null = **inherit** from its main category; a value overrides it. |
| Resolution | `SpendingNecessityResolver.Resolve(main, sub)` = `sub?.Necessity ?? main?.Necessity ?? Discretionary`. Uncategorized spending is **Discretionary**. |
| Default | New and existing main categories start as **Discretionary**; the user marks the essentials. Every code path that creates a main category sets `Discretionary` explicitly (`CategoryService`, CSV import, JSON import, category transfer import). New subcategories inherit (null). |
| Which money | Only spending (Expense and Refund, via `SpendAmount`). Income and Transfer have none. A refund reduces the essential or discretionary total of its category. |
| Transaction groups view | A group entry uses its effective (sub)category. |
| Update request | `UpdateCategoryRequest.Necessity` is a **required** parameter (no default), so a caller can't reset it by leaving it out. `CreateCategoryRequest.Necessity` may default to null (main → Discretionary, subcategory → inherit). |
| Parent change in `UpdateCategoryAsync` | The requested value is stored after the parent change. A null on a category that is (or becomes) a main category is replaced by its effective value before the update, so a subcategory promoted to main keeps what it resolved to. |
| Move subcategory to another main category | An override stays an override; "inherit" now inherits from the new parent. |
| Move main category under another | The moved category and each lifted subcategory **keep their effective value**: it becomes "inherit" when it equals the new parent's value, otherwise an override. |
| Category breakdown badge | Per main category from its spending in the period: "Essential" when all of it resolves Essential, "Mixed" when both parts are non-zero, no badge when all Discretionary. Subcategory rows show "Essential" when theirs resolves Essential. The "General" row (no subcategory) uses the main category's value. |
| KPI percentages | Shares of total expenses are shown only when `TotalExpenses > 0`; otherwise only the two amounts (refund-heavy periods can make a part negative). |
| Category transfer | Export `necessity` per category (null for inheriting subcategories). Import: newly created categories take the file's value; a category matched by name **keeps its own value**; a file without the property imports as Discretionary / inherit. No format-version bump (additive property). |

### Acceptance Criteria

- [x] Enum `SpendingNecessity` and nullable `Category.Necessity`; migration adds the column and sets every existing main category to `Discretionary` (0), every subcategory to null.
- [x] `SpendingNecessityResolver` (static, in `Services/Categories/`) used by every consumer; no other code compares `Necessity` values on categories directly.
- [x] `CategoryService`: create/update accept the value (main: `Essential`/`Discretionary`; subcategory: `Essential`/`Discretionary`/null); a main category stored as null is impossible. Parent changes and both move operations follow the table above.
- [x] CSV import, JSON import and category transfer import set `Discretionary` on the main categories they create.
- [x] `CategoryDto` carries `Necessity` (raw) and `EffectiveNecessity` (resolved), also for its subcategories. `CategoryFormModel` carries the value through `FromDto` / `ToCreateRequest` / `ToUpdateRequest`.
- [x] `Categories.razor`: an Essential/Discretionary toggle per main category (inline "Mark essential / Mark discretionary" button, plus a select in the edit dialog); a select per subcategory "Inherit (Essential)" / "Essential" / "Discretionary", showing what "inherit" currently means. An "Essential" badge in the category list; a subcategory shows a badge only when its override differs from its main category.
- [x] `DashboardService` / DTOs, both view modes:
  - `DashboardSummaryDto`: `EssentialExpenses` and `DiscretionaryExpenses` (net, sum = `TotalExpenses`).
  - `MonthlyTrendDto`: `EssentialExpenses` / `DiscretionaryExpenses`.
  - `CategorySpendingDto`: `EssentialAmount`, `DiscretionaryAmount` (net) and `NecessityBadge` (enum `NecessityBadge { None, Essential, Mixed }`).
  - `SubcategorySpendingDto`: `EffectiveNecessity`.
- [x] `Home.razor`: the expenses KPI shows "Essential €X · Discretionary €Y" (with each share when total > 0); the category breakdown shows the badge; the monthly trends list shows both parts.
- [x] `CategoryTransferService` / `CategoryTransferDtos`: `necessity` on `CategoryTransferItem` (non-null on export) and `SubcategoryTransferItem` (nullable), import rules as above.

### Non-Functional Requirements

- Resolution happens in services; Razor only displays.
- Existing dashboard tests keep passing (everything Discretionary by default: `EssentialExpenses = 0`, `DiscretionaryExpenses = TotalExpenses`). Tests that construct `UpdateCategoryRequest` get the new required argument.

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Models | `Models/Enums/SpendingNecessity.cs` (new), `Models/Entities/Category.cs`, `Models/DTOs/CategoryDtos.cs`, `Models/DTOs/DashboardDtos.cs`, `Models/DTOs/CategoryTransferDtos.cs`, `Models/ViewModels/CategoryFormModel.cs` | enum, column, DTO fields |
| Data | `Data/Configurations/CategoryConfiguration.cs`, migration | column + data migration |
| Services | `Services/Categories/SpendingNecessityResolver.cs` (new), `CategoryService.cs`, `CategoryTransferService.cs`, `Services/Csv/CsvImportService.cs`, `Services/Json/JsonImportService.cs`, `Services/Dashboard/DashboardService.cs` | resolver, CRUD, moves, imports, export, totals |
| Components | `Pages/Categories.razor`, `Pages/Home.razor` | toggle/select, KPI split, badges |

## 3. Tests

- `SpendingNecessityResolver`: main only; subcategory override both ways; inherit; uncategorized = Discretionary.
- `CategoryServiceTests`: create/update with values; main can't be null; update without changing the value keeps it; promote subcategory to main keeps its effective value; move subcategory keeps override / re-inherits; move main under another (same value → inherit, different → override) including its lifted subcategories.
- CSV / JSON import tests: created main categories are Discretionary, created subcategories inherit.
- `DashboardServiceTests`: split with an override; a refund reduces the essential total; Transaction groups view uses the group's effective category; split sums to `TotalExpenses`; monthly trends split; badge Essential / Mixed / none; "General" row uses the main value.
- `CategoryTransferServiceTests`: round trip; older file without `necessity`; matched category keeps its value.
- bUnit: `Categories.razor` toggle/select calls the service; `Home.razor` shows the split, hides percentages when total ≤ 0, shows the badge.

## 4. Open Questions

1. A one-time "Suggest essentials" button (Wonen, Huur, Verzekeringen, Energie, Internet, Boodschappen, Gezondheid)? Not in v1: the user marks about six categories by hand.
2. A transaction-level override (one discretionary purchase in an essential category)? Not in v1; a subcategory override covers most cases.
3. A third value "essential but negotiable" (energy, insurance)? No: price increases are covered by `feature-outliers.md` and `feature-recurring-payments.md`.
