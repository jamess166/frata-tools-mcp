using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.Parameters;
using FrataLibrary.Revit.Rebars;
using FrataLibrary.Revit.Utils;
using FrataToolsMcpBridge.Cover;
using FrataToolsMcpBridge.Footing;
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;
using Structure.Addins.FootingRebar.Core.Services; // FootingRebarCreationService: the add-in's own engine, linked
using Structure.Addins.FootingRebar.Model;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Structure / FootingRebar for MCP. Creates the bottom (and optionally top) rebar mesh of isolated footings from a spec the model reads
/// off a drawing: bar type and spacing for the bars running along plan X and along plan Y. The add-in's creation engine is linked, not rewritten, so the
/// bars are placed exactly as the add-in would. Before creating anything it checks each footing's cover against the cover it should have and asks.
/// </summary>
public static class FootingRebarHandler
{
    private const int MaxFootings = 200;

    private sealed record DirSpec(string BarType, double SpacingMm, string HookType, double? DiameterMm);
    private sealed record MeshSpec(DirSpec AlongX, DirSpec AlongY);
    private sealed record Found(FamilyInstance Footing, List<string> MatchedBy);

    private static readonly (string Face, BuiltInParameter Parameter)[] CoverFacesUsed =
    [
        ("Top", BuiltInParameter.CLEAR_COVER_TOP),
        ("Bottom", BuiltInParameter.CLEAR_COVER_BOTTOM),
        ("Other", BuiltInParameter.CLEAR_COVER_OTHER),
    ];

    // ---- discovery ---------------------------------------------------------------------------------

    /// <summary>frata.footing.options { match?, matchBy?, ids? } - the footings that match, the bar/hook/cover types of the project, and the cover rule for footings. Read-only.</summary>
    public static object Options(UIApplication app, JObject args)
    {
        var doc = HandlerSupport.RequireUiDoc(app).Document;

        var found = HasSelector(args) ? FindFootings(doc, args) : null;
        var rule  = CoverMapStore.LoadOrNew(null, out _).Rules.FirstOrDefault(r => r.Category == "OST_StructuralFoundation");

        return new
        {
            footings = found?.Select(f => Describe(doc, f)).ToList(),
            footingsFound = found?.Count,
            barTypes = BarTypes(doc).Values.Select(t => new { name = t.Name, diameterMm = DiameterMm(t) }).OrderBy(t => t.diameterMm).ToList(),
            hookTypes = new FilteredElementCollector(doc).OfClass(typeof(RebarHookType)).Cast<RebarHookType>().Select(h => h.Name).OrderBy(n => n).ToList(),
            coverTypes = CoverTypes(doc).Values.Select(t => new { name = t.Name, distanceMm = Math.Round(UnitUtils.ConvertFromInternalUnits(t.CoverDistance, UnitTypeId.Millimeters), 1) })
                                         .OrderBy(t => t.distanceMm).ToList(),
            coverRuleForFootings = rule?.Faces.ToDictionary(f => f.Key, f => f.Value.Name),
        };
    }

    // ---- create ------------------------------------------------------------------------------------

    public static object Create(UIApplication app, JObject args)
    {
        var doc    = HandlerSupport.RequireUiDoc(app).Document;
        var dryRun = (bool?)args["dryRun"] ?? true;

        // 1. The spec, exactly as read from the drawing.
        var bottom = ParseMesh(args["bottom"] as JObject, "bottom") ?? throw new ArgumentException("'bottom' is required: { runsAlongX: {barType, spacingMm}, runsAlongY: {barType, spacingMm} }.");
        var top    = ParseMesh(args["top"] as JObject, "top");
        var outerText = (string)args["outerLayer"];
        var framePlan = ((string)args["frame"] ?? "plan") == "plan";

        if (outerText is not ("runsAlongX" or "runsAlongY"))
            return Decision(dryRun, "outerLayer",
                "Which bar direction goes in the OUTER layer (closest to the face: lower for the bottom mesh, upper for the top mesh)? The drawing does not say. Ask the user; a common rule is that the direction with the longer span goes outermost.",
                new { options = new[] { "runsAlongX", "runsAlongY" } });

