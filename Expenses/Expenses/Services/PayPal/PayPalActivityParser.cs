using System.Globalization;
using System.Text;
using System.Text.Json;
using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.PayPal;

public sealed class PayPalActivityParser : IPayPalActivityParser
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

    private static readonly HashSet<string> IgnoredStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cancelled",
        "Canceled",
        "Denied",
        "Failed",
        "Voided",
        "Expired"
    };

    private static readonly HashSet<string> InternalFundingTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bank Deposit to PP Account",
        "Add Funds from a Bank Account",
        "General Card Deposit",
        "General Withdrawal",
        "Withdraw Funds to a Bank Account"
    };

    public Task<Result<PayPalParseResult>> ParseAsync(string payload, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(payload))
        {
            return Task.FromResult(Result<PayPalParseResult>.Failure("PayPal export content cannot be empty.", "EMPTY_PAYLOAD"));
        }

        var trimmed = payload.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return Task.FromResult(ParseJson(trimmed, cancellationToken));
        }

        return Task.FromResult(ParseCsv(trimmed, cancellationToken));
    }

    private static Result<PayPalParseResult> ParseJson(string jsonPayload, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(jsonPayload, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (!TryExtractJsonArray(document.RootElement, out var itemsElement))
            {
                return Result<PayPalParseResult>.Failure(
                    "PayPal JSON must be an array or contain 'transactions', 'data.transactions', or 'transaction_details'.",
                    "INVALID_JSON_STRUCTURE");
            }

            List<ParsedPayPalActivity> activities = [];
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

                // Support both flat objects and PayPal Transaction Search API 'transaction_info' + 'payer_info' shape
                var infoObj = TryGetPropertyIgnoreCase(item, "transaction_info", out var txInfo) && txInfo.ValueKind == JsonValueKind.Object
                    ? txInfo
                    : item;

                var status = GetOptionalString(infoObj, "status", "transaction_status");
                if (!string.IsNullOrWhiteSpace(status) && IgnoredStatuses.Contains(status))
                {
                    continue;
                }

                if (!TryExtractDate(infoObj, out var date) && !TryExtractDate(item, out date))
                {
                    warnings.Add($"Item #{index}: Missing or invalid date.");
                    continue;
                }

                if (!TryExtractSignedAmount(infoObj, out var signedAmount) && !TryExtractSignedAmount(item, out signedAmount))
                {
                    warnings.Add($"Item #{index}: Missing or invalid amount.");
                    continue;
                }

                if (signedAmount == 0)
                {
                    continue;
                }

                var merchant = ExtractJsonMerchant(item, infoObj);
                if (string.IsNullOrWhiteSpace(merchant))
                {
                    warnings.Add($"Item #{index}: Missing merchant/recipient name.");
                    continue;
                }

                var itemTitle = GetOptionalString(infoObj, "itemTitle", "item_title", "subject", "title");
                var note = GetOptionalString(infoObj, "note", "notes", "transaction_note", "description");
                var txnId = GetOptionalString(infoObj, "transaction_id", "transactionId", "id", "referenceTxnId");

                var type = signedAmount < 0 ? TransactionType.Expense : TransactionType.Income;
                if (TryGetPropertyIgnoreCase(infoObj, "type", out var typeProp) &&
                    typeProp.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<TransactionType>(typeProp.GetString(), ignoreCase: true, out var explicitType))
                {
                    type = explicitType;
                }

                activities.Add(new ParsedPayPalActivity(
                    ItemIndex: index,
                    Date: date,
                    Amount: decimal.Round(Math.Abs(signedAmount), 2, MidpointRounding.AwayFromZero),
                    Type: type,
                    MerchantName: merchant.Trim(),
                    ItemTitle: string.Equals(itemTitle, merchant, StringComparison.OrdinalIgnoreCase) ? null : itemTitle,
                    Notes: note,
                    PayPalTransactionId: txnId));
            }

            return Result<PayPalParseResult>.Success(new PayPalParseResult(activities, warnings));
        }
        catch (JsonException ex)
        {
            return Result<PayPalParseResult>.Failure($"Invalid JSON syntax: {ex.Message}", "INVALID_JSON");
        }
    }

    private static Result<PayPalParseResult> ParseCsv(string csvContent, CancellationToken cancellationToken)
    {
        var delimiter = DetectDelimiter(csvContent);
        var rows = ReadAllCsvRows(csvContent, delimiter);

        if (rows.Count < 2)
        {
            return Result<PayPalParseResult>.Failure("PayPal CSV must contain a header row and at least one data row.", "EMPTY_CSV");
        }

        // Find header row (PayPal CSVs sometimes have metadata lines or BOM at the top)
        var headerIndex = -1;
        Dictionary<string, int> colMap = new(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < Math.Min(rows.Count, 10); i++)
        {
            var row = rows[i];
            var tempMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < row.Count; c++)
            {
                var header = row[c].Trim().Trim('\uFEFF');
                if (!string.IsNullOrWhiteSpace(header) && !tempMap.ContainsKey(header))
                {
                    tempMap[header] = c;
                }
            }

            if (tempMap.ContainsKey("Date") &&
                (tempMap.ContainsKey("Gross") || tempMap.ContainsKey("Amount") || tempMap.ContainsKey("Net")) &&
                (tempMap.ContainsKey("Name") || tempMap.ContainsKey("To Email Address") || tempMap.ContainsKey("Item Title")))
            {
                headerIndex = i;
                colMap = tempMap;
                break;
            }
        }

        if (headerIndex < 0)
        {
            return Result<PayPalParseResult>.Failure(
                "Could not recognize PayPal CSV headers. Expected columns like Date, Name, Gross/Amount.",
                "UNRECOGNIZED_PAYPAL_CSV");
        }

        List<ParsedPayPalActivity> activities = [];
        List<string> warnings = [];

        for (var i = headerIndex + 1; i < rows.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[i];
            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            var status = GetCsvCell(row, colMap, "Status");
            if (!string.IsNullOrWhiteSpace(status) && IgnoredStatuses.Contains(status))
            {
                continue;
            }

            var ppType = GetCsvCell(row, colMap, "Type");
            if (!string.IsNullOrWhiteSpace(ppType) && InternalFundingTypes.Contains(ppType))
            {
                continue;
            }

            var dateRaw = GetCsvCell(row, colMap, "Date");
            if (!TryParseDateString(dateRaw, out var parsedDate))
            {
                warnings.Add($"Row {i + 1}: Invalid date '{dateRaw}'.");
                continue;
            }

            var amountRaw = GetCsvCell(row, colMap, "Gross", "Amount", "Net");
            if (!TryParseAmountString(amountRaw, out var signedAmount) || signedAmount == 0)
            {
                warnings.Add($"Row {i + 1}: Missing or invalid amount '{amountRaw}'.");
                continue;
            }

            var merchant = GetCsvCell(row, colMap, "Name", "Merchant", "Recipient", "To Email Address", "From Email Address");
            var itemTitle = GetCsvCell(row, colMap, "Item Title", "Subject");
            if (string.IsNullOrWhiteSpace(merchant))
            {
                merchant = itemTitle;
            }

            if (string.IsNullOrWhiteSpace(merchant))
            {
                // Funding/transfer rows often have no merchant name
                continue;
            }

            var note = GetCsvCell(row, colMap, "Note", "Memo");
            var txnId = GetCsvCell(row, colMap, "Transaction ID", "Reference Txn ID");

            activities.Add(new ParsedPayPalActivity(
                ItemIndex: i + 1,
                Date: parsedDate,
                Amount: decimal.Round(Math.Abs(signedAmount), 2, MidpointRounding.AwayFromZero),
                Type: signedAmount < 0 ? TransactionType.Expense : TransactionType.Income,
                MerchantName: merchant.Trim(),
                ItemTitle: string.IsNullOrWhiteSpace(itemTitle) || string.Equals(itemTitle, merchant, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : itemTitle.Trim(),
                Notes: string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                PayPalTransactionId: string.IsNullOrWhiteSpace(txnId) ? null : txnId.Trim()));
        }

        return Result<PayPalParseResult>.Success(new PayPalParseResult(activities, warnings));
    }

    private static bool TryExtractJsonArray(JsonElement root, out JsonElement array)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "transactions", "transaction_details", "activities", "items" })
            {
                if (TryGetPropertyIgnoreCase(root, key, out var direct) && direct.ValueKind == JsonValueKind.Array)
                {
                    array = direct;
                    return true;
                }
            }

            if (TryGetPropertyIgnoreCase(root, "data", out var dataObj) &&
                dataObj.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(dataObj, "transactions", out var nested) &&
                nested.ValueKind == JsonValueKind.Array)
            {
                array = nested;
                return true;
            }
        }

        array = default;
        return false;
    }

    private static string? ExtractJsonMerchant(JsonElement root, JsonElement infoObj)
    {
        var direct = GetOptionalString(
            infoObj,
            "name",
            "merchant",
            "merchantName",
            "recipient",
            "recipientName",
            "counterParty",
            "counterPartyName",
            "payee");

        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        if (TryGetPropertyIgnoreCase(root, "payer_info", out var payerInfo) && payerInfo.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(payerInfo, "payer_name", out var payerName) && payerName.ValueKind == JsonValueKind.Object)
            {
                var full = GetOptionalString(payerName, "alternate_full_name", "full_name");
                if (!string.IsNullOrWhiteSpace(full))
                {
                    return full;
                }

                var given = GetOptionalString(payerName, "given_name");
                var surname = GetOptionalString(payerName, "surname");
                var combined = $"{given} {surname}".Trim();
                if (!string.IsNullOrWhiteSpace(combined))
                {
                    return combined;
                }
            }

            var email = GetOptionalString(payerInfo, "email_address");
            if (!string.IsNullOrWhiteSpace(email))
            {
                return email;
            }
        }

        return GetOptionalString(infoObj, "itemTitle", "item_title", "subject", "description");
    }

    private static bool TryExtractDate(JsonElement element, out DateOnly date)
    {
        foreach (var key in new[] { "date", "transaction_initiation_date", "transactionDate", "createdAt" })
        {
            if (TryGetPropertyIgnoreCase(element, key, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                if (TryParseDateString(prop.GetString(), out date))
                {
                    return true;
                }
            }
        }

        date = default;
        return false;
    }

    private static bool TryExtractSignedAmount(JsonElement element, out decimal amount)
    {
        foreach (var key in new[] { "gross", "amount", "net", "transaction_amount" })
        {
            if (!TryGetPropertyIgnoreCase(element, key, out var prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out amount))
            {
                return true;
            }

            if (prop.ValueKind == JsonValueKind.String && TryParseAmountString(prop.GetString(), out amount))
            {
                return true;
            }

            if (prop.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(prop, "value", out var valProp))
            {
                if (valProp.ValueKind == JsonValueKind.Number && valProp.TryGetDecimal(out amount))
                {
                    return true;
                }

                if (valProp.ValueKind == JsonValueKind.String && TryParseAmountString(valProp.GetString(), out amount))
                {
                    return true;
                }
            }
        }

        amount = 0;
        return false;
    }

    private static bool TryParseDateString(string? raw, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (DateOnly.TryParseExact(trimmed, SupportedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            date = DateOnly.FromDateTime(dto.UtcDateTime);
            return true;
        }

        return DateOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static bool TryParseAmountString(string? raw, out decimal amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim()
            .Replace("€", "", StringComparison.Ordinal)
            .Replace("$", "", StringComparison.Ordinal)
            .Replace("£", "", StringComparison.Ordinal)
            .Replace("EUR", "", StringComparison.OrdinalIgnoreCase)
            .Replace("USD", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" ", "", StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        var hasComma = cleaned.Contains(',');
        var hasDot = cleaned.Contains('.');

        if (hasComma && hasDot)
        {
            if (cleaned.LastIndexOf(',') > cleaned.LastIndexOf('.'))
            {
                cleaned = cleaned.Replace(".", "", StringComparison.Ordinal).Replace(',', '.');
            }
            else
            {
                cleaned = cleaned.Replace(",", "", StringComparison.Ordinal);
            }
        }
        else if (hasComma)
        {
            var lastComma = cleaned.LastIndexOf(',');
            var digitsAfter = cleaned.Length - lastComma - 1;
            cleaned = digitsAfter is 1 or 2
                ? cleaned.Replace(',', '.')
                : cleaned.Replace(",", "", StringComparison.Ordinal);
        }

        return decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount);
    }

    private static char DetectDelimiter(string content)
    {
        using var reader = new StringReader(content);
        var firstLine = reader.ReadLine() ?? string.Empty;
        var commas = firstLine.Count(c => c == ',');
        var semicolons = firstLine.Count(c => c == ';');
        return semicolons > commas ? ';' : ',';
    }

    private static List<List<string>> ReadAllCsvRows(string content, char delimiter)
    {
        List<List<string>> rows = [];
        List<string> currentRow = [];
        var currentField = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(c);
                }
            }
            else
            {
                if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == delimiter)
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                }
                else if (c == '\r')
                {
                    if (i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i++;
                    }
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    rows.Add(currentRow);
                    currentRow = [];
                }
                else if (c == '\n')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    rows.Add(currentRow);
                    currentRow = [];
                }
                else
                {
                    currentField.Append(c);
                }
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static string? GetCsvCell(List<string> row, Dictionary<string, int> colMap, params string[] columnNames)
    {
        foreach (var col in columnNames)
        {
            if (colMap.TryGetValue(col, out var idx) && idx >= 0 && idx < row.Count)
            {
                var val = row[idx].Trim();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    private static string? GetOptionalString(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && prop.ValueKind == JsonValueKind.String)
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

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
        {
            return true;
        }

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
}
