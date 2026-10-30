using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.Geometry;
using FrataLibrary.Revit.Parameters;
using Manage.Addins.GridAssigner.Core;     // GridCollector, GridLabelFormatter...: the add-in's own algorithm, linked
using Manage.Addins.GridAssigner.Model;
using Manage.Addins.GridAssigner.Services; // DataStorageService: the config the add-in saved in the project
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Manage / GridAssigner for MCP. Writes, into a text parameter, the grid labels an element sits on or between
/// (for example "Eje A y B - 3 y 4"). The geometry and label algorithm is the add-in's own code (linked, not rewritten); the format starts
/// from the configuration the add-in last saved in the project and can be overridden per call. The add-in's auto-sync updater is not exposed.
/// </summary>
public static class GridAssignerHandler
{
    private const int MaxElements = 10_000;

    /// <summary>frata.grids.list - the project's grids as the add-in sees them (multi-segment grids merged), plus the config saved in the project. Read-only.</summary>
    public static object List(UIApplication app, JObject args)
    {
        var doc    = HandlerSupport.RequireUiDoc(app).Document;
        var grids  = GridCollector.GetDocumentGrids(doc);
        var saved  = new DataStorageService(doc).LoadConfig();
        var target = ParameterCollector.GetTextParameterBindings(doc).FirstOrDefault(p => p.ParameterId == saved.ParameterId);

        return new
        {
            gridCount = grids.Count,
            grids = grids.Select(g => new
            {
                name        = g.Name,
                directionXY = new[] { Math.Round(g.Direction.X, 3), Math.Round(g.Direction.Y, 3) },
                curved      = g.Curve is Arc,
                segments    = g.Segments?.Count ?? 1,
            }).ToList(),
            savedConfig = new { parameter = target?.Name, config = Describe(saved) },
        };
    }

    /// <summary>
    /// frata.assignGrids { parameter?, useSavedConfig? (default true), format overrides..., ids? | categories?+elementKind? (else the selection), dryRun? (default true), limit? }.
    /// Without 'parameter' nothing is written; the text parameters are returned so the user can choose.
    /// </summary>
    public static object Assign(UIApplication app, JObject args)
    {
        var uiDoc  = HandlerSupport.RequireUiDoc(app);
        var doc    = uiDoc.Document;
        var dryRun = (bool?)args["dryRun"] ?? true;
        var limit  = HandlerSupport.ReadLimit(args);
        var name   = (string)args["parameter"];

        var textParameters = ParameterCollector.GetTextParameterBindings(doc);
        var saved          = new DataStorageService(doc).LoadConfig();

        if (string.IsNullOrWhiteSpace(name))
            return new
            {
                dryRun,
                applied          = false,
                decisionRequired = true,
                question         = "Which text parameter should receive the grid labels? Ask the user; do not choose for them.",
                howToAnswer      = "Call again with 'parameter'. The first call can stay a dry run to check the label format.",
                lastUsedInProject = textParameters.FirstOrDefault(p => p.ParameterId == saved.ParameterId)?.Name,
                parameters       = textParameters.Select(p => p.Name).OrderBy(n => n).ToList(),
                savedConfig      = Describe(saved),
            };

        var target = textParameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"'{name}' is not a text project parameter. Call without 'parameter' to see the choices.");

        var config = BuildConfig(args, saved);
        var grids  = GridCollector.GetDocumentGrids(doc);
        if (grids.Count == 0)
            throw new InvalidOperationException("The project has no grids.");

        var elements = HandlerSupport.ResolveTargets(uiDoc, args, MaxElements).Where(e => e.Category is not null).ToList();

        var rows    = new List<object>();
        var reasons = new Dictionary<string, int>();
        int written = 0, unchanged = 0, skipped = 0;

        using var tx = new Transaction(doc, "MCP - Assign grids");
        tx.Start();

