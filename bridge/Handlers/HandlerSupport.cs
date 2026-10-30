using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.General;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>Shared helpers for handlers; everything here is safe across Revit 2022-2027.</summary>
internal static class HandlerSupport
{
    public const int DefaultLimit = 200;

    public static readonly JsonSerializer Json = new() { Converters = { new StringEnumConverter() } };

    public static UIDocument RequireUiDoc(UIApplication app) =>
        app.ActiveUIDocument ?? throw new InvalidOperationException("No active Revit document.");

    public static List<ElementId> ReadIds(JObject args, string key = "ids") =>
        (args[key] as JArray)?.Select(t => FrataLibrary.Revit.General.ElementIdExtensions.ToElementId((long)t)).ToList() ?? [];

    public static int ReadLimit(JObject args) =>
        Math.Max(1, (int?)args["limit"] ?? DefaultLimit);

    public static List<string> ReadStrings(JObject args, string key) =>
        (args[key] as JArray)?.Select(t => (string)t).ToList() ?? [];

    /// <summary>Compact description of an element, plus any requested parameter display values.</summary>
    public static object Describe(Document doc, Element element, IReadOnlyList<string> include)
    {
        var parameters = include.Count == 0
            ? null
            : include.ToDictionary(
                name => name,
                name => ElementDataReader.GetParameterDisplayValue(doc, element, name));

        return new
        {
            id         = element.Id.GetIdValue(),
            category   = ElementDataReader.GetCategoryDisplayName(element),
            family     = ElementDataReader.GetFamilyName(doc, element),
            type       = ElementDataReader.GetTypeName(doc, element),
            level      = ElementDataReader.GetLevelName(doc, element),
            parameters,
        };
    }

    /// <summary>Describes up to <paramref name="limit"/> elements and reports the real total.</summary>
    public static object DescribeMany(Document doc, IReadOnlyList<Element> elements, int limit, IReadOnlyList<string> include) => new
    {
        total     = elements.Count,
        truncated = elements.Count > limit,
        elements  = elements.Take(limit).Select(e => Describe(doc, e, include)).ToList(),
    };

    public static List<Element> ResolveElements(Document doc, IEnumerable<ElementId> ids) =>
        ids.Select(doc.GetElement).Where(e => e is not null).ToList();

    /// <summary>
    /// The elements a bulk command works on, in this order of preference: explicit 'ids'; else every element of 'categories'
    /// (instances, or types with elementKind="types"); else the current Revit selection. Duplicates and <paramref name="exclude"/> are dropped.
    /// </summary>
    public static List<Element> ResolveTargets(
        UIDocument uiDoc, JObject args, int max = 10_000, bool selectionIncludesTypes = true, ElementId exclude = null)
    {
        var doc = uiDoc.Document;
        List<Element> targets;

        if ((args["ids"] as JArray)?.Count > 0)
        {
            targets = ResolveElements(doc, ReadIds(args));
        }
        else if ((args["categories"] as JArray)?.Count > 0)
        {
            var types = ((string)args["elementKind"] ?? "instances") == "types";
            targets = ReadStrings(args, "categories")
                .Select(n => Enum.TryParse(n, out BuiltInCategory c) ? c : throw new ArgumentException($"'{n}' is not a BuiltInCategory."))
                .SelectMany(c =>
                {
                    var collector = new FilteredElementCollector(doc).OfCategory(c);
                    return types ? collector.WhereElementIsElementType().ToElements() : collector.WhereElementIsNotElementType().ToElements();
                })
                .ToList();
        }
        else
        {
            targets = ResolveElements(doc, uiDoc.Selection.GetElementIds())
                .Where(e => selectionIncludesTypes || e is not ElementType).ToList();
        }

        targets = targets.Where(t => exclude is null || t.Id != exclude).GroupBy(t => t.Id.GetIdValue()).Select(g => g.First()).ToList();

        if (targets.Count == 0)
            throw new InvalidOperationException("No target elements: pass 'ids', or 'categories', or select elements in Revit.");
        if (targets.Count > max)
            throw new ArgumentException($"{targets.Count} elements is too many for one call (maximum {max}). Narrow it with categories or ids.");

        return targets;
    }
}
