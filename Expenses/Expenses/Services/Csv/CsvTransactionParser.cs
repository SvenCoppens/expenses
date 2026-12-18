using System.Globalization;
using System.Text;
using Expenses.Common;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;

namespace Expenses.Services.Csv;

public class CsvTransactionParser : ICsvTransactionParser
{
    public const int MaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB

    private static readonly string[] DateFormats =
    [
        "d/M/yyyy",
        "dd/MM/yyyy",
        "d-M-yyyy",
        "dd-MM-yyyy",
        "yyyy-MM-dd",
        "d/M/yy",
        "dd/MM/yy",
        "M/d/yyyy",
        "MM/dd/yyyy"
    ];

    public async Task<Result<CsvParseResult>> ParseAsync(Stream csvStream, CancellationToken cancellationToken = default)
    {
        if (csvStream is null)
        {
            return Result<CsvParseResult>.Failure("CSV stream cannot be null.", "INVALID_STREAM");
        }

        var (content, tooLarge) = await ReadStreamWithLimitAsync(csvStream, MaxFileSizeBytes, cancellationToken);
        if (tooLarge)
        {
            return Result<CsvParseResult>.Failure("CSV file size exceeds the 5 MB limit.", "FILE_TOO_LARGE");
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return Result<CsvParseResult>.Failure("The uploaded CSV file is empty.", "EMPTY_FILE");
        }

        var delimiter = DetectDelimiter(content);
        var rows = ReadAllRows(content, delimiter);

        if (rows.Count == 0)
        {
            return Result<CsvParseResult>.Failure("No rows could be read from the CSV file.", "EMPTY_FILE");
        }

        if (TryFindSideBySideLayout(rows, out var headerRowIndex, out var blocks))
        {
            return ParseSideBySideRows(rows, headerRowIndex, blocks);
        }

        if (TryFindStandardLayout(rows, out var stdHeaderIndex, out var stdColumns))
        {
            return ParseStandardRows(rows, stdHeaderIndex, stdColumns);
        }

        return Result<CsvParseResult>.Failure(
            "Could not recognize CSV headers. Expected either a side-by-side Expenses/Income sheet or standard columns (Date, Amount, Description, Category, Subcategory, TransactionType).",
            "UNRECOGNIZED_FORMAT");
    }

