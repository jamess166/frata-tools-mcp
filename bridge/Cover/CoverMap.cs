using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Cover;

/// <summary>A rebar cover type reference: its name in the project and, optionally, the distance used to create it when it is missing.</summary>
public sealed class CoverFace
{
    public string  Name       { get; set; } = string.Empty;
    public double? DistanceMm { get; set; }
}

/// <summary>Which cover types a host category gets, per face. "All" is the default for every face the element has; a specific face overrides it.</summary>
public sealed class CoverRule
{
    public string Category { get; set; } = string.Empty; // BuiltInCategory name, e.g. OST_StructuralColumns
    public Dictionary<string, CoverFace> Faces { get; set; } = [];
}

/// <summary>The user's category -> rebar cover rules (one profile file).</summary>
public sealed class CoverMap
{
    public string          Name  { get; set; } = "Default";
    public List<CoverRule> Rules { get; set; } = [];
}

public sealed class CoverEditResult
{
    public CoverMap Map { get; init; }
    public List<string> Changes { get; } = [];
    public List<NamingIssue> Errors { get; } = [];
    public List<NamingIssue> Warnings { get; } = [];
}

/// <summary>The faces of a host element, with the Revit parameter that holds each one's cover type.</summary>
public static class CoverFaces
{
    public const string All = "All";

    /// <summary>Faces in the order they are written.</summary>
    public static readonly string[] Names = ["Top", "Bottom", "Other", "Exterior", "Interior"];

