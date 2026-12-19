using System.Text;
using Expenses.Data;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services;

internal sealed record DuplicateCandidate(DateOnly Date, decimal Amount, string Description);

internal sealed class ImportDuplicateDetector
{
    /// <summary>An existing transaction this many days before or after an imported one can be its duplicate.</summary>
    public const int WindowDays = 1;

    private static readonly HashSet<string> GenericBankTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "BCMC", "SEPA", "CARD", "VISA", "MASTERCARD", "BANCONTACT",
        "PAYMENT", "BETALING", "OVERSCHRIJVING", "TRANSFER", "DOMICILIERING",
        "DEBIT", "CREDIT", "MAESTRO", "PAYCONIQ"
    };

    private readonly Dictionary<decimal, List<DuplicateCandidate>> _candidatesByAmount;

    public ImportDuplicateDetector(IEnumerable<DuplicateCandidate> candidates)
    {
        _candidatesByAmount = [];
        foreach (var candidate in candidates)
        {
            if (!_candidatesByAmount.TryGetValue(candidate.Amount, out var list))
            {
                list = [];
                _candidatesByAmount[candidate.Amount] = list;
            }

            list.Add(candidate);
        }
    }

    /// <summary>
    /// A detector over the user's transactions around the imported dates (one query). No dates: an empty detector.
    /// </summary>
    public static async Task<ImportDuplicateDetector> LoadAsync(
        ApplicationDbContext context,
        string userId,
        IReadOnlyCollection<DateOnly> importedDates,
        CancellationToken cancellationToken)
    {
        if (importedDates.Count == 0)
        {
            return new ImportDuplicateDetector([]);
        }

        var minDate = importedDates.Min().AddDays(-WindowDays);
        var maxDate = importedDates.Max().AddDays(WindowDays);

        var candidates = await context.Transactions
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.Date >= minDate && t.Date <= maxDate)
            .Select(t => new DuplicateCandidate(t.Date, t.Amount, t.Description))
            .ToListAsync(cancellationToken);

        return new ImportDuplicateDetector(candidates);
    }

    /// <summary>The reason shown next to a row flagged as a duplicate of <paramref name="match"/>.</summary>
    public static string DescribeMatch(DuplicateCandidate match) =>
        $"Matches existing transaction on {match.Date:yyyy-MM-dd} ({match.Description}, €{match.Amount:N2})";

    public DuplicateCandidate? FindMatch(DateOnly date, decimal amount, string description)
    {
        if (!_candidatesByAmount.TryGetValue(amount, out var bucket))
        {
            return null;
        }

        foreach (var candidate in bucket)
        {
            if (Math.Abs(candidate.Date.DayNumber - date.DayNumber) <= WindowDays &&
                AreDescriptionsSimilar(candidate.Description, description))
            {
                return candidate;
            }
        }

        return null;
    }

    internal static bool AreDescriptionsSimilar(string existingDescription, string incomingDescription)
    {
        var a = existingDescription.Trim();
        var b = incomingDescription.Trim();

        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normA = NormalizeText(a);
        var normB = NormalizeText(b);

        if (normA.Length == 0 || normB.Length == 0)
        {
            return false;
        }

        var shorter = normA.Length <= normB.Length ? normA : normB;
        var longer = normA.Length <= normB.Length ? normB : normA;

        if (shorter.Length >= 3 && longer.Contains(shorter, StringComparison.Ordinal))
        {
            return true;
        }

        var tokensA = ExtractMeaningfulTokens(normA);
        var tokensB = ExtractMeaningfulTokens(normB);

        if (tokensA.Count == 0 || tokensB.Count == 0)
        {
            return false;
        }

        foreach (var token in tokensA)
        {
            if (tokensB.Contains(token))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeText(string input)
    {
        var sb = new StringBuilder(input.Length);
        var prevSpace = false;

        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
                prevSpace = false;
            }
            else if (!prevSpace && sb.Length > 0)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static HashSet<string> ExtractMeaningfulTokens(string normalizedUpperText)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in normalizedUpperText.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length >= 4 && !GenericBankTokens.Contains(part))
            {
                tokens.Add(part);
            }
        }

        return tokens;
    }
}