    private static async Task<(string Content, bool TooLarge)> ReadStreamWithLimitAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var memoryStream = new MemoryStream();
        var buffer = new byte[8192];
        var totalRead = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                return (string.Empty, true);
            }

            memoryStream.Write(buffer, 0, read);
        }

        memoryStream.Position = 0;
        using var reader = new StreamReader(memoryStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return (await reader.ReadToEndAsync(cancellationToken), false);
    }

    private static string DetectDelimiter(string content)
    {
        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Take(10)
            .ToList();

        var commaScore = 0;
        var semicolonScore = 0;
        var tabScore = 0;

        foreach (var line in lines)
        {
            commaScore += CountUnquoted(line, ',');
            semicolonScore += CountUnquoted(line, ';');
            tabScore += CountUnquoted(line, '\t');
        }

        if (tabScore > commaScore && tabScore > semicolonScore)
        {
            return "\t";
        }

        if (semicolonScore > commaScore)
        {
            return ";";
        }

        return ",";
    }

    private static int CountUnquoted(string line, char target)
    {
        var inQuotes = false;
        var count = 0;
        foreach (var ch in line)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && ch == target)
            {
                count++;
            }
        }
        return count;
    }

    private static List<string[]> ReadAllRows(string content, string delimiter)
    {
        var delimChar = delimiter[0];
        var rows = new List<string[]>();
        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];

            if (inQuotes)
            {
                if (ch == '"')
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
                    currentField.Append(ch);
                }
            }
            else
            {
                if (ch == '"' && currentField.Length == 0)
                {
                    inQuotes = true;
                }
                else if (ch == delimChar)
                {
                    currentRow.Add(currentField.ToString().Trim());
                    currentField.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i++;
                    }

                    currentRow.Add(currentField.ToString().Trim());
                    currentField.Clear();
                    rows.Add([.. currentRow]);
                    currentRow.Clear();
                }
                else
                {
                    currentField.Append(ch);
                }
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString().Trim());
            rows.Add([.. currentRow]);
        }

        return rows;
    }

    private sealed record SideBySideBlock(
        TransactionType Type,
        string Label,
        int DateCol,
        int AmountCol,
        int DescriptionCol,
        int CategoryCol
    );

    private static bool TryFindSideBySideLayout(
        List<string[]> rows,
        out int headerRowIndex,
        out List<SideBySideBlock> blocks)
    {
        headerRowIndex = -1;
        blocks = [];

        var searchLimit = Math.Min(rows.Count, 20);
        for (var r = 0; r < searchLimit; r++)
        {
            var row = rows[r];
            var dateColumns = new List<int>();

            for (var c = 0; c < row.Length; c++)
            {
                if (string.Equals(row[c].Trim(), "Date", StringComparison.OrdinalIgnoreCase))
                {
                    dateColumns.Add(c);
                }
            }

            if (dateColumns.Count < 2)
            {
                continue;
            }

            // Look for "Expenses" / "Income" labels in up to 3 rows above the header row
            var sectionLabels = FindSectionLabelsAbove(rows, r);
            var candidateBlocks = new List<SideBySideBlock>();

            for (var i = 0; i < dateColumns.Count; i++)
            {
                var dateCol = dateColumns[i];
                var nextDateCol = i + 1 < dateColumns.Count ? dateColumns[i + 1] : row.Length;

                var amountCol = FindColumnInRange(row, "Amount", dateCol + 1, nextDateCol);
                var descCol = FindColumnInRange(row, "Description", dateCol + 1, nextDateCol);
                var catCol = FindColumnInRange(row, "Category", dateCol + 1, nextDateCol);

                if (amountCol < 0 || descCol < 0)
                {
                    continue;
                }

                var blockType = DetermineBlockType(sectionLabels, dateCol, nextDateCol, candidateBlocks.Count);
                var label = blockType == TransactionType.Income ? "Income" : "Expenses";

                candidateBlocks.Add(new SideBySideBlock(
                    blockType,
                    label,
                    dateCol,
                    amountCol,
                    descCol,
                    catCol));
            }

            if (candidateBlocks.Count >= 2)
            {
                headerRowIndex = r;
                blocks = candidateBlocks;
                return true;
            }
        }

        return false;
    }

    private static Dictionary<int, TransactionType> FindSectionLabelsAbove(List<string[]> rows, int headerRowIndex)
    {
        var labels = new Dictionary<int, TransactionType>();
        var start = Math.Max(0, headerRowIndex - 3);

        for (var r = start; r < headerRowIndex; r++)
        {
            var row = rows[r];
            for (var c = 0; c < row.Length; c++)
            {
                var cell = row[c].Trim();
                if (string.Equals(cell, "Expenses", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cell, "Expense", StringComparison.OrdinalIgnoreCase))
                {
                    labels[c] = TransactionType.Expense;
                }
                else if (string.Equals(cell, "Income", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(cell, "Incomes", StringComparison.OrdinalIgnoreCase))
                {
                    labels[c] = TransactionType.Income;
                }
            }
        }

        return labels;
    }

    private static TransactionType DetermineBlockType(
        Dictionary<int, TransactionType> sectionLabels,
        int blockStartCol,
        int blockEndCol,
        int blockIndex)
    {
        foreach (var kvp in sectionLabels)
        {
            if (kvp.Key >= blockStartCol && kvp.Key < blockEndCol)
            {
                return kvp.Value;
            }
        }

        return blockIndex == 0 ? TransactionType.Expense : TransactionType.Income;
    }

    private static int FindColumnInRange(string[] row, string headerName, int startCol, int endCol)
    {
        var limit = Math.Min(endCol, row.Length);
        for (var c = startCol; c < limit; c++)
        {
            if (string.Equals(row[c].Trim(), headerName, StringComparison.OrdinalIgnoreCase))
            {
                return c;
            }
        }
        return -1;
    }

    private static Result<CsvParseResult> ParseSideBySideRows(
        List<string[]> rows,
        int headerRowIndex,
        List<SideBySideBlock> blocks)
    {
        var transactions = new List<ParsedCsvTransaction>();
        var warnings = new List<string>();

        for (var r = headerRowIndex + 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var oneBasedRow = r + 1;

            foreach (var block in blocks)
            {
                var rawDate = GetCell(row, block.DateCol);
                var rawAmount = GetCell(row, block.AmountCol);
                var rawDesc = GetCell(row, block.DescriptionCol);
                var rawCat = block.CategoryCol >= 0 ? GetCell(row, block.CategoryCol) : string.Empty;

                if (string.IsNullOrWhiteSpace(rawDate) &&
                    string.IsNullOrWhiteSpace(rawAmount) &&
                    string.IsNullOrWhiteSpace(rawDesc) &&
                    string.IsNullOrWhiteSpace(rawCat))
                {
                    continue;
                }

                if (!TryParseDate(rawDate, out var date))
                {
                    warnings.Add($"Row {oneBasedRow} ({block.Label}): Invalid date '{rawDate}'.");
                    continue;
                }

                if (!TryParseAmount(rawAmount, out var amount) || amount <= 0)
                {
                    warnings.Add($"Row {oneBasedRow} ({block.Label}): Invalid amount '{rawAmount}'.");
                    continue;
                }

                var description = rawDesc.Trim();
                if (string.IsNullOrWhiteSpace(description))
                {
                    warnings.Add($"Row {oneBasedRow} ({block.Label}): Description is empty.");
                    continue;
                }

                if (description.Length > 250)
                {
                    description = description[..250];
                }

                var category = string.IsNullOrWhiteSpace(rawCat) ? null : rawCat.Trim();
                if (category is { Length: > 100 })
                {
                    category = category[..100];
                }

                transactions.Add(new ParsedCsvTransaction(
                    RowNumber: oneBasedRow,
                    Date: date,
                    Amount: amount,
                    Description: description,
                    Type: block.Type,
                    CategoryName: category,
                    SubcategoryName: null));
            }
        }

        return Result<CsvParseResult>.Success(new CsvParseResult(
            CsvImportFormat.SideBySideBudgetSheet,
            transactions,
            warnings));
    }

    private sealed record StandardColumns(
        int DateCol,
        int AmountCol,
        int DescriptionCol,
        int CategoryCol,
        int SubcategoryCol,
        int TypeCol,
        int TransactionGroupCol = -1
    );

    private static bool TryFindStandardLayout(
        List<string[]> rows,
        out int headerRowIndex,
        out StandardColumns columns)
    {
        headerRowIndex = -1;
        columns = new StandardColumns(-1, -1, -1, -1, -1, -1);

        var searchLimit = Math.Min(rows.Count, 10);
        for (var r = 0; r < searchLimit; r++)
        {
            var row = rows[r];
            var dateCol = FindColumnInRange(row, "Date", 0, row.Length);
            var amountCol = FindColumnInRange(row, "Amount", 0, row.Length);
            var descCol = FindColumnInRange(row, "Description", 0, row.Length);

            if (dateCol >= 0 && amountCol >= 0 && descCol >= 0)
            {
                var catCol = FindColumnInRange(row, "Category", 0, row.Length);
                var subCol = FindColumnInRange(row, "Subcategory", 0, row.Length);
                var typeCol = FindColumnInRange(row, "TransactionType", 0, row.Length);
                if (typeCol < 0)
                {
                    typeCol = FindColumnInRange(row, "Type", 0, row.Length);
                }

                // Optional: files exported before transaction groups existed don't have it.
                var groupCol = FindColumnInRange(row, "TransactionGroup", 0, row.Length);

                headerRowIndex = r;
                columns = new StandardColumns(dateCol, amountCol, descCol, catCol, subCol, typeCol, groupCol);
                return true;
            }
        }

        return false;
    }

    private static Result<CsvParseResult> ParseStandardRows(
        List<string[]> rows,
        int headerRowIndex,
        StandardColumns cols)
    {
        var transactions = new List<ParsedCsvTransaction>();
        var warnings = new List<string>();

        for (var r = headerRowIndex + 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var oneBasedRow = r + 1;

            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            var rawDate = GetCell(row, cols.DateCol);
            var rawAmount = GetCell(row, cols.AmountCol);
            var rawDesc = GetCell(row, cols.DescriptionCol);
            var rawCat = cols.CategoryCol >= 0 ? GetCell(row, cols.CategoryCol) : string.Empty;
            var rawSub = cols.SubcategoryCol >= 0 ? GetCell(row, cols.SubcategoryCol) : string.Empty;
            var rawType = cols.TypeCol >= 0 ? GetCell(row, cols.TypeCol) : string.Empty;
            var rawGroup = cols.TransactionGroupCol >= 0 ? GetCell(row, cols.TransactionGroupCol) : string.Empty;

            if (!TryParseDate(rawDate, out var date))
            {
                warnings.Add($"Row {oneBasedRow}: Invalid date '{rawDate}'.");
                continue;
            }

            if (!TryParseAmount(rawAmount, out var amount) || amount <= 0)
            {
                warnings.Add($"Row {oneBasedRow}: Invalid amount '{rawAmount}'.");
                continue;
            }

            var description = rawDesc.Trim();
            if (string.IsNullOrWhiteSpace(description))
            {
                warnings.Add($"Row {oneBasedRow}: Description is empty.");
                continue;
            }

            if (description.Length > 250)
            {
                description = description[..250];
            }

            var type = TransactionType.Expense;
            if (!string.IsNullOrWhiteSpace(rawType))
            {
                if (!Enum.TryParse<TransactionType>(rawType.Trim(), ignoreCase: true, out type))
                {
                    warnings.Add($"Row {oneBasedRow}: Unrecognized transaction type '{rawType}', defaulting to Expense.");
                    type = TransactionType.Expense;
                }
            }

            var category = string.IsNullOrWhiteSpace(rawCat) ? null : rawCat.Trim();
            if (category is { Length: > 100 })
            {
                category = category[..100];
            }

            var subcategory = string.IsNullOrWhiteSpace(rawSub) ? null : rawSub.Trim();
            if (subcategory is { Length: > 100 })
            {
                subcategory = subcategory[..100];
            }

            // Subcategory only applies if a parent Category is also present
            if (category is null)
            {
                subcategory = null;
            }

            transactions.Add(new ParsedCsvTransaction(
                RowNumber: oneBasedRow,
                Date: date,
                Amount: amount,
                Description: description,
                Type: type,
                CategoryName: category,
                SubcategoryName: subcategory,
                TransactionGroupName: string.IsNullOrWhiteSpace(rawGroup) ? null : rawGroup.Trim()));
        }

        return Result<CsvParseResult>.Success(new CsvParseResult(
            CsvImportFormat.StandardSingleTable,
            transactions,
            warnings));
    }

    private static string GetCell(string[] row, int index)
    {
        return index >= 0 && index < row.Length ? row[index].Trim() : string.Empty;
    }

    internal static bool TryParseDate(string raw, out DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            date = default;
            return false;
        }

        var trimmed = raw.Trim();
        return DateOnly.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    internal static bool TryParseAmount(string raw, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim()
            .Replace("$", string.Empty, StringComparison.Ordinal)
            .Replace("€", string.Empty, StringComparison.Ordinal)
            .Replace("£", string.Empty, StringComparison.Ordinal)
            .Replace("USD", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("EUR", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (cleaned.StartsWith('(') && cleaned.EndsWith(')') && cleaned.Length > 2)
        {
            cleaned = "-" + cleaned[1..^1];
        }

        var lastDot = cleaned.LastIndexOf('.');
        var lastComma = cleaned.LastIndexOf(',');

        string normalized;
        if (lastDot >= 0 && lastComma >= 0)
        {
            if (lastDot > lastComma)
            {
                // US/Sheet format: 2,482.93
                normalized = cleaned.Replace(",", string.Empty, StringComparison.Ordinal);
            }
            else
            {
                // European format: 2.482,93
                normalized = cleaned.Replace(".", string.Empty, StringComparison.Ordinal)
                    .Replace(',', '.');
            }
        }
        else if (lastComma >= 0)
        {
            var digitsAfterComma = cleaned.Length - lastComma - 1;
            if (digitsAfterComma is 1 or 2)
            {
                // Decimal comma: 366,15
                normalized = cleaned.Replace(',', '.');
            }
            else
            {
                // Thousands comma: 2,482
                normalized = cleaned.Replace(",", string.Empty, StringComparison.Ordinal);
            }
        }
        else
        {
            normalized = cleaned;
        }

        if (!decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        amount = Math.Abs(parsed);
        return true;
    }
}