        var outerPlan = outerText == "runsAlongX" ? Axis.X : Axis.Y;

        // 2. Bar types: the drawing's size (Ø1", #8, 25M...) is matched to the project's bar type by name and, failing that, by DIAMETER,
        //    because project types are rarely named like the drawing (the 1" bar may be "AC-1\"" or "#8"). Ambiguity is asked, never guessed.
        var barTypes  = BarTypes(doc);
        var hookTypes = new FilteredElementCollector(doc).OfClass(typeof(RebarHookType)).Cast<RebarHookType>().ToDictionary(h => h.Name, h => h, StringComparer.OrdinalIgnoreCase);
        var available = barTypes.Values.Select(t => new BarCandidate(t.Name, DiameterMm(t))).ToList();

        var resolvedBars = new Dictionary<DirSpec, RebarBarType>();
        var barReport    = new List<object>();
        var unresolved   = new List<object>();

        foreach (var spec in new[] { bottom.AlongX, bottom.AlongY, top?.AlongX, top?.AlongY }.Where(s => s is not null).Distinct())
        {
            var found = BarSize.Find(available, spec.BarType, spec.DiameterMm);

            if (found.Chosen is not null)
            {
                resolvedBars[spec] = barTypes[found.Chosen.Name];
                barReport.Add(new { requested = spec.BarType, projectType = found.Chosen.Name, diameterMm = found.Chosen.DiameterMm, matchedBy = found.Kind.ToString() });
            }
            else
            {
                unresolved.Add(new
                {
                    kind = "barType", requested = spec.BarType, readAsDiameterMm = found.RequestedDiameterMm,
                    problem = found.Kind == BarMatchKind.Ambiguous ? "more than one project bar type has that diameter" : "no project bar type has that diameter",
                    candidates = found.Candidates.Take(8).Select(c => new { name = c.Name, diameterMm = c.DiameterMm }).ToList(),
                });
            }

            if (!string.IsNullOrWhiteSpace(spec.HookType) && !hookTypes.ContainsKey(spec.HookType))
                unresolved.Add(new { kind = "hookType", requested = spec.HookType, readAsDiameterMm = (double?)null, problem = "not found", candidates = hookTypes.Keys.OrderBy(n => n).Take(8).Select(n => new { name = n, diameterMm = 0.0 }).ToList() });
        }

        if (unresolved.Count > 0)
            return Decision(dryRun, "types",
                "Some bar or hook types could not be matched to the project. Ask the user which project type to use for each one, then call again with that type's exact name as barType (or with diameterMm).",
                new { unresolved, matchedSoFar = barReport });

        // 3. The footings.
        var footings = FindFootings(doc, args);
        if (footings.Count == 0)
            throw new InvalidOperationException("No footings matched. Use revit_find_elements or frata_footing_rebar_options to see what exists (match by Mark, Type Mark, type name or family name).");
        if (footings.Count > MaxFootings)
            throw new ArgumentException($"{footings.Count} footings is too many for one call (maximum {MaxFootings}). Narrow the match or pass ids.");

        // 4. The cover the footings should have.
        var covers = CoverTypes(doc);
        var target = ResolveTargetCover(args, covers, out var targetSource, out var targetProblem);
        if (targetProblem is not null)
            return Decision(dryRun, "cover", targetProblem, new { coverTypes = covers.Values.Select(t => t.Name).OrderBy(n => n).ToList() });

        // 5. Preflight per footing: axes, existing rebar, current cover.
        var plans = footings.Select(f => Preflight(doc, f, target, outerPlan, framePlan)).ToList();
        var existingPolicy = (string)args["existingRebar"] ?? "skip";
        var coverPolicy    = (string)args["coverPolicy"];

        var needsCoverAnswer = plans.Where(p => p.SkipReason is null && (p.Mismatches.Count > 0 || p.MissingCover)).ToList();