    /// <summary>Which faces each host category really has (walls have exterior/interior, slabs and beams have top/bottom). Others: all five are tried.</summary>
    public static readonly Dictionary<string, string[]> ByCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OST_Walls"]               = ["Exterior", "Interior", "Other"],
        ["OST_Floors"]              = ["Top", "Bottom", "Other"],
        ["OST_StructuralColumns"]   = ["Top", "Bottom", "Other"],
        ["OST_StructuralFraming"]   = ["Top", "Bottom", "Other"],
        ["OST_StructuralFoundation"] = ["Top", "Bottom", "Other"],
        ["OST_Stairs"]              = ["Top", "Bottom", "Other"],
        ["OST_Ramps"]               = ["Top", "Bottom", "Other"],
    };

    public static string Normalize(string face) =>
        string.Equals(face, All, StringComparison.OrdinalIgnoreCase)
            ? All
            : Names.FirstOrDefault(n => string.Equals(n, face, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> For(string category) =>
        ByCategory.TryGetValue(category, out var faces) ? faces : Names;
}

/// <summary>Edits a <see cref="CoverMap"/> on a copy and validates the result. Pure logic: no Revit, no disk.</summary>
public static class CoverMapEditor
{
    /// <param name="coverTypeExists">When given, a name that is neither a project cover type nor backed by a distance only produces a warning.</param>
    public static CoverEditResult Apply(CoverMap source, IReadOnlyList<JObject> operations, Func<string, bool> coverTypeExists = null)
    {
        var result = new CoverEditResult { Map = JsonConvert.DeserializeObject<CoverMap>(JsonConvert.SerializeObject(source)) };

        for (var i = 0; i < operations.Count; i++)
        {
            try { Execute(result.Map, operations[i], result.Changes); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                result.Errors.Add(new NamingIssue("invalidOperation", $"change #{i + 1}", ex.Message));
            }
        }

        Validate(result, coverTypeExists);
        return result;
    }

    private static void Execute(CoverMap map, JObject op, List<string> changes)
    {
        var name     = Text(op, "op") ?? throw new ArgumentException("Every change needs an 'op'.");
        var category = Text(op, "category") ?? throw new ArgumentException($"'{name}' needs a 'category' (a BuiltInCategory name, e.g. OST_Walls).");
        var rule     = map.Rules.FirstOrDefault(r => string.Equals(r.Category, category, StringComparison.OrdinalIgnoreCase));

        switch (name)
        {
            case "setRule":
            {
                var faces = ParseFaces(op["faces"] as JObject ?? throw new ArgumentException("setRule needs a 'faces' object, e.g. { \"all\": { \"name\": \"CC-40\" } }."));
                if (rule is null) { rule = new CoverRule { Category = category }; map.Rules.Add(rule); }

                rule.Category = category;
                rule.Faces    = faces;
                changes.Add($"{category}: rule set to {Describe(rule)}");
                break;
            }
            case "setFace":
            {
                var face = FaceName(op);
                var cover = new CoverFace { Name = Text(op, "name") ?? throw new ArgumentException("setFace needs a cover type 'name'."), DistanceMm = (double?)op["distanceMm"] };
                if (rule is null) { rule = new CoverRule { Category = category }; map.Rules.Add(rule); }

                rule.Faces[face] = cover;
                changes.Add($"{category}: {face} face -> '{cover.Name}'{(cover.DistanceMm is { } d ? $" ({d} mm)" : "")}");
                break;
            }
            case "removeFace":
            {
                var face = FaceName(op);
                if (rule is null || !rule.Faces.Remove(face)) throw new ArgumentException($"{category} has no '{face}' face in its rule.");
                if (rule.Faces.Count == 0) map.Rules.Remove(rule);
                changes.Add($"{category}: {face} face removed");
                break;
            }
            case "removeRule":
            {
                if (rule is null) throw new ArgumentException($"No rule for {category}. Rules: {string.Join(", ", map.Rules.Select(r => r.Category))}");
                map.Rules.Remove(rule);
                changes.Add($"{category}: rule removed");
                break;
            }
            default:
                throw new ArgumentException($"Unknown change '{name}'.");
        }
    }

    private static void Validate(CoverEditResult result, Func<string, bool> coverTypeExists)
    {
        foreach (var duplicate in result.Map.Rules.GroupBy(r => r.Category, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            result.Errors.Add(new NamingIssue("duplicateRule", duplicate.Key, $"{duplicate.Key} has more than one rule."));

        foreach (var rule in result.Map.Rules)
        {
            if (!LooksLikeCategory(rule.Category))
                result.Errors.Add(new NamingIssue("categoryInvalid", rule.Category, $"'{rule.Category}' is not a BuiltInCategory name (e.g. OST_Walls)."));
            else if (!CoverFaces.ByCategory.ContainsKey(rule.Category))
                result.Warnings.Add(new NamingIssue("notAKnownHost", rule.Category, $"{rule.Category} is not one of the usual rebar hosts ({string.Join(", ", CoverFaces.ByCategory.Keys)}); elements without cover parameters will simply be skipped."));

            if (rule.Faces.Count == 0)
                result.Errors.Add(new NamingIssue("noFaces", rule.Category, "The rule has no faces."));

            var applicable = CoverFaces.For(rule.Category);
            foreach (var pair in rule.Faces)
            {
                var face  = pair.Key;
                var cover = pair.Value;

                if (string.IsNullOrWhiteSpace(cover.Name))
                    result.Errors.Add(new NamingIssue("coverNameEmpty", $"{rule.Category}/{face}", "A cover type name is empty."));

                if (cover.DistanceMm is <= 0)
                    result.Errors.Add(new NamingIssue("distanceInvalid", $"{rule.Category}/{face}", "DistanceMm must be greater than zero."));

                if (face != CoverFaces.All && !applicable.Contains(face))
                    result.Warnings.Add(new NamingIssue("faceNotOnCategory", $"{rule.Category}/{face}", $"{rule.Category} elements normally have no '{face}' face (they have {string.Join(", ", applicable)})."));

                if (coverTypeExists is not null && !string.IsNullOrWhiteSpace(cover.Name) && cover.DistanceMm is null && !coverTypeExists(cover.Name))
                    result.Warnings.Add(new NamingIssue("coverTypeMissing", $"{rule.Category}/{face}", $"No rebar cover type named '{cover.Name}' exists in this project; add its distanceMm to let the tool create it, or create it in Revit."));
            }
        }
    }

    // A syntactic check, so this file stays free of the Revit API: BuiltInCategory names look like OST_Something.
    private static bool LooksLikeCategory(string name) => name.StartsWith("OST_", StringComparison.Ordinal) && name.Length > 4 && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static Dictionary<string, CoverFace> ParseFaces(JObject faces)
    {
        var parsed = new Dictionary<string, CoverFace>();

        foreach (var property in faces.Properties())
        {
            var face = CoverFaces.Normalize(property.Name) ?? throw new ArgumentException($"'{property.Name}' is not a face. Use All, Top, Bottom, Other, Exterior or Interior.");
            var body = property.Value as JObject ?? throw new ArgumentException($"Face '{face}' must be an object like {{ \"name\": \"CC-40\", \"distanceMm\": 40 }}.");

            parsed[face] = new CoverFace { Name = Text(body, "name") ?? string.Empty, DistanceMm = (double?)body.GetValue("distanceMm", StringComparison.OrdinalIgnoreCase) };
        }

        return parsed;
    }

    private static string FaceName(JObject op)
    {
        var raw = Text(op, "face") ?? throw new ArgumentException($"'{Text(op, "op")}' needs a 'face' (All, Top, Bottom, Other, Exterior or Interior).");
        return CoverFaces.Normalize(raw) ?? throw new ArgumentException($"'{raw}' is not a face. Use All, Top, Bottom, Other, Exterior or Interior.");
    }

    private static string Describe(CoverRule rule) =>
        "{ " + string.Join(", ", rule.Faces.Select(f => $"{f.Key}: '{f.Value.Name}'")) + " }";

    private static string Text(JObject o, string key) => (string)o.GetValue(key, StringComparison.OrdinalIgnoreCase);
}
