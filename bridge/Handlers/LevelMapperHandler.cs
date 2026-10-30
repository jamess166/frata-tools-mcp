using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.Geometry;
using FrataLibrary.Revit.Parameters;
using Manage.Addins.LevelMapper.Model;     // LevelDetectionMode: linked from the LevelMapper add-in
using Manage.Addins.LevelMapper.Services;  // LevelMappingService (detection): linked from the add-in
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Manage / LevelMapper for MCP. Detects which level each element belongs to from its vertical extents (the add-in's own
/// detection code, linked) or assigns a chosen level, then sets the element's level parameter while keeping its position (the offset is adjusted),
/// and/or writes the level name to a text parameter. The add-in's "level views" feature (creating views and filters per level) is not covered.
/// </summary>
public static class LevelMapperHandler
{
    /// <summary>frata.levels.list - the project's levels, lowest first. Read-only.</summary>
    public static object ListLevels(UIApplication app, JObject args)
    {
        var doc = HandlerSupport.RequireUiDoc(app).Document;

        return LevelCollector.GetLevelsOrdered(doc)
            .Select(l => new { id = l.Id.GetIdValue(), name = l.Name, elevationMm = Math.Round(UnitUtils.ConvertFromInternalUnits(l.Elevation, UnitTypeId.Millimeters), 1) })
            .ToList();
    }

    /// <summary>
    /// frata.mapLevels { mode: "auto"|"custom", detection? (auto), discardNearest?, toleranceMm?, level? (custom: name or id), assignLevel? (default true),
    /// textParameter?, ids? | categories?+elementKind? (else the selection), dryRun? (default true), limit? }.
    /// </summary>
    public static object Map(UIApplication app, JObject args)
    {
        var uiDoc  = HandlerSupport.RequireUiDoc(app);
        var doc    = uiDoc.Document;
        var dryRun = (bool?)args["dryRun"] ?? true;
        var limit  = HandlerSupport.ReadLimit(args);
        var mode   = (string)args["mode"] ?? throw new ArgumentException("'mode' is required: \"auto\" (detect each element's level) or \"custom\" (assign one level to all).");
        var assign = (bool?)args["assignLevel"] ?? true;
        var textName = (string)args["textParameter"];

        if (!assign && string.IsNullOrWhiteSpace(textName))
            throw new ArgumentException("Nothing to write: assignLevel is false and no textParameter was given.");

        var levels = LevelCollector.GetLevelsOrdered(doc);
        if (levels.Count == 0) throw new InvalidOperationException("The project has no levels.");

        var detection = ParseDetection((string)args["detection"], mode);
        if (mode == "auto" && detection is null)
            return DetectionQuestion(dryRun);

        var customLevel = mode == "custom" ? FindLevel(levels, (string)args["level"]) : null;
        var tolerance   = UnitUtils.ConvertToInternalUnits((double?)args["toleranceMm"] ?? 0, UnitTypeId.Millimeters);
        var discard     = (bool?)args["discardNearest"] ?? false;

        var elements = HandlerSupport.ResolveTargets(uiDoc, args).Where(e => e.Category is not null).ToList();

        var rows    = new List<object>();
        var reasons = new Dictionary<string, int>();
        var perLevel = new Dictionary<string, int>();
        int mapped = 0, skipped = 0;

        using var tx = new Transaction(doc, "MCP - Map levels");
        tx.Start();

        foreach (var element in elements)
        {
            var level = mode == "custom" ? customLevel : LevelMappingService.DetectLevel(element, levels, detection.Value, discard, tolerance);
            var current = CurrentLevelName(doc, element);

            var failure = level is null ? "noLevelDetected" : TryApply(doc, element, level, assign, textName);

            if (failure is null)
            {
                mapped++;
                perLevel[level.Name] = perLevel.TryGetValue(level.Name, out var n) ? n + 1 : 1;
            }
            else
            {
                skipped++;
                reasons[failure] = reasons.TryGetValue(failure, out var n) ? n + 1 : 1;
            }

            rows.Add(new
            {
                id = element.Id.GetIdValue(), category = ElementDataReader.GetCategoryDisplayName(element),
                currentLevel = current, level = level?.Name,
                status = failure ?? (dryRun ? "wouldMap" : "mapped"),
            });
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied  = !dryRun,
            mode, detection = detection?.ToString(), assignLevel = assign, textParameter = textName,
            summary  = new { elements = elements.Count, mapped, skipped },
            perLevel,
            skippedBecause = reasons,
            truncated = rows.Count > limit,
            rows      = rows.Take(limit).ToList(),
        };
    }

    // ---- input -------------------------------------------------------------------------------------

    private static LevelDetectionMode? ParseDetection(string text, string mode)
    {
        if (mode is not ("auto" or "custom")) throw new ArgumentException("'mode' must be \"auto\" or \"custom\".");
        if (mode == "custom" || string.IsNullOrWhiteSpace(text)) return null;

        return Enum.TryParse(text, ignoreCase: true, out LevelDetectionMode parsed)
            ? parsed
            : throw new ArgumentException("'detection' must be NearestBelow, NearestAbove or Nearest.");
    }

    private static object DetectionQuestion(bool dryRun) => new
    {
        dryRun,
        applied          = false,
        decisionRequired = true,
        question         = "How should the level of each element be detected? Ask the user; do not choose for them.",
        options = new[]
        {
            new { value = "NearestBelow", meaning = "The closest level at or below the element's lowest point (e.g. a column belongs to the level it stands on)." },
            new { value = "NearestAbove", meaning = "The closest level above the element's highest point (e.g. a beam belongs to the level above it)." },
            new { value = "Nearest",      meaning = "The level closest to the element's vertical range, whichever side." },
        },
        howToAnswer = "Call again with 'detection'. Optionally discardNearest=true with toleranceMm to skip a level the element only touches.",
    };

    private static Level FindLevel(IReadOnlyList<Level> levels, string idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) throw new ArgumentException("mode \"custom\" needs 'level' (a level name or id).");

        return levels.FirstOrDefault(l => string.Equals(l.Name, idOrName, StringComparison.OrdinalIgnoreCase)
                                          || l.Id.GetIdValue().ToString() == idOrName)
            ?? throw new ArgumentException($"Level '{idOrName}' not found. Levels: {string.Join(", ", levels.Select(l => l.Name))}");
    }

    private static string CurrentLevelName(Document doc, Element element)
    {
        var parameter = element is MEPCurve ? element.get_Parameter(BuiltInParameter.RBS_START_LEVEL_PARAM) : GetMapping(element)?.Level;
        return parameter?.StorageType == StorageType.ElementId ? (doc.GetElement(parameter.AsElementId()) as Level)?.Name : null;
    }

    // ---- writing: mirrors the add-in's LevelWriterService (its UI-bound version cannot be linked) ----

    /// <summary>Returns null on success, otherwise a short reason code.</summary>
    private static string TryApply(Document doc, Element element, Level level, bool assign, string textName)
    {
        if (!assign)
            return TryWriteText(doc, element, level, textName);

        if (element is MEPCurve curve)
            return ApplyToMepCurve(doc, curve, level, textName);

        var mapping = GetMapping(element);
        if (mapping?.Level is null)
        {
            // Nothing can hold a level: still fine when only the text is wanted, or when the read-only Schedule Level already matches.
            if (!string.IsNullOrWhiteSpace(textName)) return TryWriteText(doc, element, level, textName);
            return ScheduleLevelMatches(element, level) ? null : "levelReadOnly";
        }

        var absoluteZ = mapping.AbsoluteZ ?? ElementGeometryUtils.GetElementElevationZ(element);

        try { mapping.Level.Set(level.Id); }
        catch { return "setLevelFailed"; }

        if (absoluteZ.HasValue && mapping.Offset is not null)
        {
            try { mapping.Offset.Set(absoluteZ.Value - level.Elevation); }
            catch { return "offsetPreservationFailed"; }
        }

        return TryWriteText(doc, element, level, textName);
    }

    private static string ApplyToMepCurve(Document doc, MEPCurve curve, Level level, string textName)
    {
        var levelParameter = curve.get_Parameter(BuiltInParameter.RBS_START_LEVEL_PARAM);
        if (levelParameter is null || levelParameter.IsReadOnly) return "noWritableLevelParameter";

        var currentLevel = doc.GetElement(levelParameter.AsElementId()) as Level;
        var absoluteZ    = currentLevel is null ? (double?)null : currentLevel.Elevation + curve.LevelOffset;

        try { levelParameter.Set(level.Id); }
        catch { return "setLevelFailed"; }

        if (absoluteZ.HasValue)
        {
            try { curve.LevelOffset = absoluteZ.Value - level.Elevation; }
            catch { return "offsetPreservationFailed"; }
        }

        return TryWriteText(doc, curve, level, textName);
    }

    private static string TryWriteText(Document doc, Element element, Level level, string textName)
    {
        if (string.IsNullOrWhiteSpace(textName)) return null;

        var parameter = NamingParameters.Find(doc, element, textName);
        return parameter is { IsReadOnly: false } && FrataLibrary.Revit.Parameters.ParameterValueWriter.TrySetFromText(doc, parameter, level.Name)
            ? null
            : "writeTextFailed";
    }

    private static bool ScheduleLevelMatches(Element element, Level level)
    {
        Parameter scheduleLevel;
        try { scheduleLevel = element.get_Parameter(BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM); }
        catch { return false; }

        return scheduleLevel is { StorageType: StorageType.ElementId } && scheduleLevel.AsElementId() == level.Id;
    }

    private sealed record Mapping(Parameter Level, Parameter Offset, double? AbsoluteZ);

    private static readonly BuiltInParameter[] GenericLevelParams =
    [
        BuiltInParameter.WALL_BASE_CONSTRAINT, BuiltInParameter.LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM,
        BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
        BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM,
    ];

    private static readonly BuiltInParameter[] GenericOffsetParams =
    [
        BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, BuiltInParameter.WALL_BASE_OFFSET, BuiltInParameter.SCHEDULE_BASE_LEVEL_OFFSET_PARAM,
        BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, BuiltInParameter.INSTANCE_ELEVATION_PARAM,
    ];

    /// <summary>Which level and offset parameters hold an element's level, by kind of element (same tables as the add-in).</summary>
    private static Mapping GetMapping(Element element)
    {
        var category = element.Category?.Id.GetIdValue();

        if (element is Wall)
            return Pair(element, [BuiltInParameter.WALL_BASE_CONSTRAINT], [BuiltInParameter.WALL_BASE_OFFSET]);
        if (category == (long)BuiltInCategory.OST_Floors)
            return Pair(element, [BuiltInParameter.LEVEL_PARAM], [BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM]);
        if (category == (long)BuiltInCategory.OST_StructuralColumns)
            return Pair(element,
                [BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM,
                 BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.LEVEL_PARAM],
                [BuiltInParameter.SCHEDULE_BASE_LEVEL_OFFSET_PARAM, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM]);
        if (category == (long)BuiltInCategory.OST_StructuralFoundation)
            return Pair(element, [BuiltInParameter.FAMILY_LEVEL_PARAM], [BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM]);
        if (IsMepFamilyElement(category))
            return Pair(element, [BuiltInParameter.FAMILY_LEVEL_PARAM], [BuiltInParameter.INSTANCE_ELEVATION_PARAM]);

        var level = Writable(element, GenericLevelParams);
        if (level is null) return null;

        // "Schedule Level" only: Revit derives its offset itself, so none is written.
        if (element.get_Parameter(BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM)?.Id == level.Id)
            return new Mapping(level, null, null);

        var offset = Writable(element, GenericOffsetParams);
        return new Mapping(level, offset, ReferenceElevation(level, offset));
    }

    private static Mapping Pair(Element element, BuiltInParameter[] levelParams, BuiltInParameter[] offsetParams)
    {
        var level = Writable(element, levelParams);
        if (level is null) return null;

        var offset = Writable(element, offsetParams);
        return new Mapping(level, offset, ReferenceElevation(level, offset));
    }

    private static double? ReferenceElevation(Parameter level, Parameter offset)
    {
        if (level.StorageType != StorageType.ElementId) return null;
        if (level.Element.Document.GetElement(level.AsElementId()) is not Level current) return null;

        return current.Elevation + (offset?.StorageType == StorageType.Double ? offset.AsDouble() : 0);
    }

    private static Parameter Writable(Element element, BuiltInParameter[] candidates)
    {
        foreach (var bip in candidates)
        {
            try
            {
                var parameter = element.get_Parameter(bip);
                if (parameter is { IsReadOnly: false }) return parameter;
            }
            catch { /* a built-in parameter this element kind does not have */ }
        }
        return null;
    }

    private static bool IsMepFamilyElement(long? category) => category is
        (long)BuiltInCategory.OST_PipeFitting or (long)BuiltInCategory.OST_PipeAccessory or (long)BuiltInCategory.OST_DuctFitting
        or (long)BuiltInCategory.OST_DuctAccessory or (long)BuiltInCategory.OST_ConduitFitting or (long)BuiltInCategory.OST_CableTrayFitting
        or (long)BuiltInCategory.OST_MechanicalEquipment or (long)BuiltInCategory.OST_PlumbingFixtures;
}
