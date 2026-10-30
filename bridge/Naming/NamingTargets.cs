using Autodesk.Revit.DB;
using FrataLibrary.Revit.General;

namespace FrataToolsMcpBridge.Naming;

/// <summary>An element whose name the naming tools reason about.</summary>
public sealed class NamingTarget
{
    public Element Element    { get; init; }
    public long    Id         { get; init; }
    public string  Kind       { get; init; } // "type" | "family" | "view"
    public string  Category   { get; init; } // views: the ViewType name (FloorPlan, Section...)
    public string  FamilyName { get; init; }
    public string  Name       { get; init; }

    /// <summary>Names must be unique inside this key: types per (category, family), families per document, views per view type.</summary>
    public string UniquenessDomain => Kind switch
    {
        "type" => $"type|{Category}|{FamilyName}",
        "view" => $"view|{Category}",
        _      => "family",
    };

    public string UniquenessScopeLabel => Kind switch { "type" => "family", "view" => "view type", _ => "document" };
}

public static class NamingTargets
{
    public const string TypesScope    = "types";
    public const string FamiliesScope = "families";
    public const string ViewsScope    = "views";

    /// <summary>The view types BimSyntax/FrataLibrary treat as user-facing views (no sheets, schedules or templates).</summary>
    private static readonly HashSet<ViewType> NamingViewTypes =
    [
        ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.AreaPlan, ViewType.EngineeringPlan,
        ViewType.Section, ViewType.Elevation, ViewType.Detail, ViewType.DraftingView, ViewType.Legend, ViewType.ThreeD,
    ];

    public static void RequireScope(string scope)
    {
        if (scope != TypesScope && scope != FamiliesScope && scope != ViewsScope)
            throw new ArgumentException($"Unsupported scope '{scope}'. Use '{TypesScope}', '{FamiliesScope}' or '{ViewsScope}'.");
    }

    /// <summary>
    /// All naming targets of a scope. <paramref name="filters"/> are BuiltInCategory names for types and families,
    /// and ViewType names (FloorPlan, Section, ...) for views.
    /// </summary>
    public static List<NamingTarget> Collect(Document doc, string scope, IReadOnlyCollection<string> filters)
    {
        RequireScope(scope);

        if (scope == ViewsScope)
            return CollectViews(doc, filters);

        var categories = filters
            .Select(n => Enum.TryParse(n, out BuiltInCategory c) ? c : throw new ArgumentException($"'{n}' is not a BuiltInCategory."))
            .ToList();

        if (scope == TypesScope)
        {
            if (categories.Count == 0)
                throw new ArgumentException("Scope 'types' needs at least one category (e.g. OST_Doors).");

            return categories
                .SelectMany(c => new FilteredElementCollector(doc).OfCategory(c).WhereElementIsElementType().ToElements())
                .OfType<ElementType>()
                .Select(Describe)
                .ToList();
        }

        var families = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>();
        if (categories.Count > 0)
        {
            var wanted = new HashSet<long>(categories.Select(c => (long)(int)c));
            families = families.Where(f => f.FamilyCategory is not null && wanted.Contains(f.FamilyCategory.Id.GetIdValue()));
        }

        return families.Select(Describe).ToList();
    }

    private static List<NamingTarget> CollectViews(Document doc, IReadOnlyCollection<string> viewTypeNames)
    {
        var wanted = viewTypeNames
            .Select(n => Enum.TryParse(n, out ViewType t) ? t : throw new ArgumentException($"'{n}' is not a ViewType (e.g. FloorPlan, Section, Elevation)."))
            .ToHashSet();

        return new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Where(v => IsNamingView(v) && (wanted.Count == 0 || wanted.Contains(v.ViewType)))
            .Select(Describe)
            .ToList();
    }

    public static bool IsNamingView(View view) => !view.IsTemplate && NamingViewTypes.Contains(view.ViewType);

    public static NamingTarget Describe(Element element) => element switch
    {
        Family family => new NamingTarget
        {
            Element = family, Id = family.Id.GetIdValue(), Kind = "family",
            Category = family.FamilyCategory?.Name ?? "(none)", FamilyName = family.Name, Name = family.Name,
        },
        ElementType type => new NamingTarget
        {
            Element = type, Id = type.Id.GetIdValue(), Kind = "type",
            Category = type.Category?.Name ?? "(none)", FamilyName = type.FamilyName ?? string.Empty, Name = type.Name,
        },
        View view when IsNamingView(view) => new NamingTarget
        {
            Element = view, Id = view.Id.GetIdValue(), Kind = "view",
            Category = view.ViewType.ToString(), FamilyName = string.Empty, Name = view.Name,
        },
        _ => null,
    };

    /// <summary>
    /// The filter values (BuiltInCategory names, or ViewType names for views) that cover a set of targets,
    /// used to look up everything that shares their uniqueness domains.
    /// </summary>
    public static List<string> FilterNamesOf(string scope, IEnumerable<NamingTarget> targets)
    {
        if (scope == FamiliesScope) return [];
        if (scope == ViewsScope)   return targets.Select(t => t.Category).Distinct().ToList();

        return targets
            .Select(t => t.Element.Category)
            .Where(c => c is not null)
            .Select(c => ((BuiltInCategory)(int)c.Id.GetIdValue()).ToString())
            .Distinct()
            .ToList();
    }

    /// <summary>BuiltInCategory names of a set of type/family targets.</summary>
    public static List<string> CategoryNamesOf(IEnumerable<NamingTarget> targets) =>
        targets
            .Select(t => t.Element is Family f ? f.FamilyCategory : t.Element.Category)
            .Where(c => c is not null)
            .Select(c => ((BuiltInCategory)(int)c.Id.GetIdValue()).ToString())
            .Distinct()
            .ToList();
}
