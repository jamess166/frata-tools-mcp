using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.Parameters;
using FrataLibrary.Revit.Schedules;
using Manage.Addins.TransferParameters.Core; // CombineComposer, DestinationValueParser: linked from the TransferParameters add-in
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Manage / TransferParameters for MCP: copies a parameter into another one, or builds a text from several
/// parameters (each wrapped in a prefix and suffix), for many elements at once. Same rules as the add-in (Combine composition,
/// destination value checks, optional schedule column migration); the target list and the value format are explicit instead of UI picks.
/// </summary>
public static class TransferParametersHandler
{
    private const int MaxElements = 10_000;

    private sealed class Part
    {
        public string Name   { get; init; }
        public string Prefix { get; init; } = string.Empty;
        public string Suffix { get; init; } = string.Empty;
    }

    private sealed class Mapping
    {
        public string Destination { get; init; }
        public string Source { get; init; }
        public List<Part> Combine { get; init; }
        public bool UpdateScheduleColumns { get; init; }
        public bool IsCombine => Combine is { Count: > 0 };
    }

    /// <summary>
    /// revit.transferParameters { ids? | categories?+elementKind? (else the selection), mappings: [...], format?, dryRun? (default true), limit? }.
    /// mapping = { destination, source } or { destination, combine: [{ name?, prefix?, suffix? }] }, optional updateScheduleColumns.
    /// </summary>
    public static object Transfer(UIApplication app, JObject args)
    {
        var uiDoc    = HandlerSupport.RequireUiDoc(app);
        var doc      = uiDoc.Document;
        var dryRun   = (bool?)args["dryRun"] ?? true;
        var limit    = HandlerSupport.ReadLimit(args);
        var format   = (string)args["format"] ?? "display";
        var mappings = ParseMappings(args);
        var elements = ResolveTargets(uiDoc, args);

        if (format is not ("display" or "number" or "raw"))
            throw new ArgumentException("'format' must be 'display', 'number' or 'raw'.");

        var rows          = new List<object>();
        var skipsByReason = new Dictionary<string, int>();
        var typeSlotsDone = new HashSet<string>();
        int written = 0, unchanged = 0, skipped = 0;
        var touched = new HashSet<long>();
        var scheduleOutcomes = new List<object>();

        using var tx = new Transaction(doc, "MCP - Transfer parameters");
        tx.Start();

        foreach (var element in elements)
        foreach (var mapping in mappings)
        {
            var (status, before, value) = ApplyOne(doc, element, mapping, format, typeSlotsDone);

            switch (status)
            {
                case "written":   written++; touched.Add(element.Id.GetIdValue()); break;
                case "unchanged": unchanged++; break;
                case "typeAlreadyDone": continue;
                default:
                    skipped++;
                    skipsByReason[status] = skipsByReason.TryGetValue(status, out var n) ? n + 1 : 1;
                    break;
            }

            if (status != "unchanged")
                rows.Add(new { id = element.Id.GetIdValue(), destination = mapping.Destination, status = status == "written" && dryRun ? "wouldWrite" : status, before, value });
        }