        // Without a target cover there is nothing to compare or update to: a footing with no cover would silently get a built-in default.
        if (target is null && needsCoverAnswer.Count > 0)
            return Decision(dryRun, "cover", CoverQuestion(hasTarget: false), new
            {
                footings = needsCoverAnswer.Select(p => new { id = p.Found.Footing.Id.GetIdValue(), mark = p.Mark, type = p.TypeName, currentCover = p.Current }).ToList(),
                coverTypes = covers.Values.Select(t => t.Name).OrderBy(n => n).ToList(),
                howToAnswer = "Call again with coverType (an existing rebar cover type), or save a cover rule for OST_StructuralFoundation with frata_cover_update_config.",
            });

        if (needsCoverAnswer.Count > 0 && coverPolicy is null)
            return Decision(dryRun, "cover", CoverQuestion(hasTarget: true), new
            {
                targetCover = target?.ToDictionary(t => t.Key, t => t.Value.Name),
                targetSource,
                footings = needsCoverAnswer.Select(p => new
                {
                    id = p.Found.Footing.Id.GetIdValue(), mark = p.Mark, type = p.TypeName,
                    currentCover = p.Current, mismatches = p.Mismatches, coverNotSet = p.MissingCover,
                }).ToList(),
                options = new object[]
                {
                    new { value = "updateToMatch", meaning = "Set the footing's cover parameters to the target cover first, then build the bars with it (the model and the bars agree)." },
                    new { value = "keepElement",   meaning = "Keep the footing's current cover and build the bars with it (needs a cover to be set on the footing)." },
                    new { value = "pickedOnly",    meaning = "Build the bars with the target cover but leave the footing's own cover parameters untouched (needs one target cover for all faces)." },
                },
            });

        if (coverPolicy is not (null or "updateToMatch" or "keepElement" or "pickedOnly"))
            throw new ArgumentException("'coverPolicy' must be updateToMatch, keepElement or pickedOnly.");
        if (coverPolicy == "pickedOnly" && (target is null || target.Values.Select(t => t.Id).Distinct().Count() != 1))
            throw new ArgumentException("coverPolicy 'pickedOnly' needs a single target cover type for all faces (pass coverType).");
        if (coverPolicy == "keepElement" && plans.Any(p => p.SkipReason is null && p.MissingCover))
            throw new ArgumentException("coverPolicy 'keepElement' cannot be used: some footings have no cover set. Use updateToMatch or pickedOnly with a target cover.");
        if (existingPolicy is not ("skip" or "add"))
            throw new ArgumentException("'existingRebar' must be skip or add.");

        // 6. Build (inside a transaction that a dry run rolls back).
        var layerName = (string)args["layerParameter"]?["name"];
        var bottomTag = (string)args["layerParameter"]?["bottomValue"] ?? "INF";
        var topTag    = (string)args["layerParameter"]?["topValue"] ?? "SUP";
        var rows      = new List<object>();
        int sets = 0, bars = 0, created = 0, skipped = 0, failed = 0;

        using var tx = new Transaction(doc, "MCP - Footing rebar");
        tx.Start();

