# Layered Architecture & Boundary Rules

## 1. Directory Structure & Namespaces

The code is organised **by feature**: each `Services/<Feature>/` folder holds that feature's interface, service and helpers, under namespace `Expenses.Services.<Feature>`.

```text
Expenses/Expenses/
├── Components/                     # Expenses.Components.*
│   ├── Pages/                      # Routable pages: Home (dashboard), Transactions, TransactionGroups, Categories,
│   │                               #   CategoryRules, Insights, DataBackups
│   ├── Insights/                   # Insights tabs and cards
│   ├── Shared/                     # Modals and widgets: import/enrich modals, AddTransactionModal, CategoryDialog,
│   │                               #   ConfirmDialog, MultiSelectDropdown, TransactionGroupViewSwitch
│   ├── Layout/                     # MainLayout, NavMenu, ReconnectModal
│   └── Account/                    # Identity UI (scaffolded; leave as is)
├── Services/                       # Expenses.Services.*
│   ├── Transactions/               # TransactionService: CRUD, filters, bulk actions
│   ├── TransactionGroups/          # TransactionGroupService + calculator, list builder, cleanup, import resolver
│   ├── Categories/                 # CategoryService, CategoryTransferService, CategoryAssignmentValidator,
│   │                               #   SpendingNecessityResolver, CategoryColorResolver
│   ├── Rules/                      # CategoryRuleService, CategoryRuleEvaluator, CategoryRuleQueries
│   ├── Csv/                        # CSV parser, import service, export service
│   ├── Json/                       # Bank JSON parser and import service
│   ├── PayPal/                     # PayPal activity parser and enrichment service
│   ├── Visa/                       # Visa statement parser and enrichment service
│   ├── Dashboard/                  # DashboardService
│   ├── Insights/                   # InsightsService (+ .Recurring.cs), SpendingEntryBuilder, MonthlySpendingCalculator,
│   │                               #   RulePayees, RecurringPaymentDetector, thresholds
│   ├── Backup/                     # DatabaseBackupService
│   └── Import*.cs                  # Shared import helpers (Expenses.Services): ImportText,
│                                   #   ImportCategoryResolver, ImportDuplicateDetector
├── Models/                         # Expenses.Models.*
│   ├── Entities/                   # Transaction, Category, CategoryRule, RuleCondition, TransactionGroup,
│   │                               #   RecurringPaymentPreference
│   ├── DTOs/                       # Immutable records, one *Dtos.cs file per feature
│   ├── ViewModels/                 # Mutable form/filter models bound by components
│   └── Enums/
├── Data/                           # Expenses.Data
│   ├── ApplicationDbContext.cs, ApplicationUser.cs
│   ├── Configurations/             # Fluent API per entity; length limits live here as public consts
│   └── Migrations/
└── Common/Result.cs                # Result / Result<T>
```

Adding a feature: create `Services/<Feature>/` with `I<Feature>Service` + `<Feature>Service`, a `Models/DTOs/<Feature>Dtos.cs`, register the service in `Program.cs`, and add tests under `Expenses.Tests/Services/` and `Expenses.Tests/Components/`.

---

## 2. Dependency Direction Rules

```text
Components/  ──▶  Services/  ──▶  Models/, Data/
      └─────────────────────────▶ Models/, Common/
```

### 2.1 Permitted Dependencies
- `Components/` may depend on service **interfaces**, `Models/` and `Common/`.
- `Services/` may depend on `Data/`, `Models/` and `Common/`, and on another feature's static helpers (section 3).
- `Models/` has no dependencies on `Services/` or `Components/` (entities, records, enums only).
- `Data/` depends only on `Models/`.

### 2.2 Forbidden Boundary Violations
1. **No database access from UI**: components never inject `ApplicationDbContext` or `IDbContextFactory`; they call services.
2. **No UI types in services or models**: no `Microsoft.AspNetCore.Components`, `NavigationManager` or `ComponentBase` outside `Components/`.
3. **Services are injected**: components and services get other services through DI. Static classes are only for the pure or context-taking helpers in section 3.

---

## 3. One Place Owns Each Rule (reuse before writing)

Most "this change touches 20 files" pain came from the same logic copied into several services. Before writing a query, check or calculation that another feature also needs, use the owner below. If none exists and a second caller appears, **extract a helper into the owning feature folder** instead of copying.

| Concern | Owner | Use it instead of |
|---|---|---|
| Is a category/subcategory pair valid for a user? | `Categories/CategoryAssignmentValidator.ValidateAsync` | Your own `Categories.Any/FirstOrDefault` checks. Error codes: `INVALID_CATEGORY_HIERARCHY`, `CATEGORY_NOT_FOUND`, `NOT_A_MAIN_CATEGORY`, `INVALID_SUBCATEGORY` |
| A category's name, colour and icon (trim, required, length, hex) | `Categories/CategoryFields.Normalize` | Per-service regexes and length checks. Moving a category is `MoveSubcategoryAsync` / `MoveMainCategoryUnderAsync`, never Update |
| Essential vs discretionary | `Categories/SpendingNecessityResolver` | Reading `Necessity` directly |
| A category's display colour | `Categories/CategoryColorResolver` | Hard-coded fallbacks |
| Loading rules as DTOs (with category names, in priority order) | `Rules/CategoryRuleQueries` (`ForUserInOrder`, `SelectDtos`, `LoadEnabledAsync`, `ToDto`) | A new `Select(r => new CategoryRuleDto(...))` |
| Does a rule match a transaction? | `Rules/CategoryRuleEvaluator` | Matching code in an import service |
| Trimming/truncating imported text to column limits | `ImportText` (limits from `TransactionConfiguration` / `CategoryConfiguration` consts) | Literal `250` / `1000` / `100` |
| Finding or creating categories named in an import | `ImportCategoryResolver` | Per-service category upsert loops |
| "Already imported?" duplicate check | `ImportDuplicateDetector` (`LoadAsync`, `FindMatch`, `DescribeMatch`) | Your own date-window query |
| Finding or creating groups named in an import | `TransactionGroups/TransactionGroupImportResolver` | Per-service group lookups |
| A group's net, date and effective category | `TransactionGroups/TransactionGroupCalculator` | Summing members in a page or service |
| Deleting groups left without members | `TransactionGroups/TransactionGroupCleanup` | Ad-hoc cleanup after a delete or move |
| What analytics count (groups vs items view) | `Insights/SpendingEntryBuilder` → `MonthlySpendingCalculator` | Separate dashboard/Insights aggregations |
| Who was paid (the payee of an expense) | `Insights/RulePayees` (the matching rule) | Grouping on description text |
| Does a payee's spending repeat? | `Insights/RecurringPaymentDetector` | Interval or amount checks elsewhere |
| Is a description an unenriched PayPal debit? The enriched prefix | `PayPal/PayPalText` | Literal `"paypal"` / `"PayPal - "` checks |
| Text column limits | `Data/Configurations/*Configuration` public consts | Repeating numbers in services or validation attributes |
| Import/enrich dialog window, file reading, warnings, row checkboxes | `Components/Shared/ImportModalFrame`, `ImportWarnings`, `ImportFiles`, `ImportSelection` (in `ImportDialogs.cs`) | Copying modal markup or `OpenReadStream` code into a new dialog |
| CSV/JSON-style preview table (date, type, description, category, amount, duplicate) | `Components/Shared/ImportPreviewTable` with `ImportPreviewRow` | A new table per import source |

Helpers that take an `ApplicationDbContext` receive it from the calling service's own `await using var context = ...` and never create one themselves, so they run inside the caller's unit of work.
