# Expenses - Agent Context & Guidelines

This file serves as the root context file for all agents working on this project. 
To preserve context and maximize prompt efficiency, DO NOT preemptively load all standards files. Load them dynamically ONLY when editing files under their specific domains.

## Agent Working Rules (mandatory)
- **Files are read, searched and edited only with the dedicated file tools** (Read, Grep, Glob, Edit, Write). Never use shell commands for this: no `cat`, `sed`, `head`, `tail`, `grep`, `ls`, `find`, `awk`, `wc`, and no Python or other scripts for bulk replacements. Run several Read/Grep calls in parallel instead of one combined shell command.
- **The shell is only for** build, test and migration commands (`dotnet build`, `dotnet test`, `dotnet ef`) and git operations the user asked for. Use absolute paths, never `cd ...;` chains.
- **Debug by reading and tracing the code.** Don't probe or seed the database with ad-hoc scripts unless the user asks.

## Project Overview
- **Tech Stack**: C# 13 / .NET 10.0, ASP.NET Core Blazor Web App (`InteractiveServer` render mode), Entity Framework Core 10.0.16 (SQLite at `Data/app.db`), ASP.NET Core Identity with Passkey support.
- **Domain Purpose**: Personal Expense Tracker with imports (CSV bank statements, bank JSON) and enrichment (PayPal, Visa statements), duplicate detection on import, a two-tier user-managed category hierarchy with auto-categorization rules, transaction groups, a dashboard and Insights.
- **Core Patterns**: Layered Architecture (`Components/` -> `Services/` -> `Models/` -> `Data/`) with services organised by feature folder, explicit `Result<T>` pattern, parse → preview → confirm for every import, `IDbContextFactory` for Blazor Server concurrency safety.
- **Reuse before writing**: shared logic has one owner (category checks, rule loading, import helpers, group calculations, analytics). See the owners table in `agents/standards/dotnet/layers.md` section 3 before adding a query or validation that another feature may already have.
- **Build Commands**:
  - Repo root: `dotnet build Expenses/Expenses.sln`
  - Solution root: `dotnet build Expenses.sln`
- **Database Migrations**:
  - `dotnet ef database update --project Expenses/Expenses/Expenses.csproj --startup-project Expenses/Expenses/Expenses.csproj`

## Roadmap & Feature Specs
- `agents/archive/` — Old phase plans, reviews and onboarding reports. History only: never load as guidance.
- `NEXT_STEPS.md` — Prioritized roadmap. Section 0 lists planned features with their specs in `agents/specs/feature-*.md`; load only the spec of the feature you are working on, and set its status in the table when you start or finish it.

## Lazy-Loaded Standards Registry (Load on demand)
- `@agents/standards/global/coding-rules.md` — Safety-critical Golden Rules: stream and file resource cleanup, N+1 query elimination in batch imports, strict `decimal` type for monetary amounts, immutable record DTOs, and UTC timestamp enforcement.
- `@agents/standards/global/development.md` — Service DI lifetimes, `Result`/`Result<T>` with error codes, the parser + preview/confirm import pattern, and the feature implementation checklist.
- `@agents/standards/global/cross-cutting.md` — Semantic structured logging (`ILogger`), sensitive bank PII masking (last-4-digit display), Blazor user feedback/toasts, and secure file upload validation for receipts and CSVs.
- `@agents/standards/dotnet/architecture.md` — Blazor Interactive Server lifecycle, SignalR circuit responsiveness, preventing EF Core concurrency exceptions via `IDbContextFactory`, and strict presentation-to-service decoupling.
- `@agents/standards/dotnet/layers.md` — Feature-folder structure and namespaces, boundary rules (no DbContext in components), and the table of which helper owns each shared rule.
- `@agents/standards/dotnet/testing.md` — xUnit, FluentAssertions, NSubstitute, bUnit; the shared fixtures (`SqliteTestDbFixture`, `BunitTestContext`, `TestData`, `TestRules`, `FixedTimeProvider`) and the AAA pattern.
- `@agents/standards/dotnet/build-and-generation.md` — CLI commands for compilation, running the application, creating and applying EF Core SQLite migrations, and Docker workflows.
- `@agents/standards/dotnet/expenses-domain.md` — How the domain works today: transaction types and refunds, each import/enrichment source, duplicate detection (same amount, ±1 day, similar description), the two-level category model, category rules and transaction groups.
