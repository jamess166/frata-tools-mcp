using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.Rebars;
using FrataToolsMcpBridge.Cover;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// Rebar cover by category. The user keeps rules (category -> rebar cover type per face) in a profile; applying them sets each host element's
/// "Rebar Cover" parameters from the rule of its own category, so "set the cover on all elements" needs no per-category instructions.
/// Writing goes through FrataLibrary's ElementCover, the same code the footing and wall rebar add-ins use.
/// </summary>
public static class RebarCoverHandler
{
    private static readonly Dictionary<string, BuiltInParameter> FaceParameters = new()
    {
        ["Top"]      = BuiltInParameter.CLEAR_COVER_TOP,
        ["Bottom"]   = BuiltInParameter.CLEAR_COVER_BOTTOM,
        ["Other"]    = BuiltInParameter.CLEAR_COVER_OTHER,
        ["Exterior"] = BuiltInParameter.CLEAR_COVER_EXTERIOR,
        ["Interior"] = BuiltInParameter.CLEAR_COVER_INTERIOR,
    };

    /// <summary>frata.cover.getConfig { profile? } - the rules, the rebar cover types in the project, and how many elements of each host category exist. Read-only.</summary>
    public static object GetConfig(UIApplication app, JObject args)
    {
        var doc = HandlerSupport.RequireUiDoc(app).Document;
        var map = CoverMapStore.LoadOrNew((string)args["profile"], out var name);
        var types = CoverTypes(doc);

        var categories = CoverFaces.ByCategory.Keys.Concat(map.Rules.Select(r => r.Category)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(c => new
            {
                category = c,
                elements = CountInstances(doc, c),
                hasRule  = map.Rules.Any(r => string.Equals(r.Category, c, StringComparison.OrdinalIgnoreCase)),
                faces    = CoverFaces.For(c),
            })
            .Where(c => c.elements > 0 || c.hasRule)
            .ToList();

        return new
        {
            profilesAvailable = CoverMapStore.ListNames(),
            profile           = name,
            file              = CoverMapStore.PathOf(name),
            saved             = CoverMapStore.Exists(name),
            rules             = map.Rules.Select(r => new
            {
                category = r.Category,
                faces    = r.Faces.ToDictionary(f => f.Key, f => new { name = f.Value.Name, distanceMm = f.Value.DistanceMm, existsInProject = types.ContainsKey(f.Value.Name) }),
            }).ToList(),
            coverTypesInProject = types.Values.Select(t => new { name = t.Name, distanceMm = Math.Round(UnitUtils.ConvertFromInternalUnits(t.CoverDistance, UnitTypeId.Millimeters), 1) })
                                       .OrderBy(t => t.distanceMm).ThenBy(t => t.name).ToList(),
            hostCategories = categories,
        };
    }

    /// <summary>
    /// frata.cover.updateConfig { profile?, saveAs?, changes: [{op, category, ...}], dryRun? (default true) } - edits the rules file (not the model).
    /// Applied to a copy and validated; backs up the previous file when saving.
    /// </summary>
    public static object UpdateConfig(UIApplication app, JObject args)
    {
        var doc     = HandlerSupport.RequireUiDoc(app).Document;
        var dryRun  = (bool?)args["dryRun"] ?? true;
        var changes = (args["changes"] as JArray)?.OfType<JObject>().ToList() ?? [];
        if (changes.Count == 0)
            throw new ArgumentException("'changes' must contain at least one { op, category, ... }.");

        var source = CoverMapStore.LoadOrNew((string)args["profile"], out var name);
        var saveAs = (string)args["saveAs"];
        var target = string.IsNullOrWhiteSpace(saveAs) ? name : saveAs.Trim();

        if (target != name && CoverMapStore.Exists(target))
            throw new ArgumentException($"A profile named '{target}' already exists; choose another 'saveAs' name or edit it directly.");

        var types  = CoverTypes(doc);
        var result = CoverMapEditor.Apply(source, changes, types.ContainsKey);

        foreach (var rule in result.Map.Rules.Where(r => !Enum.TryParse(r.Category, out BuiltInCategory _)))
            result.Errors.Add(new Naming.NamingIssue("categoryInvalid", rule.Category, $"'{rule.Category}' is not a Revit BuiltInCategory."));

        var canSave = result.Errors.Count == 0 && result.Changes.Count > 0;
        var backup  = !dryRun && canSave ? CoverMapStore.Save(result.Map, target) : null;

        return new
        {
            dryRun,
            applied  = !dryRun && canSave,
            profile  = name,
            savedAs  = target,
            file     = CoverMapStore.PathOf(target),
            backup,
            changes  = result.Changes,
            errors   = result.Errors.Select(i => new { code = i.Code, where = i.Field, detail = i.Detail }).ToList(),
            warnings = result.Warnings.Select(i => new { code = i.Code, where = i.Field, detail = i.Detail }).ToList(),
            note     = result.Errors.Count > 0 ? "Nothing saved: fix the errors first." : null,
        };
    }

    /// <summary>
    /// frata.cover.apply { profile?, categories?, ids?, onlyEmpty?, createMissing?, dryRun? (default true), limit? } - sets the rebar cover parameters of the
    /// host elements from the rule of their category. Default targets: every element of every category that has a rule.
    /// </summary>
    public static object Apply(UIApplication app, JObject args)
    {
        var doc           = HandlerSupport.RequireUiDoc(app).Document;
        var dryRun        = (bool?)args["dryRun"] ?? true;
        var onlyEmpty     = (bool?)args["onlyEmpty"] ?? false;
        var createMissing = (bool?)args["createMissing"] ?? false;
        var limit         = HandlerSupport.ReadLimit(args);
        var map           = CoverMapStore.LoadOrNew((string)args["profile"], out var profileName);

