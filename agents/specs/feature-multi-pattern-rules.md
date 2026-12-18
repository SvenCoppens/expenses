# Feature: Multi-Condition Category Rules - Architecture Plan

Status: **Implemented, not yet verified** (spec agreed and implemented 2026-12-19; build, tests and the migration on the real database still to run)

Decisions taken with the user:
1. A rule holds a **list of conditions** instead of one `Pattern`. Each condition has its own field, match type and pattern, and is either an **include** or an **exclude** condition. Example: Description contains "Bcmc" **or** Description contains "Bancontact", **and not** Notes contains "terugbetaling".
2. The conditions are stored as a **JSON column** on `CategoryRules` (no child table). Nothing needs to query single conditions in SQL.
3. **Existing rules must keep working:** the migration converts every rule in the database to the new shape, and the rules match exactly as before. Old (v1) **export files** don't need to import any more.
4. **No "Merge rules" action**: you combine existing rules by hand in the editor.

Prepares: `feature-recurring-payments.md` (a payee-specific rule identifies one payee even when its bank text changes).

## 1. User Story

### Description

As a user, I want one rule per merchant even when the bank text for that merchant changes (`Bcmc` → `Bancontact`, another branch, a new payment processor). I also want to leave out the transactions that look alike but don't belong (a refund, another shop with a similar name), instead of keeping several rules in sync.

### Matching semantics

- A rule matches a transaction when **at least one include condition** matches **and no exclude condition** matches, and the existing rule-level filters still hold (transaction type, min/max amount). Disabled rules never match.
- A condition matches exactly as a rule matches today: `CategoryRuleEvaluator.MatchText`, with the same whitespace normalisation, case-insensitive comparison, regex timeout, and `AnyText` meaning Description, Recipient or Notes.
- An exclude condition on an empty field does not match (so it does not block the rule). Same as include conditions today.
- A rule needs at least one include condition. A rule with only exclude conditions is invalid.
- Priority order and "first matching rule wins" are unchanged.
- Out of scope in v1: AND between include conditions (for example "Description contains X **and** Notes contains Y"). See open questions.

### Data model

```csharp
public sealed record RuleCondition(
    RuleMatchField Field,
    RuleMatchType MatchType,
    string Pattern,
    bool IsExclude = false);
```

- `CategoryRule.Conditions` (`List<RuleCondition>`) is one TEXT column holding a JSON array, mapped with a value converter (`CategoryRuleConfiguration.ConditionsJsonOptions`: camelCase, enums by name). It replaces `MatchField`, `MatchType` and `Pattern`.
- `CategoryRuleDto`, `CreateCategoryRuleRequest` and `UpdateCategoryRuleRequest` carry `IReadOnlyList<RuleCondition> Conditions` instead of the three fields.
- Limits: at most 20 conditions per rule, each pattern 1-500 characters after trimming, each regex validated as today (`INVALID_REGEX` names the condition's position). New error codes: `NO_INCLUDE_CONDITION`, `TOO_MANY_CONDITIONS`.
- Empty rule name: falls back to the first include pattern (today: the pattern).

### Migration

- `20261219120000_ConvertCategoryRulesToConditions` (written by hand): adds the `Conditions` column, fills it for every existing rule with one include condition built from its `MatchField`, `MatchType` and `Pattern` (SQL `json_array(json_object(...))` in the shape the value converter reads), then drops the three old columns with plain `ALTER TABLE ... DROP COLUMN`. The app applies it on startup (`MigrateAsync` in `Program.cs`).
- Check after the migration: the rule list, the test playground and "Apply rules to existing transactions" give the same results as before for the existing rules.

### Acceptance Criteria

- [ ] `CategoryRuleEvaluator.IsMatch` implements the semantics above; `Evaluate` is unchanged apart from that. `RuleMatchResult.MatchedCondition` reports the first include condition that matched, for the playground.
- [ ] Every place that loads rules into `CategoryRuleDto` uses the new shape: `CategoryRuleService` (get, create, update, apply to existing), `JsonImportService`, `PayPalEnrichmentService`, `VisaEnrichmentService`, `CategoryTransferService`.
- [ ] Rule editor (`CategoryRules.razor` modal): a list of condition rows (Include/Exclude, Field, Match type, Pattern, remove button) plus "Add condition". A new rule starts with one include row. Inline error when no include condition is left. The rule-level fields (category, subcategory, type, amounts, refund, enabled) stay as they are.
- [ ] Rules table: shows the conditions compactly, for example `Description contains "Bcmc" or "Bancontact"` and then `except Notes contains "terugbetaling"`, with consecutive conditions on the same field and match type grouped together.
- [ ] Test playground: on a match, also shows the include condition that matched.
- [ ] JSON export/import (`CategoryTransferDocument`): `CurrentFormatVersion` becomes 2 and each rule item has `Conditions` (`Field`, `MatchType`, `Pattern`, `IsExclude`) instead of `MatchField`/`MatchType`/`Pattern`. Version 1 files are rejected with the existing unsupported-version error. The duplicate fingerprint uses the normalised conditions sorted, so the same conditions in another order count as a duplicate.

### Non-Functional Requirements

- Evaluation stays in memory and allocation-light: no new database round trips per transaction.
- Imports of large files are not slower in a noticeable way (rules are still loaded once per import).

## 2. Affected Components

| Layer | File | Change |
|---|---|---|
| Models | `Models/Entities/CategoryRule.cs`, `Models/Entities/RuleCondition.cs` (new, or in DTOs if it is a shared record), `Models/DTOs/CategoryRuleDtos.cs`, `Models/DTOs/CategoryTransferDtos.cs` | conditions list replaces the three fields; transfer v2 |
| Data | `Data/Configurations/CategoryRuleConfiguration.cs`, new migration | JSON column, data migration |
| Services | `Services/Rules/CategoryRuleEvaluator.cs`, `CategoryRuleService.cs`, `Services/Categories/CategoryTransferService.cs`, `Services/Json/JsonImportService.cs`, `Services/PayPal/PayPalEnrichmentService.cs`, `Services/Visa/VisaEnrichmentService.cs` | semantics, validation, new DTO shape |
| Components | `Components/Pages/CategoryRules.razor` | condition editor, table display, playground |

## 3. Tests

- `CategoryRuleEvaluatorTests`: any include matches; no include matches → no match; an exclude blocks the match; an exclude on an empty field doesn't block; mixed fields and match types in one rule; regex include plus contains exclude; the rule-level type/amount filters still apply; the matched condition's position is reported.
- `CategoryRuleServiceTests`: create/update validation (no include condition, too many conditions, invalid regex reports its position, pattern too long); default name from the first include.
- `CategoryTransferServiceTests`: v2 round trip with include and exclude conditions; fingerprint ignores condition order; versions other than 2 are rejected.
- Migration: no automated test (decided with the user); checked by hand on the real database (see Migration above).
- bUnit (`CategoryRules`): add/remove condition rows, the include/exclude toggle, the inline error with no include, the table shows grouped conditions.

## 4. Open Questions

1. AND between include conditions ("Description contains X **and** Notes contains Y")? Needs condition groups; add only if a real case comes up.
2. Should the Transactions page offer "Add this description to rule…" (append a condition to an existing rule from a transaction)? Fits well with this feature; it could be a small follow-up.