        foreach (var mapping in mappings.Where(m => !m.IsCombine && m.UpdateScheduleColumns))
            foreach (var swap in ScheduleFieldMigrator.SwapFieldEverywhere(doc, mapping.Source, mapping.Destination))
                if (swap.Outcome != ScheduleFieldSwapOutcome.SourceFieldNotFound)
                    scheduleOutcomes.Add(new { schedule = swap.ScheduleName, outcome = swap.Outcome.ToString() });

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied  = !dryRun,
            format,
            summary  = new { elements = elements.Count, elementsChanged = touched.Count, valuesWritten = written, unchanged, skipped },
            skippedBecause = skipsByReason,
            schedules      = scheduleOutcomes,
            truncated      = rows.Count > limit,
            rows           = rows.Take(limit).ToList(),
        };
    }

    // ---- one element, one mapping ------------------------------------------------------------------

    private static (string Status, string Before, string Value) ApplyOne(
        Document doc, Element element, Mapping mapping, string format, HashSet<string> typeSlotsDone)
    {
        string value;
        if (mapping.IsCombine)
        {
            var parts = new List<CombinePart>();
            foreach (var part in mapping.Combine)
            {
                if (string.IsNullOrEmpty(part.Name)) { parts.Add(new CombinePart(part.Prefix, null, part.Suffix)); continue; } // literal text

                var source = NamingParameters.Find(doc, element, part.Name);
                if (source is null) return ($"sourceNotFound:{part.Name}", null, null);
                parts.Add(new CombinePart(part.Prefix, ReadText(doc, source, format), part.Suffix));
            }
            value = CombineComposer.Compose(parts);
        }
        else
        {
            var source = NamingParameters.Find(doc, element, mapping.Source);
            if (source is null) return ($"sourceNotFound:{mapping.Source}", null, null);
            value = ReadText(doc, source, format);
        }

        var destination = NamingParameters.Find(doc, element, mapping.Destination);
        if (destination is null)     return ("destinationNotFound", null, value);
        if (destination.IsReadOnly)  return ("destinationReadOnly", null, value);

        // A type parameter is shared by every instance of the type: write it once, from the first instance.
        if (destination.Element.Id != element.Id
            && !typeSlotsDone.Add(destination.Element.Id.GetIdValue() + "|" + mapping.Destination.ToLowerInvariant()))
            return ("typeAlreadyDone", null, value);

        var check = DestinationValueParser.Validate(KindOf(destination.StorageType), value);
        if (!check.Ok) return ($"valueRejected:{check.Reason}", null, value);

        var before = NamingParameters.Display(doc, destination);
        if (!ParameterValueWriter.TrySetFromText(doc, destination, value))
            return ("writeRejected", before, value);

        var after = NamingParameters.Display(doc, destination);
        return (string.Equals(before, after, StringComparison.Ordinal) ? "unchanged" : "written", before, value);
    }

    private static string ReadText(Document doc, Parameter parameter, string format)
    {
        switch (format)
        {
            case "raw":
                // What the add-in does: numbers in Revit internal units (feet, square feet...).
                return RevitParameterUtils.GetParameterValueText(parameter, parameter.StorageType) ?? string.Empty;

            case "number" when NamingParameters.Read(parameter) is { } measure:
                return measure.Value.ToString("0.###", CultureInfo.InvariantCulture);

            default:
                return NamingParameters.Display(doc, parameter) ?? string.Empty;
        }
    }

    private static DestinationKind KindOf(StorageType type) => type switch
    {
        StorageType.String    => DestinationKind.Text,
        StorageType.Integer   => DestinationKind.Integer,
        StorageType.Double    => DestinationKind.Number,
        StorageType.ElementId => DestinationKind.ElementId,
        _                     => DestinationKind.Unsupported,
    };

    // ---- input -------------------------------------------------------------------------------------

    private static List<Mapping> ParseMappings(JObject args)
    {
        var mappings = ((args["mappings"] as JArray) ?? throw new ArgumentException("'mappings' must contain at least one mapping."))
            .Select(token => new Mapping
            {
                Destination = (string)token["destination"] ?? throw new ArgumentException("Every mapping needs a 'destination' parameter."),
                Source      = (string)token["source"],
                Combine     = (token["combine"] as JArray)?.Select(p => new Part
                {
                    Name   = (string)p["name"],
                    Prefix = (string)p["prefix"] ?? string.Empty,
                    Suffix = (string)p["suffix"] ?? string.Empty,
                }).ToList(),
                UpdateScheduleColumns = (bool?)token["updateScheduleColumns"] ?? false,
            }).ToList();

        if (mappings.Count == 0)
            throw new ArgumentException("'mappings' must contain at least one mapping.");

        foreach (var mapping in mappings.Where(m => !m.IsCombine && string.IsNullOrWhiteSpace(m.Source)))
            throw new ArgumentException($"Mapping to '{mapping.Destination}' needs a 'source' or a 'combine' list.");

        return mappings;
    }

    private static List<Element> ResolveTargets(UIDocument uiDoc, JObject args) =>
        HandlerSupport.ResolveTargets(uiDoc, args, MaxElements, selectionIncludesTypes: false);
}
