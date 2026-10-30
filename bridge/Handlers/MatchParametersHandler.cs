using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.Parameters;
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Manage / SuperMatch (MatchParameters) for MCP: copies the values of chosen parameters from one source element onto
/// many target elements. Same rules as the add-in: the target's own parameter with the same definition, writable, same storage type,
/// copied exactly (no unit conversion); read-only, descriptor and numbering parameters are never copy candidates.
/// </summary>
public static class MatchParametersHandler
{
    private const int MaxTargets = 10_000;

    /// <summary>frata.match.sourceParameters { source } - the parameters of the source that can be copied, with their current values. Read-only.</summary>
    public static object SourceParameters(UIApplication app, JObject args)
    {
        var doc    = HandlerSupport.RequireUiDoc(app).Document;
        var source = RequireSource(doc, args);

        return new
        {
            source = new { id = source.Id.GetIdValue(), name = Label(doc, source) },
            parameters = Candidates(source)
                .Select(p => new
                {
                    name        = p.Definition.Name,
                    builtIn     = NamingParameters.BuiltInName(p),
                    group       = ParameterVersionsResolver.GetDefinitionGroupName(p.Definition),
                    storageType = p.StorageType.ToString(),
                    hasValue    = p.HasValue,
                    value       = NamingParameters.Display(doc, p),
                })
                .OrderBy(p => p.group).ThenBy(p => p.name)
                .ToList(),
        };
    }

    /// <summary>
    /// frata.match.apply { source, parameters?: string[] | allParameters?: true, ids? | categories?+elementKind? (else the selection), dryRun? (default true), limit? }.
    /// Without 'parameters' or allParameters the call changes nothing and returns the candidates, so the user can choose.
    /// </summary>
    public static object Apply(UIApplication app, JObject args)
    {
        var uiDoc  = HandlerSupport.RequireUiDoc(app);
        var doc    = uiDoc.Document;
        var source = RequireSource(doc, args);
        var dryRun = (bool?)args["dryRun"] ?? true;
        var limit  = HandlerSupport.ReadLimit(args);
        var all    = (bool?)args["allParameters"] ?? false;
        var names  = HandlerSupport.ReadStrings(args, "parameters");

        var candidates = Candidates(source);

        if (names.Count == 0 && !all)
            return new
            {
                dryRun,
                applied          = false,
                decisionRequired = true,
                question         = "Which parameters of the source element should be copied to the targets? Ask the user; do not choose for them.",
                howToAnswer      = "Call again with 'parameters' (names or BuiltInParameter names), or allParameters=true to copy every candidate (what SuperMatch does).",
                source           = new { id = source.Id.GetIdValue(), name = Label(doc, source) },
                candidates       = candidates.Select(p => new
                {
                    name = p.Definition.Name, group = ParameterVersionsResolver.GetDefinitionGroupName(p.Definition),
                    storageType = p.StorageType.ToString(), value = NamingParameters.Display(doc, p),
                }).ToList(),
            };

        var chosen   = new List<Parameter>();
        var rejected = new List<object>();

        if (all)
            chosen.AddRange(candidates.Where(p => p.HasValue || p.StorageType == StorageType.String));
        else
            foreach (var name in names)
            {
                var found = NamingParameters.Find(doc, source, name);
                if (found is null)                                      rejected.Add(new { parameter = name, reason = "notOnSource" });
                else if (!RevitParameterUtils.IsUsefulCopyCandidate(found)) rejected.Add(new { parameter = name, reason = "notCopyable (read-only, descriptor or numbering parameter)" });
                else if (chosen.All(c => c.Id != found.Id))             chosen.Add(found);
            }

        if (chosen.Count == 0)
            throw new ArgumentException($"None of the requested parameters can be copied: {Newtonsoft.Json.JsonConvert.SerializeObject(rejected)}");

        var targets = ResolveTargets(uiDoc, args, source);

        var rows          = new List<object>();
        var skipsByReason = new Dictionary<string, int>();
        var touched       = new HashSet<long>();
        int written = 0, unchanged = 0, skipped = 0;

        using var tx = new Transaction(doc, "MCP - Match parameters");
        tx.Start();

        foreach (var target in targets)
        foreach (var sourceParameter in chosen)
        {
            var (status, before, after) = CopyOne(doc, sourceParameter, target);

            switch (status)
            {
                case "written":   written++; touched.Add(target.Id.GetIdValue()); break;
                case "unchanged": unchanged++; break;
                default:
                    skipped++;
                    var key = $"{sourceParameter.Definition.Name}: {status}";
                    skipsByReason[key] = skipsByReason.TryGetValue(key, out var n) ? n + 1 : 1;
                    break;
            }

            if (status != "unchanged")
                rows.Add(new { id = target.Id.GetIdValue(), parameter = sourceParameter.Definition.Name, status = status == "written" && dryRun ? "wouldWrite" : status, before, after });
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied    = !dryRun,
            source     = new { id = source.Id.GetIdValue(), name = Label(doc, source) },
            parameters = chosen.Select(p => p.Definition.Name).ToList(),
            rejected,
            summary    = new { targets = targets.Count, targetsChanged = touched.Count, valuesWritten = written, unchanged, skipped },
            skippedBecause = skipsByReason,
            truncated  = rows.Count > limit,
            rows       = rows.Take(limit).ToList(),
        };
    }

    // ---- copying -----------------------------------------------------------------------------------

    private static (string Status, string Before, string After) CopyOne(Document doc, Parameter sourceParameter, Element target)
    {
        var targetParameter = target.get_Parameter(sourceParameter.Definition);

        if (targetParameter is null)                                   return ("notAvailableOnTarget", null, null);
        if (targetParameter.IsReadOnly)                                return ("targetReadOnly", null, null);
        if (sourceParameter.StorageType != targetParameter.StorageType) return ("differentStorageType", null, null);
        if (!sourceParameter.HasValue && sourceParameter.StorageType != StorageType.String) return ("noSourceValue", null, null);

        var before = NamingParameters.Display(doc, targetParameter);

        try { RevitParameterUtils.CopyUntypedParameterValue(sourceParameter, targetParameter); }
        catch { return ("copyFailed", before, null); }

        var after = NamingParameters.Display(doc, targetParameter);
        return (string.Equals(before, after, StringComparison.Ordinal) ? "unchanged" : "written", before, after);
    }

    private static List<Parameter> Candidates(Element source) =>
        source.Parameters.Cast<Parameter>().Where(RevitParameterUtils.IsUsefulCopyCandidate).ToList();

    private static Element RequireSource(Document doc, JObject args)
    {
        var id = (long?)args["source"] ?? throw new ArgumentException("'source' (the element id to copy from) is required.");
        return doc.GetElement(FrataLibrary.Revit.General.ElementIdExtensions.ToElementId(id))
            ?? throw new ArgumentException($"Element {id} not found.");
    }

    private static string Label(Document doc, Element element) =>
        FrataLibrary.Revit.GetElements.ElementDataReader.GetElementDisplayName(doc, element);

    private static List<Element> ResolveTargets(UIDocument uiDoc, JObject args, Element source) =>
        HandlerSupport.ResolveTargets(uiDoc, args, MaxTargets, selectionIncludesTypes: true, exclude: source.Id);
}