        foreach (var plan in plans)
        {
            var footing = plan.Found.Footing;
            var baseRow = new { id = footing.Id.GetIdValue(), mark = plan.Mark, type = plan.TypeName, plan.SizeMm, plan.AngleDegrees, plan.ExistingRebar };

            if (plan.SkipReason is not null)
            {
                skipped++;
                rows.Add(new { baseRow.id, baseRow.mark, baseRow.type, baseRow.SizeMm, baseRow.AngleDegrees, baseRow.ExistingRebar, status = plan.SkipReason, bottomSets = 0, topSets = 0, bars = 0 });
                continue;
            }

            if (plan.ExistingRebar > 0 && existingPolicy == "skip")
            {
                skipped++;
                rows.Add(new { baseRow.id, baseRow.mark, baseRow.type, baseRow.SizeMm, baseRow.AngleDegrees, baseRow.ExistingRebar, status = "alreadyHasRebar (existingRebar=skip)", bottomSets = 0, topSets = 0, bars = 0 });
                continue;
            }

            using var one = new SubTransaction(doc);
            one.Start();

            try
            {
                if (coverPolicy == "updateToMatch" && target is not null)
                    foreach (var (face, parameter) in CoverFacesUsed)
                        if (target.TryGetValue(face, out var wanted)) ElementCover.Write(footing, wanted.Id, parameter);

                var request = BuildRequest(doc, plan, bottom, top, resolvedBars, hookTypes, outerPlan, framePlan, coverPolicy, target);
                var (bottomRebars, topRebars) = FootingRebarCreationService.CreateRebars(doc, footing, request);

                if (bottomRebars.Count + topRebars.Count == 0)
                {
                    one.RollBack();
                    failed++;
                    rows.Add(new { baseRow.id, baseRow.mark, baseRow.type, baseRow.SizeMm, baseRow.AngleDegrees, baseRow.ExistingRebar, status = "noRebarCreated (footing geometry too small for the cover and spacing?)", bottomSets = 0, topSets = 0, bars = 0 });
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(layerName))
                {
                    Tag(doc, bottomRebars, layerName, bottomTag);
                    Tag(doc, topRebars, layerName, topTag);
                }

                one.Commit();

                var n = bottomRebars.Concat(topRebars).Sum(r => r.NumberOfBarPositions);
                created++; sets += bottomRebars.Count + topRebars.Count; bars += n;
                rows.Add(new { baseRow.id, baseRow.mark, baseRow.type, baseRow.SizeMm, baseRow.AngleDegrees, baseRow.ExistingRebar, status = dryRun ? "wouldCreate" : "created", bottomSets = bottomRebars.Count, topSets = topRebars.Count, bars = n });
            }
            catch (Exception ex)
            {
                one.RollBack();
                failed++;
                rows.Add(new { baseRow.id, baseRow.mark, baseRow.type, baseRow.SizeMm, baseRow.AngleDegrees, baseRow.ExistingRebar, status = $"failed: {ex.Message}", bottomSets = 0, topSets = 0, bars = 0 });
            }
        }

        if (dryRun) tx.RollBack(); else tx.Commit();

        return new
        {
            dryRun,
            applied   = !dryRun,
            spec      = new { outerLayer = outerText, frame = framePlan ? "plan" : "footing", bottom = Show(bottom), top = top is null ? null : Show(top) },
            barTypes  = barReport,
            cover     = new { policy = coverPolicy, target = target?.ToDictionary(t => t.Key, t => t.Value.Name), source = targetSource },
            summary   = new { footings = plans.Count, footingsWithRebar = created, rebarSets = sets, bars, skipped, failed },
            footings  = rows,
        };
    }

    // ---- request -----------------------------------------------------------------------------------

    private sealed record Plan(
        Found Found, string Mark, string TypeName, object SizeMm, double AngleDegrees, int ExistingRebar,
        Dictionary<string, string> Current, List<string> Mismatches, bool MissingCover, string SkipReason);

    private static Plan Preflight(Document doc, Found found, Dictionary<string, RebarCoverType> target, Axis outerPlan, bool framePlan)
    {
        var footing   = found.Footing;
        var transform = footing.GetTransform();
        var angle     = FootingAxes.AngleDegrees(transform.BasisX.X, transform.BasisX.Y);

        var current    = new Dictionary<string, string>();
        var mismatches = new List<string>();
        var missing    = false;

        foreach (var (face, parameter) in CoverFacesUsed)
        {
            var p = footing.get_Parameter(parameter);
            if (p is not { StorageType: StorageType.ElementId }) continue; // this footing has no such face

            var set = p.AsElementId() is { } id && doc.GetElement(id) is RebarCoverType type ? type : null;
            current[face] = set?.Name;

            if (set is null) missing = true;
            if (target is not null && target.TryGetValue(face, out var wanted) && set?.Id != wanted.Id)
                mismatches.Add($"{face}: {set?.Name ?? "(not set)"} -> {wanted.Name}");
        }

        // Plan directions only make sense for footings parallel to the plan axes.
        string skip = null;
        if (framePlan && FootingAxes.LocalAxisAlong(transform.BasisX.X, transform.BasisX.Y, outerPlan) is null)
            skip = $"angledFooting ({angle} deg): not parallel to the plan axes, so 'along X/Y' is ambiguous. Use frame='footing' to apply the directions to the footing's own axes.";

        var existing = RebarHostData.GetRebarHostData(footing)?.GetRebarsInHost().Count ?? 0;
        var (size, _) = Size(footing);

        return new Plan(found, Mark(footing), footing.Name, size, angle, existing, current, mismatches, missing, skip);
    }

