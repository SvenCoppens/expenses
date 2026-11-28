using System.Globalization;
using System.Text;
using System.Text.Json;
using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Visa;

public sealed class VisaStatementParser : IVisaStatementParser
{
    public Task<Result<VisaParseResult>> ParseAsync(string jsonPayload, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return Task.FromResult(Result<VisaParseResult>.Failure("Visa JSON payload cannot be empty.", "EMPTY_JSON"));
        }

        try
        {
            using var document = JsonDocument.Parse(jsonPayload, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (!TryExtractStatementsArray(document.RootElement, out var statementsElement))
            {
                return Task.FromResult(Result<VisaParseResult>.Failure(
                    "Visa JSON must contain a 'data' array of monthly statements or be a JSON array.",
                    "INVALID_JSON_STRUCTURE"));
            }

            List<ParsedVisaStatement> statements = [];
            List<string> warnings = [];
            var statementIndex = 0;
            var globalItemIndex = 0;

            foreach (var stmtEl in statementsElement.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                statementIndex++;

                if (stmtEl.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add($"Statement #{statementIndex}: Expected a JSON object.");
                    continue;
                }

                if (!TryParseIntProperty(stmtEl, "month", out var month) || month < 1 || month > 12)
                {
                    warnings.Add($"Statement #{statementIndex}: Missing or invalid 'month'.");
                    continue;
                }

                if (!TryParseIntProperty(stmtEl, "year", out var year) || year < 1900 || year > 2200)
                {
                    warnings.Add($"Statement #{statementIndex}: Missing or invalid 'year'.");
                    continue;
                }

                if (!TryGetPropertyIgnoreCase(stmtEl, "transactions", out var txArray) ||
                    txArray.ValueKind != JsonValueKind.Array)
                {
                    warnings.Add($"Statement {month:D2}/{year}: Missing 'transactions' array.");
                    continue;
                }

                List<ParsedVisaTransaction> parsedTransactions = [];
                var txLocalIndex = 0;

                foreach (var txEl in txArray.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    txLocalIndex++;
                    globalItemIndex++;

                    if (txEl.ValueKind != JsonValueKind.Object)
                    {
                        warnings.Add($"Statement {month:D2}/{year} item #{txLocalIndex}: Expected a JSON object.");
                        continue;
                    }

                    if (!TryExtractDate(txEl, out var txDate))
                    {
                        warnings.Add($"Statement {month:D2}/{year} item #{txLocalIndex}: Missing or invalid 'operationDate'.");
                        continue;
                    }

                    if (!TryGetPropertyIgnoreCase(txEl, "amount", out var amountProp) ||
                        !TryParseAmount(amountProp, out var rawAmount) ||
                        rawAmount == 0)
                    {
                        warnings.Add($"Statement {month:D2}/{year} item #{txLocalIndex}: Missing or invalid 'amount'.");
                        continue;
                    }

                    var absAmount = decimal.Round(Math.Abs(rawAmount), 2, MidpointRounding.AwayFromZero);
                    var type = ResolveTransactionType(txEl, rawAmount);
                    var isUpcoming = GetOptionalBool(txEl, "isUpcoming");

                    var destAccount = NormalizeWhitespace(GetOptionalString(txEl, "destAccount", "merchant", "description"));
                    var message = NormalizeWhitespace(GetOptionalString(txEl, "message", "comment", "details"));

                    var description = !string.IsNullOrWhiteSpace(destAccount)
                        ? destAccount
                        : message;

                    if (string.IsNullOrWhiteSpace(description))
                    {
                        warnings.Add($"Statement {month:D2}/{year} item #{txLocalIndex}: Missing 'destAccount' and 'message'.");
                        continue;
                    }

                    long? txNumber = null;
                    if (TryGetPropertyIgnoreCase(txEl, "transactionNumber", out var numProp) &&
                        numProp.ValueKind == JsonValueKind.Number &&
                        numProp.TryGetInt64(out var parsedNum))
                    {
                        txNumber = parsedNum;
                    }

                    var notes = BuildNotes(year, month, message, description);

                    parsedTransactions.Add(new ParsedVisaTransaction(
                        ItemIndex: globalItemIndex,
                        Year: year,
                        Month: month,
                        Date: txDate,
                        Amount: absAmount,
                        Type: type,
                        Description: description,
                        Notes: notes,
                        IsUpcoming: isUpcoming,
                        TransactionNumber: txNumber));
                }

                decimal expends = 0m;
                if (TryGetPropertyIgnoreCase(stmtEl, "expends", out var expendsProp) &&
                    TryParseAmount(expendsProp, out var parsedExpends))
                {
                    expends = decimal.Round(Math.Abs(parsedExpends), 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    expends = parsedTransactions
                        .Where(t => !t.IsUpcoming)
                        .Sum(t => t.Type == TransactionType.Expense ? t.Amount : -t.Amount);
                    expends = decimal.Round(Math.Max(0m, expends), 2, MidpointRounding.AwayFromZero);
                }

                statements.Add(new ParsedVisaStatement(
                    Year: year,
                    Month: month,
                    Expends: expends,
                    Transactions: parsedTransactions));
            }

            return Task.FromResult(Result<VisaParseResult>.Success(new VisaParseResult(statements, warnings)));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(Result<VisaParseResult>.Failure(
                $"Invalid JSON syntax: {ex.Message}",
                "INVALID_JSON"));
        }
    }

    private static bool TryExtractStatementsArray(JsonElement root, out JsonElement array)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Object &&
            TryGetPropertyIgnoreCase(root, "data", out var dataProp) &&
            dataProp.ValueKind == JsonValueKind.Array)
        {
            array = dataProp;
            return true;
        }

