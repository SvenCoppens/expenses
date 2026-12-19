using Expenses.Data;
using Expenses.Models.Entities;
using Expenses.Services.Categories;
using Microsoft.EntityFrameworkCore;

namespace Expenses.Services;

/// <summary>
/// Finds or creates the categories and subcategories named in an import, matched by name (case-insensitive, trimmed).
/// The user's categories are loaded once; missing ones are added to the context and saved with the imported
/// transactions. Shared by the CSV and JSON imports.
/// </summary>
internal sealed class ImportCategoryResolver
{
    private readonly ApplicationDbContext _context;
    private readonly string _userId;
    private readonly Dictionary<string, Category> _mainsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, Dictionary<string, Category>> _subsByParentId = [];
    private int _nextMainDisplayOrder;

    private ImportCategoryResolver(ApplicationDbContext context, string userId)
    {
        _context = context;
        _userId = userId;
    }

    /// <summary>Main categories and subcategories created so far.</summary>
    public int CreatedCount { get; private set; }

    public static async Task<ImportCategoryResolver> LoadAsync(
        ApplicationDbContext context,
        string userId,
        CancellationToken cancellationToken)
    {
        var resolver = new ImportCategoryResolver(context, userId);

        var existing = await context.Categories
            .Where(c => c.UserId == userId)
            .OrderBy(c => c.DisplayOrder)
            .ToListAsync(cancellationToken);

        foreach (var main in existing.Where(c => c.ParentCategoryId is null))
        {
            resolver._mainsByName.TryAdd(main.Name.Trim(), main);
        }

        foreach (var sub in existing.Where(c => c.ParentCategoryId.HasValue))
        {
            resolver.SubcategoriesOf(sub.ParentCategoryId!.Value).TryAdd(sub.Name.Trim(), sub);
        }

        resolver._nextMainDisplayOrder = existing
            .Where(c => c.ParentCategoryId is null)
            .Select(c => c.DisplayOrder)
            .DefaultIfEmpty(0)
            .Max() + 1;

        return resolver;
    }

    /// <summary>
    /// The ids for a row's category and subcategory, creating them when missing. No category name means
    /// uncategorized; a subcategory name without a category name is ignored.
    /// </summary>
    public (Guid? CategoryId, Guid? SubcategoryId) Resolve(string? categoryName, string? subcategoryName)
    {
        var mainName = ImportText.CategoryName(categoryName);
        if (mainName is null)
        {
            return (null, null);
        }

        if (!_mainsByName.TryGetValue(mainName, out var main))
        {
            main = new Category
            {
                UserId = _userId,
                Name = mainName,
                DisplayOrder = _nextMainDisplayOrder++,
                Necessity = SpendingNecessityResolver.Default
            };
            _context.Categories.Add(main);
            _mainsByName[mainName] = main;
            CreatedCount++;
        }

        var subName = ImportText.CategoryName(subcategoryName);
        if (subName is null)
        {
            return (main.Id, null);
        }

        var siblings = SubcategoriesOf(main.Id);
        if (!siblings.TryGetValue(subName, out var sub))
        {
            sub = new Category
            {
                UserId = _userId,
                Name = subName,
                ParentCategoryId = main.Id,
                DisplayOrder = siblings.Values.Select(s => s.DisplayOrder).DefaultIfEmpty(0).Max() + 1
                // Necessity stays null: a created subcategory inherits from its main category.
            };
            _context.Categories.Add(sub);
            siblings[subName] = sub;
            CreatedCount++;
        }

        return (main.Id, sub.Id);
    }

    /// <summary>
    /// For an import preview: the main category names that don't exist yet for the user, normalized like
    /// <see cref="Resolve"/> does, each once, in order of first appearance.
    /// </summary>
    public static async Task<List<string>> FindNewMainCategoryNamesAsync(
        ApplicationDbContext context,
        string userId,
        IEnumerable<string?> categoryNames,
        CancellationToken cancellationToken)
    {
        var existing = await context.Categories
            .AsNoTracking()
            .Where(c => c.UserId == userId && c.ParentCategoryId == null)
            .Select(c => c.Name)
            .ToListAsync(cancellationToken);

        var known = new HashSet<string>(existing.Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
        List<string> newNames = [];

        foreach (var name in categoryNames)
        {
            var normalized = ImportText.CategoryName(name);
            if (normalized is not null && known.Add(normalized))
            {
                newNames.Add(normalized);
            }
        }

        return newNames;
    }

    private Dictionary<string, Category> SubcategoriesOf(Guid parentId)
    {
        if (!_subsByParentId.TryGetValue(parentId, out var map))
        {
            map = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            _subsByParentId[parentId] = map;
        }

        return map;
    }
}