    private static FootingRebarRequest BuildRequest(
        Document doc, Plan plan, MeshSpec bottom, MeshSpec top,
        Dictionary<DirSpec, RebarBarType> resolvedBars, Dictionary<string, RebarHookType> hookTypes,
        Axis outerPlan, bool framePlan, string coverPolicy, Dictionary<string, RebarCoverType> target)
    {
        var transform = plan.Found.Footing.GetTransform();

        // Which of the footing's own axes is the outer layer? (In 'footing' frame the plan names already are the footing's axes;
        // in 'plan' frame angled footings were skipped in the preflight, so the mapping exists here.)
        var outerLocal = framePlan
            ? FootingAxes.LocalAxisAlong(transform.BasisX.X, transform.BasisX.Y, outerPlan) ?? outerPlan
            : outerPlan;

        var invert = FootingAxes.InvertPreviewFor(outerLocal);

        MeshDirectionConfig Dir(DirSpec spec) => new(
            resolvedBars[spec].Id,
            // The add-in takes spacing in the project's reinforcement spacing unit.
            UnitConversionUtils.ReinfSpacingToDisplay(doc, UnitUtils.ConvertToInternalUnits(spec.SpacingMm, UnitTypeId.Millimeters)),
            string.IsNullOrWhiteSpace(spec.HookType) ? ElementId.InvalidElementId : hookTypes[spec.HookType].Id);

        // The first direction (Dir1) is the outer layer.
        DirSpec First(MeshSpec m)  => outerPlan == Axis.X ? m.AlongX : m.AlongY;
        DirSpec Second(MeshSpec m) => outerPlan == Axis.X ? m.AlongY : m.AlongX;

        var b1 = Dir(First(bottom));
        var b2 = Dir(Second(bottom));
        var t1 = top is null ? b1 : Dir(First(top));
        var t2 = top is null ? b2 : Dir(Second(top));

        var pickedOnly = coverPolicy == "pickedOnly";
        var picked     = pickedOnly ? target.Values.First().Id : ElementId.InvalidElementId;

        return new FootingRebarRequest(
            CoverTypeId:        picked,
            UseElementCover:    !pickedOnly,
            UpdateElementCover: false, // covers are written face by face before this call when the user chose updateToMatch
            MeshMode:           top is null ? MeshMode.BottomOnly : MeshMode.BottomAndTop,
            InvertPreview:      invert,
            BottomDir1: b1, BottomDir2: b2, TopDir1: t1, TopDir2: t2,
            SpacingUnit:        UnitTypeId.Millimeters,
            BottomLayerEnabled: false, BottomLayerParameter: null, BottomLayerValue: string.Empty,
            TopLayerEnabled:    false, TopLayerParameter: null,    TopLayerValue: string.Empty);
    }

    private static void Tag(Document doc, IEnumerable<Rebar> rebars, string parameterName, string value)
    {
        foreach (var rebar in rebars)
            if (NamingParameters.Find(doc, rebar, parameterName) is { IsReadOnly: false } parameter)
                ParameterValueWriter.TrySetFromText(doc, parameter, value);
    }

    // ---- cover target ------------------------------------------------------------------------------

