using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Expenses.Common;
using Expenses.Data;
using Expenses.Models.DTOs;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Categories;

public class CategoryTransferService(
    IDbContextFactory<ApplicationDbContext> dbContextFactory,
    ILogger<CategoryTransferService> logger) : ICategoryTransferService
{
    // Version 2: rules have a list of conditions instead of one MatchField/MatchType/Pattern. Version 1 files are not imported.
    public const int CurrentFormatVersion = 2;
    public const long MaxImportBytes = 1L * 1024L * 1024L; // 1 MB

    private const int MaxCategoryNameLength = 100;
    private const int MaxColorCodeLength = 7;
    private const int MaxIconLength = 50;

    internal static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<Result<CategoryTransferExportResult>> ExportAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryTransferExportResult>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var categories = await context.Categories
                .AsNoTracking()
                .Where(c => c.UserId == userId)
                .ToListAsync(cancellationToken);

            var rules = await context.CategoryRules
                .AsNoTracking()
                .Where(r => r.UserId == userId)
                .OrderBy(r => r.Priority)
                .ThenBy(r => r.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var categoriesById = categories.ToDictionary(c => c.Id);
            var subcategoriesByParent = categories
                .Where(c => c.ParentCategoryId.HasValue)
                .ToLookup(c => c.ParentCategoryId!.Value);

            List<CategoryTransferItem> categoryItems = categories
                .Where(c => c.ParentCategoryId is null)
                .OrderBy(c => c.DisplayOrder)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => new CategoryTransferItem(
                    c.Name,
                    c.ColorCode,
                    c.Icon,
                    c.DisplayOrder,
                    subcategoriesByParent[c.Id]
                        .OrderBy(s => s.DisplayOrder)
                        .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(s => new SubcategoryTransferItem(s.Name, s.ColorCode, s.Icon, s.DisplayOrder, s.Necessity))
                        .ToList(),
                    c.Necessity ?? SpendingNecessityResolver.Default))
                .ToList();

            List<CategoryRuleTransferItem> ruleItems = rules
                .Where(r => categoriesById.ContainsKey(r.CategoryId))
                .Select(r => new CategoryRuleTransferItem(
                    r.Name,
                    r.IsEnabled,
                    r.Conditions,
                    r.TransactionTypeFilter,
                    r.MinAmount,
                    r.MaxAmount,
                    categoriesById[r.CategoryId].Name,
                    r.SubcategoryId is { } subId && categoriesById.TryGetValue(subId, out var sub) ? sub.Name : null,
                    r.MarkAsRefund))
                .ToList();

            var document = new CategoryTransferDocument(
                CurrentFormatVersion,
                DateTime.UtcNow,
                categoryItems,
                ruleItems);

            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, SerializerOptions);
            var fileName = $"expenses-categories-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json";
            var subcategoryCount = categoryItems.Sum(c => c.Subcategories.Count);

            logger.LogInformation(
                "Exported {CategoryCount} categories, {SubcategoryCount} subcategories and {RuleCount} rules for user {UserId}",
                categoryItems.Count, subcategoryCount, ruleItems.Count, userId);

            return Result<CategoryTransferExportResult>.Success(new CategoryTransferExportResult(
                bytes,
                fileName,
                categoryItems.Count,
                subcategoryCount,
                ruleItems.Count));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error exporting categories and rules for user {UserId}", userId);
            return Result<CategoryTransferExportResult>.Failure("A database error occurred while exporting categories.", "DATABASE_ERROR");
        }
    }

    public async Task<Result<CategoryTransferImportSummary>> ImportAsync(
        string userId,
        Stream jsonStream,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<CategoryTransferImportSummary>.Failure("User ID cannot be empty.", "INVALID_USER_ID");
        }

        if (jsonStream is null)
        {
            return Result<CategoryTransferImportSummary>.Failure("No file was provided.", "INVALID_FILE");
        }

        var readResult = await ReadLimitedAsync(jsonStream, cancellationToken);
        if (!readResult.IsSuccess || readResult.Value is null)
        {
            return Result<CategoryTransferImportSummary>.Failure(readResult.ErrorMessage!, readResult.ErrorCode);
        }

        CategoryTransferDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<CategoryTransferDocument>(readResult.Value, SerializerOptions);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid category transfer JSON uploaded by user {UserId}", userId);
            return Result<CategoryTransferImportSummary>.Failure(
                "The file is not a valid categories export (JSON could not be read).", "INVALID_JSON");
        }

        if (document is null)
        {
            return Result<CategoryTransferImportSummary>.Failure(
                "The file is not a valid categories export (JSON could not be read).", "INVALID_JSON");
        }

        var validationError = ValidateDocument(document);
        if (validationError is not null)
        {
            return Result<CategoryTransferImportSummary>.Failure(validationError.Value.Message, validationError.Value.Code);
        }

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            // Single batch load of everything we need to merge against (no queries inside loops).
            var existingCategories = await context.Categories
                .Where(c => c.UserId == userId)
                .ToListAsync(cancellationToken);

            var existingRules = await context.CategoryRules
                .AsNoTracking()
                .Where(r => r.UserId == userId)
                .ToListAsync(cancellationToken);

            var parentsByName = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            foreach (var parent in existingCategories.Where(c => c.ParentCategoryId is null).OrderBy(c => c.DisplayOrder))
            {
                parentsByName.TryAdd(parent.Name.Trim(), parent);
            }

            var subsByParentId = new Dictionary<Guid, Dictionary<string, Category>>();
            foreach (var sub in existingCategories.Where(c => c.ParentCategoryId.HasValue).OrderBy(c => c.DisplayOrder))
            {
                GetSubcategoryMap(subsByParentId, sub.ParentCategoryId!.Value).TryAdd(sub.Name.Trim(), sub);
            }

            var nextTopDisplayOrder = existingCategories
                .Where(c => c.ParentCategoryId is null)
                .Select(c => c.DisplayOrder)
                .DefaultIfEmpty(0)
                .Max() + 1;

            int categoriesCreated = 0, subcategoriesCreated = 0, categoriesMatched = 0;

            foreach (var item in (document.Categories ?? []).OrderBy(c => c.DisplayOrder))
            {
                var name = item.Name.Trim();
                if (parentsByName.TryGetValue(name, out var parent))
                {
                    // A matched category keeps its own values (colour, icon, essential/discretionary).
                    categoriesMatched++;
                }
                else
                {
                    parent = new Category
                    {
                        UserId = userId,
                        Name = name,
                        ColorCode = NullIfBlank(item.ColorCode),
                        Icon = NullIfBlank(item.Icon),
                        DisplayOrder = nextTopDisplayOrder++,
                        Necessity = DefinedOrNull(item.Necessity) ?? SpendingNecessityResolver.Default
                    };
                    context.Categories.Add(parent);
                    parentsByName[name] = parent;
                    categoriesCreated++;
                }

                var subMap = GetSubcategoryMap(subsByParentId, parent.Id);
                foreach (var subItem in (item.Subcategories ?? []).OrderBy(s => s.DisplayOrder))
                {
                    var subName = subItem.Name.Trim();
                    if (subMap.ContainsKey(subName))
                    {
                        continue;
                    }

                    var sub = new Category
                    {
                        UserId = userId,
                        Name = subName,
                        ParentCategoryId = parent.Id,
                        ColorCode = NullIfBlank(subItem.ColorCode),
                        Icon = NullIfBlank(subItem.Icon),
                        DisplayOrder = subMap.Values.Select(s => s.DisplayOrder).DefaultIfEmpty(0).Max() + 1,
                        Necessity = DefinedOrNull(subItem.Necessity)
                    };
                    context.Categories.Add(sub);
                    subMap[subName] = sub;
                    subcategoriesCreated++;
                }
            }

            var categoryNamesById = existingCategories.ToDictionary(c => c.Id, c => c.Name.Trim());
            var ruleFingerprints = new HashSet<string>(
                existingRules.Select(r => BuildRuleFingerprint(
                    r.Conditions,
                    categoryNamesById.GetValueOrDefault(r.CategoryId, string.Empty),
                    r.SubcategoryId is { } sid ? categoryNamesById.GetValueOrDefault(sid) : null,
                    r.TransactionTypeFilter,
                    r.MinAmount,
                    r.MaxAmount)),
                StringComparer.Ordinal);

            var nextPriority = existingRules.Select(r => r.Priority).DefaultIfEmpty(0).Max() + 1;
            int rulesCreated = 0, rulesSkipped = 0;
            var now = DateTime.UtcNow;

            foreach (var ruleItem in document.Rules ?? [])
            {
                var categoryName = ruleItem.CategoryName.Trim();
                if (!parentsByName.TryGetValue(categoryName, out var category))
                {
                    return Result<CategoryTransferImportSummary>.Failure(
                        $"Rule '{DisplayRuleName(ruleItem)}' refers to category '{categoryName}', which is neither in the file nor in your categories.",
                        "UNKNOWN_CATEGORY");
                }

                Category? subcategory = null;
                var subcategoryName = NullIfBlank(ruleItem.SubcategoryName);
                if (subcategoryName is not null &&
                    !GetSubcategoryMap(subsByParentId, category.Id).TryGetValue(subcategoryName, out subcategory))
                {
                    return Result<CategoryTransferImportSummary>.Failure(
                        $"Rule '{DisplayRuleName(ruleItem)}' refers to subcategory '{subcategoryName}', which does not exist under '{categoryName}'.",
                        "UNKNOWN_SUBCATEGORY");
                }

                var conditions = CategoryRuleService.NormalizeConditions(ruleItem.Conditions);
                var fingerprint = BuildRuleFingerprint(
                    conditions,
                    category.Name,
                    subcategory?.Name,
                    ruleItem.TransactionTypeFilter,
                    ruleItem.MinAmount,
                    ruleItem.MaxAmount);

                if (!ruleFingerprints.Add(fingerprint))
                {
                    rulesSkipped++;
                    continue;
                }

                context.CategoryRules.Add(new CategoryRule
                {
                    UserId = userId,
                    Name = CategoryRuleService.BuildRuleName(ruleItem.Name, conditions),
                    Priority = nextPriority++,
                    IsEnabled = ruleItem.IsEnabled,
                    Conditions = conditions,
                    TransactionTypeFilter = ruleItem.TransactionTypeFilter,
                    MinAmount = ruleItem.MinAmount,
                    MaxAmount = ruleItem.MaxAmount,
                    CategoryId = category.Id,
                    SubcategoryId = subcategory?.Id,
                    MarkAsRefund = ruleItem.MarkAsRefund,
                    CreatedAtUtc = now
                });
                rulesCreated++;
            }

            // One SaveChanges call => one database transaction: the import is all-or-nothing.
            await context.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Imported categories for user {UserId}: {CategoriesCreated} categories created, {SubcategoriesCreated} subcategories created, {CategoriesMatched} matched, {RulesCreated} rules created, {RulesSkipped} rules skipped",
                userId, categoriesCreated, subcategoriesCreated, categoriesMatched, rulesCreated, rulesSkipped);

            return Result<CategoryTransferImportSummary>.Success(new CategoryTransferImportSummary(
                categoriesCreated,
                subcategoriesCreated,
                categoriesMatched,
                rulesCreated,
                rulesSkipped));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error importing categories and rules for user {UserId}", userId);
            return Result<CategoryTransferImportSummary>.Failure("A database error occurred while importing categories.", "DATABASE_ERROR");
        }
    }

    private static async Task<Result<byte[]>> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxImportBytes)
            {
                return Result<byte[]>.Failure("The file exceeds the 1 MB limit.", "FILE_TOO_LARGE");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        if (buffer.Length == 0)
        {
            return Result<byte[]>.Failure("The file is empty.", "INVALID_FILE");
        }

        return Result<byte[]>.Success(buffer.ToArray());
    }

    private static (string Message, string Code)? ValidateDocument(CategoryTransferDocument document)
    {
        if (document.FormatVersion <= 0)
        {
            return ("The file is not a categories export (missing formatVersion).", "INVALID_FORMAT");
        }

        if (document.FormatVersion > CurrentFormatVersion)
        {
            return ($"The file was made by a newer version of the app (format {document.FormatVersion}). Update this installation first.", "UNSUPPORTED_VERSION");
        }

        if (document.FormatVersion < CurrentFormatVersion)
        {
            return ($"The file uses an older export format (format {document.FormatVersion}) that is no longer supported. Export it again from an up-to-date installation.", "UNSUPPORTED_VERSION");
        }

        foreach (var category in document.Categories ?? [])
        {
            if (category is null)
            {
                return ("The file contains an empty category entry.", "INVALID_CATEGORY");
            }

            var error = ValidateCategoryFields(category.Name, category.ColorCode, category.Icon, "Category");
            if (error is not null)
            {
                return error;
            }

            foreach (var sub in category.Subcategories ?? [])
            {
                if (sub is null)
                {
                    return ($"Category '{category.Name.Trim()}' contains an empty subcategory entry.", "INVALID_CATEGORY");
                }

                error = ValidateCategoryFields(sub.Name, sub.ColorCode, sub.Icon, $"Subcategory of '{category.Name.Trim()}'");
                if (error is not null)
                {
                    return error;
                }
            }
        }

        foreach (var rule in document.Rules ?? [])
        {
            if (rule is null)
            {
                return ("The file contains an empty rule entry.", "INVALID_RULE");
            }

            if (string.IsNullOrWhiteSpace(rule.CategoryName))
            {
                return ($"Rule '{DisplayRuleName(rule)}' has no category.", "INVALID_RULE");
            }

            if (rule.TransactionTypeFilter.HasValue && !Enum.IsDefined(rule.TransactionTypeFilter.Value))
            {
                return ($"Rule '{DisplayRuleName(rule)}' has an unknown transaction type.", "INVALID_RULE");
            }

            var ruleError = CategoryRuleService.ValidateRuleInput(
                rule.Name ?? string.Empty,
                rule.Conditions,
                rule.MinAmount,
                rule.MaxAmount,
                rule.MarkAsRefund,
                rule.TransactionTypeFilter);

            if (ruleError is not null)
            {
                return ($"Rule '{DisplayRuleName(rule)}': {ruleError.Value.Message}", ruleError.Value.Code);
            }
        }

        return null;
    }

    private static (string Message, string Code)? ValidateCategoryFields(string? name, string? colorCode, string? icon, string label)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ($"{label} has no name.", "INVALID_CATEGORY");
        }

        if (name.Trim().Length > MaxCategoryNameLength)
        {
            return ($"{label} '{name.Trim()}' is longer than {MaxCategoryNameLength} characters.", "INVALID_CATEGORY");
        }

        if (colorCode is not null && colorCode.Trim().Length > MaxColorCodeLength)
        {
            return ($"{label} '{name.Trim()}' has an invalid color code.", "INVALID_CATEGORY");
        }

        if (icon is not null && icon.Trim().Length > MaxIconLength)
        {
            return ($"{label} '{name.Trim()}' has an icon name longer than {MaxIconLength} characters.", "INVALID_CATEGORY");
        }

        return null;
    }

    private static Dictionary<string, Category> GetSubcategoryMap(
        Dictionary<Guid, Dictionary<string, Category>> subsByParentId,
        Guid parentId)
    {
        if (!subsByParentId.TryGetValue(parentId, out var map))
        {
            map = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            subsByParentId[parentId] = map;
        }

        return map;
    }

    private static string BuildRuleFingerprint(
        IReadOnlyList<RuleCondition> conditions,
        string categoryName,
        string? subcategoryName,
        TransactionType? typeFilter,
        decimal? minAmount,
        decimal? maxAmount) =>
        string.Join('|',
            // Sorted, so the same conditions in another order count as the same rule.
            string.Join(';', conditions
                .Select(c => string.Join(':',
                    c.IsExclude ? "EXCLUDE" : "INCLUDE",
                    c.Field,
                    c.MatchType,
                    CategoryRuleEvaluator.NormalizeWhitespace(c.Pattern).ToUpperInvariant()))
                .Order(StringComparer.Ordinal)),
            categoryName.Trim().ToUpperInvariant(),
            (subcategoryName ?? string.Empty).Trim().ToUpperInvariant(),
            typeFilter?.ToString() ?? string.Empty,
            minAmount?.ToString("0.##########", CultureInfo.InvariantCulture) ?? string.Empty,
            maxAmount?.ToString("0.##########", CultureInfo.InvariantCulture) ?? string.Empty);

    private static string DisplayRuleName(CategoryRuleTransferItem rule) =>
        string.IsNullOrWhiteSpace(rule.Name)
            ? rule.Conditions?.FirstOrDefault(c => c is not null && !c.IsExclude)?.Pattern?.Trim() ?? string.Empty
            : rule.Name.Trim();

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // A number outside the enum (hand-edited file) is treated as missing.
    private static SpendingNecessity? DefinedOrNull(SpendingNecessity? value) =>
        value is { } v && Enum.IsDefined(v) ? v : null;
}