        if (map.Rules.Count == 0)
            return new
            {
                dryRun, applied = false, decisionRequired = true,
                question    = "There are no cover rules yet. Ask the user which rebar cover type each host category should get, then save them.",
                howToAnswer = "Call frata_cover_get_config to see the cover types and host categories in this project, then frata_cover_update_config with setRule changes (dryRun first).",
            };

        var onlyCategories = HandlerSupport.ReadStrings(args, "categories");
        var rules = map.Rules
            .Where(r => onlyCategories.Count == 0 || onlyCategories.Any(c => string.Equals(c, r.Category, StringComparison.OrdinalIgnoreCase)))
            .Where(r => Enum.TryParse(r.Category, out BuiltInCategory _))
            .ToList();

        if (rules.Count == 0)
            throw new ArgumentException("None of the requested categories has a rule. Rules: " + string.Join(", ", map.Rules.Select(r => r.Category)));

        var explicitIds = HandlerSupport.ReadIds(args).Select(i => i.GetIdValue()).ToHashSet();

        var types   = CoverTypes(doc);
        var created = new List<string>();
        var missing = new List<object>();
        var rows    = new List<object>();
        var perCategory = new List<object>();

        using var tx = new Transaction(doc, "MCP - Set rebar cover");
        tx.Start();

        foreach (var rule in rules)
        {
            var category = (BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), rule.Category);

            // Resolve (and, when allowed, create) each cover type the rule needs.
            var resolved = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
            foreach (var cover in rule.Faces.Values.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            {
                if (types.TryGetValue(cover.Name, out var existing)) { resolved[cover.Name] = existing.Id; continue; }

                if (createMissing && cover.DistanceMm is > 0)
                {
                    var made = RebarCoverType.Create(doc, cover.Name, UnitUtils.ConvertToInternalUnits(cover.DistanceMm.Value, UnitTypeId.Millimeters));
                    types[cover.Name] = made;
                    resolved[cover.Name] = made.Id;
                    created.Add($"{cover.Name} ({cover.DistanceMm} mm)");
                }
                else
                {
                    missing.Add(new { category = rule.Category, coverType = cover.Name, canBeCreated = cover.DistanceMm is > 0 });
                }
            }

            var elements = new FilteredElementCollector(doc).OfCategory(category).WhereElementIsNotElementType().ToElements()
                .Where(e => explicitIds.Count == 0 || explicitIds.Contains(e.Id.GetIdValue())).ToList();

            int written = 0, unchanged = 0, alreadySet = 0, missingType = 0, elementsChanged = 0;

            foreach (var element in elements)
            {
                var changedHere = false;

                foreach (var faceParameter in FaceParameters)
                {
                    var face        = faceParameter.Key;
                    var parameterId = faceParameter.Value;

                    var cover = rule.Faces.TryGetValue(face, out var specific) ? specific
                              : rule.Faces.TryGetValue(CoverFaces.All, out var general) ? general : null;
                    if (cover is null) continue;

                    var parameter = element.get_Parameter(parameterId);
                    if (parameter is not { IsReadOnly: false, StorageType: StorageType.ElementId }) continue; // this element has no such face

                    if (!resolved.TryGetValue(cover.Name, out var typeId)) { missingType++; continue; }

                    var current = parameter.AsElementId();
                    if (current == typeId) { unchanged++; continue; }
                    if (onlyEmpty && current != ElementId.InvalidElementId) { alreadySet++; continue; }

                    var before = doc.GetElement(current)?.Name;
                    if (ElementCover.Write(element, typeId, parameterId) == 0) continue;

                    written++;
                    changedHere = true;
                    rows.Add(new { id = element.Id.GetIdValue(), category = rule.Category, face, from = before, to = cover.Name, status = dryRun ? "wouldWrite" : "written" });
                }

                if (changedHere) elementsChanged++;
            }

            perCategory.Add(new { category = rule.Category, elements = elements.Count, elementsChanged, valuesWritten = written, unchanged, keptBecauseAlreadySet = alreadySet, skippedMissingCoverType = missingType });
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        // Host categories that exist in the model but have no rule: the user may want to add one.
        var unmapped = onlyCategories.Count > 0 ? [] : CoverFaces.ByCategory.Keys
            .Where(c => !map.Rules.Any(r => string.Equals(r.Category, c, StringComparison.OrdinalIgnoreCase)))
            .Select(c => new { category = c, elements = CountInstances(doc, c) })
            .Where(c => c.elements > 0).ToList();

        return new
        {
            dryRun,
            applied   = !dryRun,
            profile   = profileName,
            onlyEmpty,
            perCategory,
            createdCoverTypes = created,
            missingCoverTypes = missing,
            categoriesWithoutRule = unmapped,
            truncated = rows.Count > limit,
            rows      = rows.Take(limit).ToList(),
        };
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static Dictionary<string, RebarCoverType> CoverTypes(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(RebarCoverType)).Cast<RebarCoverType>()
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToDictionary(t => t.Name, t => t, StringComparer.OrdinalIgnoreCase);

    private static int CountInstances(Document doc, string categoryName) =>
        Enum.TryParse(categoryName, out BuiltInCategory category)
            ? new FilteredElementCollector(doc).OfCategory(category).WhereElementIsNotElementType().GetElementCount()
            : 0;
}