    /// <summary>The cover each face should have: the explicit coverType, else the footing rule from the cover profile, else none (the footing's own cover is used).</summary>
    private static Dictionary<string, RebarCoverType> ResolveTargetCover(
        JObject args, Dictionary<string, RebarCoverType> covers, out string source, out string problem)
    {
        problem = null;
        source  = null;

        var explicitName = (string)args["coverType"];
        if (!string.IsNullOrWhiteSpace(explicitName))
        {
            if (!covers.TryGetValue(explicitName, out var type))
            {
                problem = $"The cover type '{explicitName}' does not exist in the project. Ask the user which one to use.";
                return null;
            }

            source = "coverType argument";
            return CoverFacesUsed.ToDictionary(f => f.Face, _ => type);
        }

        var rule = CoverMapStore.LoadOrNew(null, out var profile).Rules.FirstOrDefault(r => r.Category == "OST_StructuralFoundation");
        if (rule is null) return null;

        var resolved = new Dictionary<string, RebarCoverType>();
        foreach (var (face, _) in CoverFacesUsed)
        {
            var cover = rule.Faces.TryGetValue(face, out var specific) ? specific : rule.Faces.TryGetValue(CoverFaces.All, out var general) ? general : null;
            if (cover is null) continue;

            if (!covers.TryGetValue(cover.Name, out var type))
            {
                problem = $"The cover rule for footings ('{profile}' profile) names '{cover.Name}', which does not exist in the project. Create it, change the rule (frata_cover_update_config) or pass coverType.";
                return null;
            }

            resolved[face] = type;
        }

        source = $"cover rule for footings ({profile} profile)";
        return resolved.Count == 0 ? null : resolved;
    }

    private static string CoverQuestion(bool hasTarget) => hasTarget
        ? "The cover on some footings is not the cover it should have. Before creating bars, ask the user: update the footings' cover to match, keep the footings' current cover, or use the target cover for the bars only?"
        : "Some footings have no cover set and no target cover was given, so the bars would silently use a default. Ask the user which cover type to use (coverType), or save a cover rule for footings.";

    // ---- footings ----------------------------------------------------------------------------------

    private static bool HasSelector(JObject args) => !string.IsNullOrWhiteSpace((string)args["match"]) || (args["ids"] as JArray)?.Count > 0;

    /// <summary>
    /// Isolated footings (structural foundation family instances) selected by ids, or whose Mark, Type Mark, type name or family name equals 'match'
    /// (case-insensitive). 'matchBy' limits which of those fields are compared.
    /// </summary>
    private static List<Found> FindFootings(Document doc, JObject args)
    {
        var all = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFoundation).WhereElementIsNotElementType()
            .OfType<FamilyInstance>().ToList();

        if ((args["ids"] as JArray)?.Count > 0)
        {
            var wanted = HandlerSupport.ReadIds(args).Select(i => i.GetIdValue()).ToHashSet();
            return all.Where(f => wanted.Contains(f.Id.GetIdValue())).Select(f => new Found(f, ["id"])).ToList();
        }

        var match = ((string)args["match"] ?? throw new ArgumentException("Give 'match' (a Mark, Type Mark, type name or family name such as \"Z-2\") or 'ids'.")).Trim();
        var by    = HandlerSupport.ReadStrings(args, "matchBy");
        bool Use(string field) => by.Count == 0 || by.Contains(field, StringComparer.OrdinalIgnoreCase);
        bool Same(string value) => value is not null && string.Equals(value.Trim(), match, StringComparison.OrdinalIgnoreCase);

        var result = new List<Found>();
        foreach (var footing in all)
        {
            var fields = new List<string>();
            if (Use("mark")       && Same(Mark(footing)))                       fields.Add("mark");
            if (Use("typeMark")   && Same(TypeMark(doc, footing)))              fields.Add("typeMark");
            if (Use("typeName")   && Same(footing.Name))                        fields.Add("typeName");
            if (Use("familyName") && Same(footing.Symbol?.FamilyName))          fields.Add("familyName");

            if (fields.Count > 0) result.Add(new Found(footing, fields));
        }

