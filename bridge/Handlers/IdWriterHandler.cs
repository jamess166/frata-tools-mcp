using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.Parameters;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Manage / IDWriter for MCP: writes each element's Revit id into a text or integer parameter, for many elements at once
/// (handy for schedules and for linking Revit elements to external data). The add-in's auto-sync mode, which registers a persistent updater inside
/// the document, is deliberately not exposed: it changes how the project behaves afterwards.
/// </summary>
public static class IdWriterHandler
{
    /// <summary>
    /// frata.writeIds { parameter?, ids? | categories?+elementKind? (else the selection), dryRun? (default true), limit? }.
    /// Without 'parameter' nothing is written; the compatible parameters are returned so the user can choose.
    /// </summary>
    public static object Write(UIApplication app, JObject args)
    {
        var uiDoc  = HandlerSupport.RequireUiDoc(app);
        var doc    = uiDoc.Document;
        var dryRun = (bool?)args["dryRun"] ?? true;
        var limit  = HandlerSupport.ReadLimit(args);
        var name   = (string)args["parameter"];

        // Text and integer parameters (project, shared and built-in such as Mark or Comments) can hold an id.
        var compatible = ParameterCollector.GetAllCompatibleParameters(doc);

        if (string.IsNullOrWhiteSpace(name))
            return new
            {
                dryRun,
                applied          = false,
                decisionRequired = true,
                question         = "Which parameter should receive the element ids? Ask the user; do not choose for them.",
                howToAnswer      = "Call again with 'parameter' set to one of these names.",
                parameters       = compatible.Select(p => new { name = p.Name, storageType = p.StorageType.ToString(), instance = p.IsInstance })
                                             .OrderBy(p => p.name).ToList(),
            };

        var target = compatible.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"'{name}' is not a text or integer parameter that can hold an id. Call without 'parameter' to see the compatible ones.");

        var elements = HandlerSupport.ResolveTargets(uiDoc, args);

        var rows    = new List<object>();
        var reasons = new Dictionary<string, int>();
        int written = 0, unchanged = 0, skipped = 0;

        using var tx = new Transaction(doc, "MCP - Write element ids");
        tx.Start();

        foreach (var element in elements)
        {
            var parameter = element.Parameters.Cast<Parameter>().FirstOrDefault(p => p.Id.GetIdValue() == target.ParameterId);
            var before    = parameter is null ? null : Shown(doc, parameter);

            string status;
            if (parameter is null)           status = "parameterNotOnElement";
            else if (parameter.IsReadOnly)   status = "parameterReadOnly";
            else if (!RevitParameterUtils.SetElementIdValue(element, target.ParameterId, element.Id)) status = "valueRejected";
            else status = string.Equals(before, Shown(doc, parameter), StringComparison.Ordinal) ? "unchanged" : "written";

            switch (status)
            {
                case "written":   written++; break;
                case "unchanged": unchanged++; break;
                default:          skipped++; reasons[status] = reasons.TryGetValue(status, out var n) ? n + 1 : 1; break;
            }

            if (status != "unchanged")
                rows.Add(new { id = element.Id.GetIdValue(), category = ElementDataReader.GetCategoryDisplayName(element), status = status == "written" && dryRun ? "wouldWrite" : status, before });
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied   = !dryRun,
            parameter = target.Name,
            summary   = new { elements = elements.Count, written, unchanged, skipped },
            skippedBecause = reasons,
            truncated = rows.Count > limit,
            rows      = rows.Take(limit).ToList(),
        };
    }

    private static string Shown(Document doc, Parameter parameter) =>
        FrataToolsMcpBridge.Naming.NamingParameters.Display(doc, parameter);
}