        foreach (var element in elements)
        {
            var (text, failure) = LabelFor(element, grids, config);
            Parameter parameter = null;

            if (failure is null)
            {
                parameter = element.get_Parameter(target.Definition);
                if (parameter is null || parameter.IsReadOnly) failure = "parameterUnavailable";
            }

            var before = parameter?.AsString();
            string status;

            if (failure is not null)
            {
                status = failure;
            }
            else
            {
                try
                {
                    parameter.Set(text);
                    status = string.Equals(before ?? string.Empty, text, StringComparison.Ordinal) ? "unchanged" : "written";
                }
                catch { status = "writeFailed"; }
            }

            switch (status)
            {
                case "written":   written++; break;
                case "unchanged": unchanged++; break;
                default:          skipped++; reasons[status] = reasons.TryGetValue(status, out var n) ? n + 1 : 1; break;
            }

            if (status != "unchanged")
                rows.Add(new { id = element.Id.GetIdValue(), category = ElementDataReader.GetCategoryDisplayName(element), status = status == "written" && dryRun ? "wouldWrite" : status, before, text });
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied   = !dryRun,
            parameter = target.Name,
            config    = Describe(config),
            summary   = new { elements = elements.Count, written, unchanged, skipped },
            skippedBecause = reasons,
            truncated = rows.Count > limit,
            rows      = rows.Take(limit).ToList(),
        };
    }

    // ---- label ------------------------------------------------------------------------------------

    /// <summary>The same decision as the add-in: one centre point in simple mode, otherwise the element's representative points (a range when there are several).</summary>
    private static (string Text, string Failure) LabelFor(Element element, List<GridInfo> grids, GridAssignerConfig config)
    {
        string text;

        if (config.UseSimpleCenterMode)
        {
            var center = ElementGeometryUtils.GetShapeCenterPoint(element);
            if (center is null) return (null, "noPoints");
            text = GridLabelFormatter.FormatGridText(center, grids, config);
        }
        else
        {
            var points = ElementGeometryUtils.GetRepresentativePoints(element);
            if (points.Count == 0) return (null, "noPoints");

            var curve = element.Location is LocationCurve location ? location.Curve : null;
            text = points.Count == 1
                ? GridLabelFormatter.FormatGridText(points[0], grids, config)
                : GridLabelFormatter.FormatGridTextRange(points, grids, config, curve);
        }

        return string.IsNullOrEmpty(text) ? (null, "noGridText") : (text, null);
    }

    // ---- configuration ----------------------------------------------------------------------------

    /// <summary>The add-in's saved configuration (or its defaults), with any option given in the call applied on top.</summary>
    private static GridAssignerConfig BuildConfig(JObject args, GridAssignerConfig saved)
    {
        var useSaved = (bool?)args["useSavedConfig"] ?? true;
        var config   = useSaved ? saved : new GridAssignerConfig();

        config.EnableDiagnosticsLog = false;
        config.EnableAutoSync       = false; // this tool never touches the document-wide auto-sync

        if (args["prefixMain"] is { } v1)             config.PrefixMain             = (string)v1 ?? string.Empty;
        if (args["separatorMain"] is { } v2)          config.SeparatorMain          = (string)v2 ?? string.Empty;
        if (args["includePerpendicular"] is { } v3)   config.IncludePerpendicular   = (bool)v3;
        if (args["groupSeparator"] is { } v4)         config.GroupSeparator         = (string)v4 ?? string.Empty;
        if (args["prefixPerpendicular"] is { } v5)    config.PrefixPerpendicular    = (string)v5 ?? string.Empty;
        if (args["separatorPerpendicular"] is { } v6) config.SeparatorPerpendicular = (string)v6 ?? string.Empty;
        if (args["proximityToleranceMeters"] is { } v7) config.ProximityToleranceMeters = (double)v7;
        if (args["angleToleranceDegrees"] is { } v8)  config.AngleToleranceDegrees  = (double)v8;
        if (args["useSimpleCenterMode"] is { } v9)    config.UseSimpleCenterMode    = (bool)v9;
        if (args["useManualGridClassification"] is { } v10) config.UseManualGridClassification = (bool)v10;
        if (args["longitudinalGridNames"] is JArray v11) config.LongitudinalGridNames = v11.Select(t => (string)t).ToList();
        if (args["includeDistance"] is { } v12)       config.IncludeDistance        = (bool)v12;
        if (args["distanceDecimals"] is { } v14)      config.DistanceDecimals       = (int)v14;
        if (args["distanceUnits"] is { } v13)         config.DistanceUnits          = ParseEnum<DistanceUnits>((string)v13, "distanceUnits");
        if (args["distanceEnclosure"] is { } v15)     config.DistanceEnclosure      = ParseEnum<DistanceEnclosure>((string)v15, "distanceEnclosure");

        return config;
    }

    private static T ParseEnum<T>(string text, string option) where T : struct =>
        Enum.TryParse(text, ignoreCase: true, out T value)
            ? value
            : throw new ArgumentException($"'{option}' must be one of: {string.Join(", ", Enum.GetNames(typeof(T)))}.");

    private static object Describe(GridAssignerConfig c) => new
    {
        c.PrefixMain, c.SeparatorMain, c.IncludePerpendicular, c.GroupSeparator, c.PrefixPerpendicular, c.SeparatorPerpendicular,
        c.ProximityToleranceMeters, c.AngleToleranceDegrees, c.UseSimpleCenterMode, c.UseManualGridClassification, c.LongitudinalGridNames,
        c.IncludeDistance, DistanceUnits = c.DistanceUnits.ToString(), c.DistanceDecimals, DistanceEnclosure = c.DistanceEnclosure.ToString(),
    };
}