        return result;
    }

    private static object Describe(Document doc, Found found)
    {
        var footing   = found.Footing;
        var transform = footing.GetTransform();
        var (size, _) = Size(footing);

        return new
        {
            id = footing.Id.GetIdValue(), mark = Mark(footing), typeMark = TypeMark(doc, footing), type = footing.Name, family = footing.Symbol?.FamilyName,
            matchedBy = found.MatchedBy, sizeMm = size, angleDegrees = FootingAxes.AngleDegrees(transform.BasisX.X, transform.BasisX.Y),
            existingRebar = RebarHostData.GetRebarHostData(footing)?.GetRebarsInHost().Count ?? 0,
            level = FrataLibrary.Revit.GetElements.ElementDataReader.GetLevelName(doc, footing),
        };
    }

    private static string Mark(Element e) => e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();

    private static string TypeMark(Document doc, Element e) =>
        doc.GetElement(e.GetTypeId())?.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)?.AsString();

    /// <summary>Footing extents in its own axes (mm): length along local X, along local Y, and depth, from its largest solid.</summary>
    private static (object Size, bool Ok) Size(FamilyInstance footing)
    {
        var solid = footing.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine })
            .SelectMany(g => g is GeometryInstance gi ? gi.GetInstanceGeometry().OfType<Solid>() : g is Solid s ? [s] : Enumerable.Empty<Solid>())
            .Where(s => s.Volume > 0).OrderByDescending(s => s.Volume).FirstOrDefault();
        if (solid is null) return (null, false);

        var inverse = footing.GetTransform().Inverse;
        var points  = solid.Faces.Cast<Face>().SelectMany(f => f.Triangulate().Vertices).Select(v => inverse.OfPoint(v)).ToList();
        if (points.Count == 0) return (null, false);

        double Mm(double feet) => Math.Round(UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters), 0);

        return (new { alongLocalX = Mm(points.Max(p => p.X) - points.Min(p => p.X)), alongLocalY = Mm(points.Max(p => p.Y) - points.Min(p => p.Y)), depth = Mm(points.Max(p => p.Z) - points.Min(p => p.Z)) }, true);
    }

    // ---- parsing and lookup ------------------------------------------------------------------------

    private static MeshSpec ParseMesh(JObject mesh, string layer)
    {
        if (mesh is null) return null;

        DirSpec Read(string key)
        {
            var d = mesh[key] as JObject ?? throw new ArgumentException($"'{layer}.{key}' is required: both directions of a mesh must be given.");
            var spacing = (double?)d["spacingMm"] ?? throw new ArgumentException($"'{layer}.{key}.spacingMm' is required (spacing in millimetres, e.g. 175).");
            if (spacing <= 0) throw new ArgumentException($"'{layer}.{key}.spacingMm' must be greater than zero.");

            var barType = (string)d["barType"];
            var diameter = (double?)d["diameterMm"];
            if (string.IsNullOrWhiteSpace(barType) && diameter is null)
                throw new ArgumentException($"'{layer}.{key}' needs a 'barType' (as written on the drawing, e.g. Ø1\") or a 'diameterMm'.");

            return new DirSpec(barType, spacing, (string)d["hookType"], diameter);
        }

        return new MeshSpec(Read("runsAlongX"), Read("runsAlongY"));
    }

    private static object Show(MeshSpec m) => new
    {
        runsAlongX = new { m.AlongX.BarType, m.AlongX.DiameterMm, m.AlongX.SpacingMm, m.AlongX.HookType },
        runsAlongY = new { m.AlongY.BarType, m.AlongY.DiameterMm, m.AlongY.SpacingMm, m.AlongY.HookType },
    };

    private static object Decision(bool dryRun, string kind, string question, object details) => new
    {
        dryRun, applied = false, decisionRequired = true, kind, question, details,
    };

    private static Dictionary<string, RebarBarType> BarTypes(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(RebarBarType)).Cast<RebarBarType>()
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, RebarCoverType> CoverTypes(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(RebarCoverType)).Cast<RebarCoverType>()
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static double DiameterMm(RebarBarType type)
    {
        var diameter = type.get_Parameter(BuiltInParameter.REBAR_BAR_DIAMETER)?.AsDouble() ?? type.BarModelDiameter;
        return Math.Round(UnitUtils.ConvertFromInternalUnits(diameter, UnitTypeId.Millimeters), 2);
    }
}
