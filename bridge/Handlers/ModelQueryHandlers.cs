using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.ParameterRules;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.ParameterRules;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

public static class ModelQueryHandlers
{
    /// <summary>revit.listCategories - model categories that have at least one instance in the active document.</summary>
    public static object ListCategories(UIApplication app, JObject args)
    {
        var doc = HandlerSupport.RequireUiDoc(app).Document;

        return GetElements.GetCategoriesWithInstances(doc)
            .Select(c => new { builtIn = ((BuiltInCategory)(int)c.Id.GetIdValue()).ToString(), name = c.Name })
            .ToList();
    }

    /// <summary>revit.listParameters { category } - parameters of a representative instance of a BuiltInCategory.</summary>
    public static object ListParameters(UIApplication app, JObject args)
    {
        var doc  = HandlerSupport.RequireUiDoc(app).Document;
        var name = (string)args["category"] ?? throw new ArgumentException("Missing 'category' (a BuiltInCategory name, e.g. OST_Walls).");

        if (!Enum.TryParse(name, out BuiltInCategory builtIn))
            throw new ArgumentException($"'{name}' is not a BuiltInCategory.");

        var category = doc.Settings.Categories.get_Item(builtIn);
        var sample   = GetElements.GetFirstElementOfCategory(doc, category)
            ?? throw new InvalidOperationException($"The model has no instances of {name}.");

        return GetElements.GetOrderedParametersForCategory(doc, category)
            .Select(p => new
            {
                name        = p.Definition.Name,
                builtIn     = p.Definition is InternalDefinition d && d.BuiltInParameter != BuiltInParameter.INVALID
                                  ? d.BuiltInParameter.ToString() : null,
                storageType = p.StorageType.ToString(),
                readOnly    = p.IsReadOnly,
                sampleValue = ElementDataReader.GetParameterDisplayValue(doc, p),
            })
            .ToList();
    }

    /// <summary>
    /// revit.findElements { categories: string[], conditionGroups?: [...], limit?, include?: string[] }.
    /// Same rule model as the ParameterFiller add-in (FrataLibrary ParameterRule): groups are ANDed,
    /// each group combines its conditions with And/Or. Read-only.
    /// </summary>
    public static object FindElements(UIApplication app, JObject args)
    {
        var doc  = HandlerSupport.RequireUiDoc(app).Document;
        var rule = args.ToObject<ParameterRule>(HandlerSupport.Json);

        if (rule is null || rule.Categories.Count == 0)
            throw new ArgumentException("'categories' must contain at least one BuiltInCategory name (e.g. OST_Walls).");

        var notices  = new List<RuleNotice>();
        var elements = ParameterRuleMatcher.Match(doc, rule, notices);

        return new
        {
            result = HandlerSupport.DescribeMany(doc, elements, HandlerSupport.ReadLimit(args), HandlerSupport.ReadStrings(args, "include")),
            notices = notices.Select(n => new { kind = n.Kind.ToString(), category = n.Category, detail = n.Detail }),
        };
    }

    /// <summary>revit.getParameters { ids: number[], names?: string[], limit? } - parameter values (display strings) of elements.</summary>
    public static object GetParameters(UIApplication app, JObject args)
    {
        var doc      = HandlerSupport.RequireUiDoc(app).Document;
        var elements = HandlerSupport.ResolveElements(doc, HandlerSupport.ReadIds(args));
        var names    = HandlerSupport.ReadStrings(args, "names");
        var limit    = HandlerSupport.ReadLimit(args);

        return new
        {
            total     = elements.Count,
            truncated = elements.Count > limit,
            elements  = elements.Take(limit).Select(e => new
            {
                id         = e.Id.GetIdValue(),
                parameters = names.Count > 0
                    ? names.ToDictionary(n => n, n => ElementDataReader.GetParameterDisplayValue(doc, e, n))
                    : AllParameters(doc, e),
            }).ToList(),
        };
    }

    private static Dictionary<string, string> AllParameters(Document doc, Element element)
    {
        var values = new Dictionary<string, string>();
        foreach (Parameter p in element.Parameters)
        {
            var name = p.Definition?.Name;
            if (string.IsNullOrWhiteSpace(name) || values.ContainsKey(name)) continue;
            values[name] = ElementDataReader.GetParameterDisplayValue(doc, p);
        }
        return values;
    }
}
