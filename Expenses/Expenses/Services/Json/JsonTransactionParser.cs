using System.Globalization;
using System.Text.Json;
using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Json;

public sealed class JsonTransactionParser : IJsonTransactionParser
{
    private static readonly string[] SupportedDateFormats =
    [
        "yyyy-MM-dd",
        "yyyy/MM/dd",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "dd-MM-yyyy",
        "d-M-yyyy",
        "MM/dd/yyyy",
        "M/d/yyyy"
    ];

    public Task<Result<JsonParseResult>> ParseAsync(string jsonPayload, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return Task.FromResult(Result<JsonParseResult>.Failure("JSON payload cannot be empty.", "EMPTY_JSON"));
        }

        try
        {
            using var document = JsonDocument.Parse(jsonPayload, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (!TryExtractTransactionsArray(document.RootElement, out var itemsElement, out var isBankApiPayload))
            {
                return Task.FromResult(Result<JsonParseResult>.Failure(
                    "JSON root must be an array of transactions, an object containing 'transactions', or an object containing 'data.transactions'.",
                    "INVALID_JSON_STRUCTURE"));
            }

            List<ParsedJsonTransaction> transactions = [];
            List<string> warnings = [];
            var index = 0;

            foreach (var item in itemsElement.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;

                if (item.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add($"Item #{index}: Expected a JSON object.");
                    continue;
                }

                if (!TryExtractDate(item, out var parsedDate))
                {
                    warnings.Add($"Item #{index}: Missing or invalid date.");
                    continue;
                }

                if (!TryGetPropertyIgnoreCase(item, "amount", out var amountProp) ||
                    !TryParseAmount(amountProp, out var parsedAmount) ||
                    parsedAmount <= 0)
                {
                    warnings.Add($"Item #{index}: Missing or invalid positive 'amount'.");
                    continue;
                }

                var description = GetOptionalString(item, "description");
                var comment = GetOptionalString(item, "comment");
                if (string.IsNullOrWhiteSpace(description))
                {
                    description = comment;
                }

                if (string.IsNullOrWhiteSpace(description))
                {
                    warnings.Add($"Item #{index}: Missing or empty 'description'.");
                    continue;
                }

                var type = ResolveTransactionType(item);

                // The bank API's "category" (CASH, INCOME, ...) is the bank's own payment classification,
                // not one of the user's categories, so it is never imported. Categories there come from rules.
                var isBankItem = isBankApiPayload || IsBankApiItem(item);
                var categoryName = isBankItem ? null : GetOptionalString(item, "category", "categoryName");
                var subcategoryName = isBankItem ? null : GetOptionalString(item, "subcategory", "subcategoryName");
                var notes = GetOptionalString(item, "notes") ??
                            (!string.Equals(comment, description, StringComparison.Ordinal) ? comment : null);
                var recipient = GetOptionalRecipient(item);
                // Bank API payloads have no transaction groups.
                var transactionGroupName = isBankItem ? null : GetOptionalString(item, "transactionGroup", "transactionGroupName");

                transactions.Add(new ParsedJsonTransaction(
                    ItemIndex: index,
                    Date: parsedDate,
                    Amount: decimal.Round(parsedAmount, 2, MidpointRounding.AwayFromZero),
                    Description: description,
                    Type: type,
                    CategoryName: categoryName,
                    SubcategoryName: subcategoryName,
                    Notes: notes,
                    Recipient: recipient,
                    TransactionGroupName: transactionGroupName));
            }

            return Task.FromResult(Result<JsonParseResult>.Success(new JsonParseResult(transactions, warnings)));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Result<JsonParseResult>.Failure(
                $"Invalid JSON syntax: {ex.Message}",
                "INVALID_JSON"));
        }
    }

    private static bool IsBankApiItem(JsonElement item) =>
        TryGetPropertyIgnoreCase(item, "isIncoming", out _) ||
        TryGetPropertyIgnoreCase(item, "operationType", out _);

    private static bool TryExtractTransactionsArray(JsonElement root, out JsonElement transactionsArray, out bool isBankApiPayload)
    {
        isBankApiPayload = false;

        if (root.ValueKind == JsonValueKind.Array)
        {
            transactionsArray = root;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(root, "transactions", out var directArray) &&
                directArray.ValueKind == JsonValueKind.Array)
            {
                transactionsArray = directArray;
                return true;
            }

            if (TryGetPropertyIgnoreCase(root, "data", out var dataObj) &&
                dataObj.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(dataObj, "transactions", out var nestedArray) &&
                nestedArray.ValueKind == JsonValueKind.Array)
            {
                transactionsArray = nestedArray;
                isBankApiPayload = true;
                return true;
            }
        }

        transactionsArray = default;
        return false;
    }

    private static bool TryExtractDate(JsonElement item, out DateOnly date)
    {
        string[] dateFields = ["date", "transactionDateTime", "dateTime", "valueDate"];
        foreach (var field in dateFields)
        {
            if (TryGetPropertyIgnoreCase(item, field, out var prop) && TryParseDate(prop, out date))
            {
                return true;
            }
        }

        date = default;
        return false;
    }

    private static TransactionType ResolveTransactionType(JsonElement item)
    {
        if (TryGetPropertyIgnoreCase(item, "isIncoming", out var incomingProp) &&
            (incomingProp.ValueKind == JsonValueKind.True || incomingProp.ValueKind == JsonValueKind.False))
        {
            return incomingProp.GetBoolean() ? TransactionType.Income : TransactionType.Expense;
        }

        if (TryGetPropertyIgnoreCase(item, "operationType", out var opProp) &&
            opProp.ValueKind == JsonValueKind.String)
        {
            var op = opProp.GetString()?.Trim().ToUpperInvariant();
            if (op is "C" or "CR" or "CREDIT")
            {
                return TransactionType.Income;
            }

            if (op is "D" or "DR" or "DEBIT")
            {
                return TransactionType.Expense;
            }
        }

        if (TryGetPropertyIgnoreCase(item, "type", out var typeProp) &&
            TryParseStandardTransactionType(typeProp, out var parsedType))
        {
            return parsedType;
        }

        if (TryGetPropertyIgnoreCase(item, "transactionType", out var txTypeProp) &&
            TryParseStandardTransactionType(txTypeProp, out parsedType))
        {
            return parsedType;
        }

        return TransactionType.Expense;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? GetOptionalRecipient(JsonElement element)
    {
        var direct = GetOptionalString(
            element,
            "recipient",
            "recipientName",
            "counterParty",
            "counterPartyName",
            "counterparty",
            "counterpartyName",
            "merchant",
            "merchantName",
            "payee",
            "beneficiary",
            "creditorName",
            "debtorName");

        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        foreach (var objectKey in new[] { "counterParty", "counterparty", "recipient", "merchant" })
        {
            if (TryGetPropertyIgnoreCase(element, objectKey, out var nested) &&
                nested.ValueKind == JsonValueKind.Object)
            {
                var nestedName = GetOptionalString(nested, "name", "displayName", "title");
                if (!string.IsNullOrWhiteSpace(nestedName))
                {
                    return nestedName;
                }
            }
        }

        return null;
    }

    private static string? GetOptionalString(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static bool TryParseDate(JsonElement element, out DateOnly date)
    {
        date = default;

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var unixTimestamp))
        {
            try
            {
                // Treat values >= 100 billion as milliseconds; otherwise seconds
                var dto = Math.Abs(unixTimestamp) >= 100_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unixTimestamp)
                    : DateTimeOffset.FromUnixTimeSeconds(unixTimestamp);
                date = DateOnly.FromDateTime(dto.UtcDateTime);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (DateOnly.TryParseExact(raw, SupportedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dtoParsed))
        {
            date = DateOnly.FromDateTime(dtoParsed.UtcDateTime);
            return true;
        }

        return DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static bool TryParseAmount(JsonElement element, out decimal amount)
    {
        amount = 0m;
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDecimal(out amount);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            raw = raw.Replace("€", string.Empty, StringComparison.Ordinal)
                     .Replace("$", string.Empty, StringComparison.Ordinal)
                     .Trim();

            return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);
        }

        return false;
    }

    private static bool TryParseStandardTransactionType(JsonElement element, out TransactionType type)
    {
        type = TransactionType.Expense;

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var intVal))
        {
            if (Enum.IsDefined(typeof(TransactionType), intVal))
            {
                type = (TransactionType)intVal;
                return true;
            }

            return false;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            return Enum.TryParse(raw, ignoreCase: true, out type) && Enum.IsDefined(type);
        }

        return false;
    }
}
