# Next Steps & Roadmap

## Product goal (drives the order below)
A budgeting and decision tool: show where money goes, where spending is too high and where it can be saved; compare categories between months and years; flag outliers; later, help decide how to spend and invest better. The app runs locally only, so security hardening for public exposure is not a priority (sections 2 and 4 below).

## 0. Prioritized Features (start a new session per feature)
Each spec is self-contained: background with file references, acceptance criteria, tests and open questions. Features marked "Spec to write" get their spec in `agents/specs/feature-*.md` as the first step of their session, agreed with the user before implementing.

| Order | Feature | Spec | Status |
|---|---|---|---|
| 1 | **[Security] Package update:** `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.9 has advisory `GHSA-47j5-f64q-w7xc` (`NU1902`, moderate). Update to the latest 10.0.x patch together with all `Microsoft.AspNetCore.*` / `Microsoft.EntityFrameworkCore.*` packages so versions stay aligned; run the full test suite. | none needed | Done (all six packages on 10.0.16, tests green) |
| 2 | **Essential vs. discretionary spending:** set on main categories with an optional subcategory override; dashboard splits what you have to pay from what you can cut. Fixed vs. variable is not a setting: it comes from recurring-payment detection (#5). | `agents/specs/feature-fixed-variable-costs.md` | Done (build and tests green) |
| 3 | **Category trends & comparison** (new Insights page, Trends tab): per category month by month vs. the median of the previous 6 months, same month last year, YTD and 12-vs-12; a category × month table with colour shading. | `agents/specs/feature-category-trends.md` | Done (build and tests green) |
| 4 | **Outliers & signals** (Insights "Outliers" tab + Home "This month" card), **category only**: category spikes and drops, unusually large purchases for their category. New merchants and price increases moved to #6. | `agents/specs/feature-outliers.md` | Done (build and tests green) |
| 5 | **Multi-condition category rules:** one rule holds several conditions, each with its own field, match type and pattern, as include ("any of them matches") or exclude ("none of them matches"). A merchant whose bank text changes (`Bcmc` → `Bancontact`, other branch, new processor) stays one rule instead of several. Covers the rule editor, `CategoryRuleEvaluator`, the rule JSON export/import (format v2, v1 files no longer imported) and a migration that converts every existing rule so it keeps matching as before. Also prepares #6: a payee-specific rule can identify one payee reliably. | `agents/specs/feature-multi-pattern-rules.md` | Done (build and tests green) |
| 6 | **Recurring payments & subscriptions** (Insights tab): detect monthly/quarterly/yearly payments, yearly cost, price changes, possibly stopped ones; confirm/ignore per merchant. Also takes over "new merchant" and "price increase" signals and the payee recognition question (`MerchantKey` vs. category rules). | `agents/specs/feature-recurring-payments.md` | Done (payee = matched category rule; build and tests green) |
| 7 | **Budgets per category:** monthly budget per main category with history, Budgets page and Home card, end-of-month projection from each category's own history, year-to-date view, suggestions from the trends. | `agents/specs/feature-category-budgets.md` | Spec agreed |
| 8 | **Data quality** (pick up whenever uncategorized spending gets in the way): see "Data quality items" below. | see below | Planned |
| 9 | "Paid with" filter on the Home dashboard | `agents/specs/feature-dashboard-payment-method-filter.md` | Planned |
| 10 | **Savings insights:** savings rate trend and goals ("18% this year vs. 12% last year"), "what if" savings ("Restaurant back to its 2025 average frees €1,100/year"). | Spec to write | Idea |
| 11 | Multi-account tracking & net worth (section 1) - basis for tracking savings and investments. | Spec to write | Idea |
| - | Refunds & reimbursements | `agents/specs/feature-refunds.md` | Done |
| - | Transaction groups and "Mark as refund" rule action | `agents/specs/feature-transaction-groups.md` | Done |

### Data quality items
- **Apply category rules during CSV import** (`agents/specs/feature-csv-import-category-rules.md`, idea, not yet approved): new rows arrive categorized.
- **Uncategorized health indicator** (idea): how much of the period's spending is still uncategorized, with a link to those transactions.
- **PayPal foreign-currency purchases:** `PayPalActivityParser` ignores the `Currency` column, so a purchase in another currency never matches its EUR bank debit. Pair the purchase with its EUR "General Currency Conversion" row and match on the EUR amount.
- **Dutch PayPal CSV headers:** `PayPalActivityParser` only recognises the English activity-download headers (Date, Name, Type, Status, Gross, Item Title). Accept the Dutch export headers too, or keep documenting "download in English".

### Optional leftovers (not planned)
- `PaymentMethod` column in the CSV export.
- Per-category split of each transaction group on the Transaction groups page.

### Done recently (for context)
- Payment method on transactions (`PaymentMethod` enum: Bank, Maaltijdcheques, Mobiliteitsbudget, Cash): set on import, add and edit; "Paid with" filter on Transactions and CSV export.
- Bank JSON `category` field (CASH, INCOME) is no longer imported; CASH special cases removed. Deleting a category that is in use can now uncategorize its transactions (`ICategoryService.DeleteCategoryAndUncategorizeAsync`).
- Move subcategories between main categories, and move a main category under another one (its subcategories are lifted).
- Category & rule JSON export/import (Data & Backups page); whitespace-tolerant rule matching; Home drill-down to Transactions including Uncategorized.

---

## 1. Multi-Account Tracking (order 11 in the table above)
- **Partly covered:** transactions now carry a `PaymentMethod` (Bank, MealVouchers, MobilityBudget, Cash). A full `Account` entity would replace or extend that enum; migrate existing `PaymentMethod` values into accounts instead of adding a second, parallel concept.
- Introduce an `Account` entity (e.g., Checking, Savings, Stocks/Investments, Meal Vouchers, Cash) scoped per user.
- Link `Transaction` records to an `AccountId` (and optional destination account for `Transfer` transactions so transfers move balances between accounts without distorting income/expense totals).
- Add account management UI (create/edit/archive accounts, initial balance, account type, currency/institution label).
- Update `Transactions.razor`, `CsvImportService`, `JsonImportService`, and `DashboardService` to support account filtering, per-account balances, and net-worth / asset breakdown views.

---

## 2. Authentication, Registration, Password Policy & Admin Access Hardening (deferred)
> Deferred: the app only runs locally. Becomes **[Important]** before the app is ever reachable from another machine or the internet.

- **Gate or Disable Public Registration:** For a personal/single-user app, disable `/Account/Register` (or gate it behind an invite/admin flag) so unauthorized users cannot create accounts.
- **Email Verification & Admin Role:** Enable `options.SignIn.RequireConfirmedAccount = true` with a real `IEmailSender<ApplicationUser>` if multi-user registration remains open, and assign the `Admin` role explicitly instead of relying solely on unverified email claims matching `Admin:AllowedEmails`.
- **Secrets & Config Hygiene:** Remove `Admin:AllowedEmails` from committed `Expenses/appsettings.json` and provide it via environment variables or .NET User Secrets.
- **Stronger Password Policy & Rate Limiting:** Restore ASP.NET Core Identity password complexity requirements (`RequiredLength >= 12`, digit/uppercase/lowercase/non-alphanumeric, `RequiredUniqueChars`) and add rate limiting on login/auth endpoints.

---

## 3. Database Backup & Restore Audit Logging
- Add structured `ILogger` audit logs in `DataBackupEndpoints` and `DatabaseBackupService` for:
  - Who initiated a SQLite snapshot download (`DownloadSnapshotAsync`), timestamp, and snapshot size.
  - Restore attempts (`RestoreSnapshotAsync`), validation outcomes (`INVALID_SQLITE_FILE`, `CORRUPT_DATABASE`, `INVALID_SCHEMA`), and completion status.

---

## 4. Reverse Proxy, Host Filtering & Security Response Headers (deferred)
> Deferred for the same reason as section 2: only needed once the app is hosted behind a proxy or exposed.

- **Reverse Proxy Support:** Configure `UseForwardedHeaders()` in `Expenses/Program.cs` so `UseHttpsRedirection()` and scheme/client-IP resolution work reliably behind Docker/Nginx/Caddy/Traefik.
- **Host Header Protection:** Replace `"AllowedHosts": "*"` in production configuration with the actual hostname(s).
- **Security Headers:** Add response header middleware for `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY` (or CSP `frame-ancestors 'none'`), and `Referrer-Policy: strict-origin-when-cross-origin`.

---

## 5. Code Quality, Performance & Test Tooling
> Paging and SQL-level aggregations become relevant once the trends/outlier analyses (orders 3-4) run over several years of data: revisit them then.

- **Deduplicate Import Logic:** Done. Imports share `ImportCategoryResolver` (find or create categories by name), `ImportDuplicateDetector.LoadAsync`/`DescribeMatch` and `ImportText` (limits from `TransactionConfiguration`/`CategoryConfiguration`; JSON and Visa notes now keep up to 1000 characters). Every service that evaluates rules loads them with `CategoryRuleQueries.LoadEnabledAsync`. Still open: the parsers (`CsvTransactionParser`, `VisaStatementParser`) cut text with their own literals, and `TransactionService` validates lengths with literals.
- **Transaction Pagination:** Add server-side paging to `TransactionService.GetTransactionsAsync` and `Transactions.razor` so large histories don't load unbounded rows into the Blazor circuit.
- **SQL-Level Dashboard Aggregations:** Move `DashboardService.GetDashboardSummaryAsync` totals, monthly trends, and category sums from in-memory LINQ to SQL aggregations.
- **Test Dependency Upgrade:** Upgrade `bunit` in `Expenses.Tests` from `1.x` to `2.x` so `AngleSharp` can be updated past `1.2.0` (resolving the test-only `NU1902` advisory `GHSA-pgww-w46g-26qg` without ABI breakage).
