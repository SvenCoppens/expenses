# Expense Domain: Transactions, Imports, Duplicates & Categories

This describes what the code does today. When you change one of these rules, update this file in the same change.

## 1. Transactions

A `Transaction` belongs to one user and has a `Date` (`DateOnly`), a **positive** `Amount` (`decimal`, > 0 and ≤ 1,000,000,000), a `Description` (max 250), optional `Notes` (max 1000), a `Type`, a `PaymentMethod`, an optional category + subcategory and an optional `TransactionGroupId`.

The direction of money is in `Type`, never in the sign of `Amount`:

| Type | Meaning | Effect on spending |
|---|---|---|
| `Expense` | Money spent | Adds to its category |
| `Refund` | Money paid back for an earlier expense (shared costs, returns, insurance) | Subtracts from its category; not income |
| `Income` | Salary and other earnings | None |
| `Transfer` | Moving money between own accounts (savings, card settlements) | None |

Always build spending totals with `TransactionType.SpendAmount(amount)` / `AffectsSpending()`; never sum `Amount` by hand. Enum values are stored as integers: never renumber.

`PaymentMethod` (`Bank`, `MealVouchers`, `MobilityBudget`, `Cash`) says how it was paid, independent of the category.

---

## 2. Imports & Enrichment

Every source is parse → preview (writes nothing) → confirm/apply (one save). See `@agents/standards/global/development.md` section 3 for the code pattern.

| Source | Folder | What it does |
|---|---|---|
| CSV bank statement | `Services/Csv` | Adds transactions. Delimiter is auto-detected. Two layouts: standard columns (`Date, Amount, Description, Category, Subcategory, TransactionType`) or a side-by-side "Expenses / Income" sheet. Dates `dd/MM/yyyy`, `dd-MM-yyyy`, `yyyy-MM-dd`, `dd/MM/yy`; `1.234,56` and `1,234.56` amounts; the sign is dropped (the layout or `TransactionType` column gives the direction). Rules are not applied. |
| Bank JSON | `Services/Json` | Adds transactions from a bank JSON export and applies the user's rules to them. |
| PayPal activity | `Services/PayPal` | Doesn't add rows. Matches existing bank transactions whose description mentions PayPal (same type and amount, bank date 3 days before to 10 days after the PayPal date, closest pair first, 1-to-1), then proposes the real merchant as description/notes and a rule-based category. By default only uncategorized transactions are re-categorized. |
| Visa statement | `Services/Visa` | Adds the individual card purchases of each monthly statement and finds the bank payment that settled that month (exact amount, within the month + 25 days). That settlement is proposed to become a `Transfer`, so the purchases aren't counted twice. |

Imported text is trimmed and truncated with `ImportText`; categories named in a file are found or created (case-insensitive, trimmed) with `ImportCategoryResolver`; groups with `TransactionGroupImportResolver`.

---

## 3. Duplicate Detection (on import)

`ImportDuplicateDetector` flags an imported row as a duplicate of an existing transaction of the same user when all of these hold:

1. **Same amount**, exactly.
2. **Date within ±`WindowDays`** (currently **1 day**), the only place this window is defined.
3. **Similar description**, any of:
   - equal ignoring case;
   - after normalising (letters and digits only, upper case), the shorter text (≥ 3 characters) is contained in the longer one;
   - they share one meaningful token: a word of ≥ 4 characters that is not a generic bank word (`BCMC`, `SEPA`, `VISA`, `BANCONTACT`, `PAYMENT`, `BETALING`, `PAYCONIQ`, ...).

Flagged rows appear in the preview with a reason (`DescribeMatch`) and are **unselected by default**; the user can still import them. There is no hashing or fingerprint, no merge/link action, and rows inside the same file are not compared with each other.

---

## 4. Categories

- **Per user, two levels.** A main category has `ParentCategoryId = null`; a subcategory points at its main category. No deeper nesting and no seeded system categories: users create them, or imports create them from names in the file.
- **Assignment rule.** A transaction, rule or group override has a main category and optionally one of its subcategories, never a subcategory in the main-category slot. `CategoryAssignmentValidator` is the only place that checks this.
- **Essential vs discretionary.** A main category always has a `Necessity`; a subcategory's `null` means "inherit". `SpendingNecessityResolver` resolves it (uncategorized = discretionary).
- **Colour.** `CategoryColorResolver`: the configured colour, otherwise a stable fallback from the name.
- **Moving** (`CategoryTransferService`) carries the transactions and rules that use the category along. **Deleting** a category in use asks first, then uncategorizes its transactions and deletes its rules (`CategoryService.DeleteCategoryAndUncategorizeAsync`).

---

## 5. Category Rules (auto-categorization)

A `CategoryRule` assigns a category (and optional subcategory) to matching transactions:

- **Conditions** (stored as JSON): each has a field (`Description`, `Recipient`, `Notes`, `AnyText`), a match type (`Contains`, `Equals`, `StartsWith`, `Regex`) and a pattern. A rule matches when **any include** condition matches and **no exclude** condition matches. Matching ignores case and collapses whitespace; regex has a 100 ms timeout.
- **Filters**: optional transaction type, min and max amount.
- **Order**: lowest `Priority` first, then oldest; the first matching enabled rule wins (`CategoryRuleEvaluator`).
- **`MarkAsRefund`**: a matching `Income` transaction becomes a `Refund`.
- **When rules run**: on JSON import, PayPal and Visa enrichment, and on demand via "Apply to existing transactions" on the Rules page. CSV import does not run rules yet (planned in `agents/specs/feature-csv-import-category-rules.md`). There is no automatic "create a rule from this edit" prompt.

`Recipient` is only filled during JSON import (the bank's counterparty) and PayPal enrichment (the merchant); it isn't stored on the transaction. So in Visa enrichment, "Apply to existing" and payee recognition (below), `Recipient` conditions (include or exclude) never match.

**Rules are also the payees.** Recurring payments and the new-merchant signal recognise who was paid by the rule that matches the expense (`Insights/RulePayees`, first enabled rule by priority). Expenses no rule matches have no payee; unenriched PayPal debits (mention PayPal, don't start with `PayPal - `, see `PayPal/PayPalText`) are left out. A user's verdict on a recurring payment (`RecurringPaymentPreference`: Confirmed / Ignored) belongs to the rule and is deleted with it.

---

## 6. Transaction Groups

A `TransactionGroup` links related expenses and refunds (an evening out, a trip) so they can be shown as one item. A transaction is in at most one group; a group without members is deleted (`TransactionGroupCleanup`). Nothing about the amount is stored; `TransactionGroupCalculator` derives:

- **Net**: expenses minus refunds.
- **Date**: the earliest expense (the earliest member when there are only refunds).
- **Category**: the group's override when set, otherwise the category of its largest categorized expense.

Pages that show spending offer a "Transaction groups | Items" switch; `SpendingEntryBuilder` applies it, so the dashboard and Insights count groups the same way.