        array = default;
        return false;
    }

    private static TransactionType ResolveTransactionType(JsonElement txEl, decimal rawAmount)
    {
        var opCode = GetOptionalString(txEl, "typeOperationCode")?.ToUpperInvariant();
        if (opCode is "C" or "CR" or "CREDIT")
        {
            return TransactionType.Income;
        }

        if (opCode is "D" or "DR" or "DEBIT")
        {
            return TransactionType.Expense;
        }

        var op = GetOptionalString(txEl, "typeOperation")?.ToUpperInvariant();
        if (op is "INCOMING" or "CREDIT")
        {
            return TransactionType.Income;
        }

        if (op is "OUTGOING" or "DEBIT")
        {
            return TransactionType.Expense;
        }

        return rawAmount < 0 ? TransactionType.Income : TransactionType.Expense;
    }

    private static string BuildNotes(int year, int month, string? message, string description)
    {
        var prefix = $"Visa {month:D2}/{year}";
        if (string.IsNullOrWhiteSpace(message) ||
            string.Equals(message, description, StringComparison.OrdinalIgnoreCase))
        {
            return prefix;
        }

        var combined = $"{prefix} | {message}";
        return combined.Length > 500 ? combined[..500] : combined;
    }

    private static string? NormalizeWhitespace(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var sb = new StringBuilder(input.Length);
        var prevSpace = false;

        foreach (var ch in input.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        return sb.ToString();
    }

    private static bool TryExtractDate(JsonElement item, out DateOnly date)
    {
        foreach (var field in new[] { "operationDate", "date", "transactionDateTime", "valueDate" })
        {
            if (TryGetPropertyIgnoreCase(item, field, out var prop) && TryParseDate(prop, out date))
            {
                return true;
            }
        }

        date = default;
        return false;
    }

    private static bool TryParseDate(JsonElement element, out DateOnly date)
    {
        date = default;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            date = DateOnly.FromDateTime(dto.UtcDateTime);
            return true;
        }

        return DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static bool TryParseIntProperty(JsonElement element, string propertyName, out int value)
    {
        value = 0;
        if (!TryGetPropertyIgnoreCase(element, propertyName, out var prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.Number)
        {
            return prop.TryGetInt32(out value);
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            return int.TryParse(prop.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        return false;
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

    private static bool GetOptionalBool(JsonElement element, string propertyName)
    {
        return TryGetPropertyIgnoreCase(element, propertyName, out var prop) &&
               prop.ValueKind == JsonValueKind.True;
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
}
