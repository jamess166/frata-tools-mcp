using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.ParameterRules;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.ParameterRules;
using FrataLibrary.Revit.Parameters;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// Model-modifying commands. Both default to dryRun=true and only write when the caller passes dryRun=false.
/// Every write is one named transaction, so a single Ctrl+Z undoes it.
/// </summary>
public static class WriteHandlers
{
    private sealed class Assignment
    {
        public string Name  { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
    }

    private static bool IsDryRun(JObject args) => (bool?)args["dryRun"] ?? true;

    /// <summary>Instance parameter first; otherwise the same-named parameter on the element's type.</summary>
    private static Parameter FindOnElementOrType(Document doc, Element element, string name)
    {
        var onInstance = ParameterValueWriter.FindByName(element, name);
        if (onInstance is not null)
            return onInstance;

        return doc.GetElement(element.GetTypeId()) is { } type ? ParameterValueWriter.FindByName(type, name) : null;
    }

    /// <summary>
    /// revit.setParameters { ids: number[], assignments: [{name, value}], dryRun?: bool (default true), limit? }.
    /// The dry run applies the values inside a transaction and rolls it back, so it also reports values Revit would reject.
    /// A type-level parameter is written once per type (it changes every instance of that type).
    /// </summary>
    public static object SetParameters(UIApplication app, JObject args)
    {
        var doc         = HandlerSupport.RequireUiDoc(app).Document;
        var dryRun      = IsDryRun(args);
        var limit       = HandlerSupport.ReadLimit(args);
        var assignments = (args["assignments"] as JArray)?.ToObject<List<Assignment>>(HandlerSupport.Json) ?? [];
        var elements    = HandlerSupport.ResolveElements(doc, HandlerSupport.ReadIds(args));

        if (elements.Count == 0)  throw new ArgumentException("'ids' must contain at least one existing element.");
        if (assignments.Count == 0 || assignments.Any(a => string.IsNullOrWhiteSpace(a.Name)))
            throw new ArgumentException("'assignments' must be a non-empty list of { name, value }.");

        var rows          = new List<object>();
        var seenTypeSlots = new HashSet<string>();
        int written = 0, unchanged = 0, failed = 0;

        using var tx = new Transaction(doc, "MCP - Set parameters");
        tx.Start();

        foreach (var element in elements)
        foreach (var assignment in assignments)
        {
            var name      = assignment.Name.Trim();
            var parameter = FindOnElementOrType(doc, element, name);

            string status;
            string before = null;
            var typeLevel = parameter is not null && parameter.Element.Id != element.Id;

            if (parameter is null)
                status = "parameterNotFound";
            else if (parameter.IsReadOnly)
                status = "readOnly";
            else if (typeLevel && !seenTypeSlots.Add(parameter.Element.Id.GetIdValue() + "|" + name.ToLowerInvariant()))
                continue; // already handled through another instance of the same type
            else
            {
                before = ElementDataReader.GetParameterDisplayValue(doc, parameter);
                if (ParameterValueWriter.TrySetFromText(doc, parameter, assignment.Value))
                {
                    var after = ElementDataReader.GetParameterDisplayValue(doc, parameter);
                    if (after == before) { status = "unchanged"; unchanged++; }
                    else                 { status = dryRun ? "wouldWrite" : "written"; written++; }
                }
                else
                    status = "valueRejected";
            }

            if (status is "parameterNotFound" or "readOnly" or "valueRejected") failed++;

            rows.Add(new
            {
                id        = element.Id.GetIdValue(),
                parameter = name,
                scope     = typeLevel ? "type" : "instance",
                status,
                before,
                requested = assignment.Value,
            });
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied   = !dryRun,
            written, unchanged, failed,
            truncated = rows.Count > limit,
            rows      = rows.Take(limit).ToList(),
        };
    }

    /// <summary>
    /// revit.fillParameters { name?, rules: ParameterRule[], dryRun?: bool (default true), limit? } -
    /// the ParameterFiller engine: validates the rules, matches elements, detects overlapping rules, and (dryRun=false) writes.
    /// Refuses to write while any rule is invalid or two rules would overwrite each other.
    /// </summary>
    public static object FillParameters(UIApplication app, JObject args)
    {
        var doc     = HandlerSupport.RequireUiDoc(app).Document;
        var dryRun  = IsDryRun(args);
        var limit   = HandlerSupport.ReadLimit(args);
        var ruleSet = args.ToObject<ParameterRuleSet>(HandlerSupport.Json);

        if (ruleSet is null || ruleSet.Rules.Count == 0)
            throw new ArgumentException("'rules' must contain at least one rule.");

        var plan = ParameterRuleFillService.BuildPlan(doc, ruleSet);

        var summary = new
        {
            canExecute     = plan.CanExecute,
            matchedElements = plan.MatchedElementCount,
            rules          = plan.Matches.Select(m => new { id = m.Rule.Id, name = m.Rule.Name, matched = m.Elements.Count }).ToList(),
            notices        = plan.Notices.Select(n => new { rule = n.RuleName, kind = n.Kind.ToString(), category = n.Category, detail = n.Detail }).ToList(),
            issues         = plan.Issues.Select(i => new { rule = i.RuleName, kind = i.Kind.ToString(), detail = i.Detail }).ToList(),
            overlaps       = plan.Overlaps.Select(o => new
            {
                ruleA = o.RuleNameA, ruleB = o.RuleNameB, parameter = o.ParameterName,
                elements = o.ElementIds.Count, full = o.IsFullOverlap,
            }).ToList(),
        };

        if (dryRun || !plan.CanExecute)
            return new { dryRun, applied = false, plan = summary };

        var result = ParameterRuleFillService.Execute(doc, plan, "MCP - Fill parameters");

        return new
        {
            dryRun,
            applied         = result.Executed,
            valuesWritten   = result.ValuesWritten,
            valuesUnchanged = result.ValuesUnchanged,
            elementsWritten = result.ElementsWritten,
            failureCount    = result.Failures.Count,
            failures        = result.Failures.Take(limit).Select(f => new
            {
                id = f.ElementId.GetIdValue(), category = f.Category, rule = f.RuleName,
                parameter = f.ParameterName, value = f.Value, kind = f.Kind.ToString(),
            }).ToList(),
            plan = summary,
        };
    }
}
