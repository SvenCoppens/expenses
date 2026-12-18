# Feature: Apply Category Rules During CSV Import - Architecture Plan

Status: **Idea** (offered, not yet approved by the user)

## 1. User Story

As a user importing a CSV bank statement, I want my category rules to categorize the rows in the import preview, just like the JSON import does, so I don't have to run "Apply to Existing Uncategorized" afterwards.

### Background

- `JsonImportService.PreviewImportAsync` loads enabled rules ordered by `Priority`, then `CreatedAtUtc`, evaluates each row with `CategoryRuleEvaluator.Evaluate(rules, new RuleMatchCandidate(Description, Recipient, Notes, Type, Amount))`, and on a match replaces `CategoryName` / `SubcategoryName` and sets `MatchedRuleName` on the staged row.
- `CsvImportService.PreviewImportAsync` does **not** apply rules today; categories only come from the CSV's Category/Subcategory columns.
- `CategoryRuleEvaluator` normalizes whitespace (runs of spaces and non-breaking spaces) before Contains/Equals/StartsWith matching.

### Acceptance Criteria

- [ ] CSV preview applies enabled rules the same way as JSON preview. Precedence: a matching rule wins over the CSV's own category (same as JSON).
- [ ] The CSV staged row exposes `MatchedRuleName` and the CSV import modal shows it like the JSON modal does.
- [ ] CSV rows have no Recipient; pass `null` (Recipient-only rules therefore never match CSV rows - mention this in the UI hint).
- [ ] `CategoriesToCreate` is computed after rule application, so rule-assigned categories (which already exist) are not listed as new.

### Design Note

Extract the "load rules + evaluate row" block from `JsonImportService` into a shared helper (see also NEXT_STEPS.md item "Deduplicate Import Logic") instead of copying it.

## 2. Tests

- `CsvImportServiceTests`: a rule overrides the CSV category; a non-matching row keeps the CSV category; `MatchedRuleName` populated; disabled rules ignored.
- bUnit `CsvImportModal` test: matched rule name rendered.
