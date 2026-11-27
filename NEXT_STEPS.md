# Next Steps & Roadmap

## 1. Multi-Account Tracking (High Priority Feature)
- Introduce an `Account` entity (e.g., Checking, Savings, Stocks/Investments, Meal Vouchers, Cash) scoped per user.
- Link `Transaction` records to an `AccountId` (and optional destination account for `Transfer` transactions so transfers move balances between accounts without distorting income/expense totals).
- Add account management UI (create/edit/archive accounts, initial balance, account type, currency/institution label).
- Update `Transactions.razor`, `CsvImportService`, `JsonImportService`, and `DashboardService` to support account filtering, per-account balances, and net-worth / asset breakdown views.

---

## 2. [Important] Authentication, Registration, Password Policy & Admin Access Hardening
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

## 4. Reverse Proxy, Host Filtering & Security Response Headers
- **Reverse Proxy Support:** Configure `UseForwardedHeaders()` in `Expenses/Program.cs` so `UseHttpsRedirection()` and scheme/client-IP resolution work reliably behind Docker/Nginx/Caddy/Traefik.
- **Host Header Protection:** Replace `"AllowedHosts": "*"` in production configuration with the actual hostname(s).
- **Security Headers:** Add response header middleware for `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY` (or CSP `frame-ancestors 'none'`), and `Referrer-Policy: strict-origin-when-cross-origin`.

---

## 5. Code Quality, Performance & Test Tooling
- **Deduplicate Import Logic:** Extract shared duplicate-detection setup and category/subcategory upsert logic from `CsvImportService` and `JsonImportService` into a common helper, and align field limits (e.g., `Notes` max length: 500 in `JsonImportService` vs. 1000 in `TransactionConfiguration`).
- **Transaction Pagination:** Add server-side paging to `TransactionService.GetTransactionsAsync` and `Transactions.razor` so large histories don't load unbounded rows into the Blazor circuit.
- **SQL-Level Dashboard Aggregations:** Move `DashboardService.GetDashboardSummaryAsync` totals, monthly trends, and category sums from in-memory LINQ to SQL aggregations.
- **Test Dependency Upgrade:** Upgrade `bunit` in `Expenses.Tests` from `1.x` to `2.x` so `AngleSharp` can be updated past `1.2.0` (resolving the test-only `NU1902` advisory `GHSA-pgww-w46g-26qg` without ABI breakage).
