using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.General;
using FrataLibrary.Revit;
using FrataLibrary.Revit.Families;
using FrataLibrary.Revit.GetElements;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.Views;
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// Naming for the BimSyntax rules. getRules / getContext / validate / audit are read-only: the model proposes names from the
/// data they return and the user's BimSyntax profile judges them. Only <see cref="Apply"/> renames, and it re-validates first.
/// </summary>
public static class NamingHandlers
{
    /// <summary>Upper bound for one apply call, so a mistaken request cannot rename the whole model at once.</summary>
    public const int MaxApplyBatch = 500;

    private static string ScopeOf(JObject args)
    {
        var scope = (string)args["scope"] ?? NamingTargets.TypesScope;
        NamingTargets.RequireScope(scope);
        return scope;
    }

    /// <summary>BuiltInCategory names for types/families; ViewType names (FloorPlan, Section...) for views.</summary>
    private static List<string> FiltersOf(JObject args, string scope) =>
        HandlerSupport.ReadStrings(args, scope == NamingTargets.ViewsScope ? "viewTypes" : "categories");

    private static NamingRuleSet RulesFor(UIApplication app, JObject args, string scope) =>
        NamingProfileStore.Resolve((string)args["profile"], scope, LanguageUtils.GetRevitLanguage(app.Application.Language));

    private static object[] IssuesOf(IEnumerable<NamingIssue> issues) =>
        issues.Select(i => (object)new { code = i.Code, field = i.Field, detail = i.Detail }).ToArray();

    /// <summary>revit.naming.getRules { profile?, scope? } - the BimSyntax profile that applies: fields, separator, pattern and allowed catalog codes.</summary>
    public static object GetRules(UIApplication app, JObject args)
    {
        var scope = ScopeOf(args);
        var rules = RulesFor(app, args, scope);

        return new
        {
            profilesAvailable = NamingProfileStore.ListProfileNames(),
            profile           = rules.Profile.Name,
            scope,
            separator         = rules.Profile.Separator,
            globalNamePattern = rules.Profile.GlobalNamePattern,
            exampleName       = NamingValidator.Compose(rules, new Dictionary<string, string>()),
            fields = rules.Fields.Select(f => new
            {
                label           = f.Label,
                type            = f.IsFree ? "Free" : "Catalog",
                required        = f.IsRequired,
                defaultValue    = f.DefaultValue,
                separatorBefore = rules.SeparatorBefore(f),
                allowedCharacters   = f.IsFree ? f.AllowedCharacters : null,
                forbiddenCharacters = f.IsFree ? f.ForbiddenCharacters : null,
                maxLength           = f.MaxLength,
                catalog = f.IsFree ? null : new
                {
                    name  = f.CatalogGroup,
                    found = rules.FindCatalog(f.CatalogGroup) is not null,
                    codes = rules.FindCatalog(f.CatalogGroup)?.Items
                        .Where(i => i.IsActive).Select(i => new { code = i.Code, description = i.Description }).ToList(),
                },
            }).ToList(),
        };
    }

    /// <summary>
    /// revit.naming.getContext { scope, categories?, include?, limit?, offset? } - what the model needs to propose names:
    /// current name, family, usage count and the descriptive parameters BimSyntax uses for the category (size, material, comments...).
    /// </summary>
    public static object GetContext(UIApplication app, JObject args)
    {
        var doc     = HandlerSupport.RequireUiDoc(app).Document;
        var scope   = ScopeOf(args);
        var include = HandlerSupport.ReadStrings(args, "include");
        var limit   = HandlerSupport.ReadLimit(args);
        var offset  = Math.Max(0, (int?)args["offset"] ?? 0);

        var all  = NamingTargets.Collect(doc, scope, FiltersOf(args, scope))
            .OrderBy(t => t.Category).ThenBy(t => t.FamilyName).ThenBy(t => t.Name).ToList();
        var page = all.Skip(offset).Take(limit).ToList();

        var usage      = scope == NamingTargets.TypesScope ? CountInstances(doc, page) : null;
        var placements = scope == NamingTargets.ViewsScope ? SheetPlacements.Build(doc) : null;

        return new
        {
            scope,
            total     = all.Count,
            offset,
            returned  = page.Count,
            truncated = offset + page.Count < all.Count,
            elements  = page.Select(t =>
            {
                var chosen = ChosenParameters(doc, t, include);
                return new
                {
                    id            = t.Id,
                    kind          = t.Kind,
                    category      = t.Category,
                    family        = t.FamilyName,
                    name          = t.Name,
                    instanceCount = usage is not null && usage.TryGetValue(t.Id, out var n) ? n : (int?)null,
                    typeCount     = t.Element is Family f ? f.GetFamilySymbolIds().Count : (int?)null,
                    parameters    = chosen.Values,
                    measures      = chosen.Measures,
                    view          = placements is null ? null : ViewInfo(t, placements),
                };
            }).ToList(),
        };
    }

    /// <summary>revit.naming.validate { scope, profile?, items: [{id, fields?: {label: value}, name?: string}] } - checks proposed names against the profile. Read-only.</summary>
    public static object Validate(UIApplication app, JObject args)
    {
        var doc     = HandlerSupport.RequireUiDoc(app).Document;
        var scope   = ScopeOf(args);
        var rules   = RulesFor(app, args, scope);
        var results    = Evaluate(doc, rules, scope, ParseItems(args));
        var placements = scope == NamingTargets.ViewsScope ? SheetPlacements.Build(doc) : null;

        return new
        {
            profile = rules.Profile.Name,
            scope,
            summary = Summarize(results),
            results = results.Select(r => new
            {
                id           = r.Item.Id,
                kind         = r.Target?.Kind,
                category     = r.Target?.Category,
                family       = r.Target?.FamilyName,
                currentName  = r.Target?.Name,
                proposedName = r.Name,
                changed      = r.Changed,
                status       = r.Status,
                issues       = IssuesOf(r.Issues),
                view         = placements is null || r.Target is null ? null : ViewInfo(r.Target, placements),
            }).ToList(),
        };
    }

    /// <summary>
    /// revit.naming.apply { scope, profile?, items: [...], dryRun?: bool (default true) } - renames types or families.
    /// Re-validates every item itself and only renames those that come out Ok and actually change; everything else is skipped with its reasons.
    /// One transaction per call. dryRun=true (default) reports exactly what would be renamed without touching the model.
    /// </summary>
    public static object Apply(UIApplication app, JObject args)
    {
        var doc    = HandlerSupport.RequireUiDoc(app).Document;
        var scope  = ScopeOf(args);
        var rules  = RulesFor(app, args, scope);
        var dryRun = (bool?)args["dryRun"] ?? true;
        var items  = ParseItems(args);

        if (items.Count > MaxApplyBatch)
            throw new ArgumentException($"Too many items ({items.Count}). Apply at most {MaxApplyBatch} renames per call; split the batch.");

        var results  = Evaluate(doc, rules, scope, items);
        var eligible = results.Where(r => r.Status == "Ok" && r.Changed).ToList();
        var skipped  = results.Except(eligible).ToList();

        var outcomes = new Dictionary<long, (bool Succeeded, string Error)>();
        var sheetPlan = new Dictionary<long, string>(); // view id -> what happens to its title on the sheet

        if (scope == NamingTargets.ViewsScope)
        {
            var placements = SheetPlacements.Build(doc);
            var mode       = (string)args["sheetTitleMode"];
            if (mode is not (null or "keepCurrentName" or "followNewName"))
                throw new ArgumentException("'sheetTitleMode' must be 'keepCurrentName' or 'followNewName'.");
            if (items.Any(i => i.SheetTitle is not (null or "keepCurrentName" or "followNewName")))
                throw new ArgumentException("Item 'sheetTitle' must be 'keepCurrentName' or 'followNewName'.");

            // Views whose sheet text would change: placed on a sheet and "Title on Sheet" is empty, so the viewport shows the view name.
            var exposed = eligible.Where(r => placements.ContainsKey(r.Item.Id) && string.IsNullOrWhiteSpace(SheetPlacements.TitleOnSheet((View)r.Target.Element))).ToList();

            foreach (var r in eligible)
                sheetPlan[r.Item.Id] = !placements.ContainsKey(r.Item.Id) ? "notOnSheet"
                    : !exposed.Contains(r) ? "alreadyHasTitleOnSheet"
                    : (r.Item.SheetTitle ?? mode) ?? "undecided";

            if (sheetPlan.Values.Any(v => v == "undecided"))
                return DecisionRequired(dryRun, rules, scope, items.Count, eligible, exposed, placements, sheetPlan);

            if (!dryRun && eligible.Count > 0)
                RenameViews(doc, eligible, sheetPlan, outcomes);
        }
        else if (!dryRun && eligible.Count > 0)
        {
            if (scope == NamingTargets.TypesScope)
            {
                foreach (var o in ElementNameRenameService.RenameElements(
                             doc, eligible.Select(r => new ElementRenameRequest(r.Item.Id, r.Name)), "MCP - Rename types"))
                    outcomes[o.ElementId] = (o.Succeeded, o.ErrorMessage);
            }
            else
            {
                foreach (var o in FamilyRenameService.RenameFamilies(
                             doc, eligible.Select(r => new FamilyRenameRequest(r.Item.Id, r.Name)), "MCP - Rename families"))
                    outcomes[o.ElementId] = (o.Succeeded, o.ErrorMessage);
            }
        }

        return new
        {
            dryRun,
            applied = !dryRun,
            profile = rules.Profile.Name,
            scope,
            summary = new
            {
                requested = items.Count,
                eligible  = eligible.Count,
                renamed   = outcomes.Count(o => o.Value.Succeeded),
                failed    = outcomes.Count(o => !o.Value.Succeeded),
                skipped   = skipped.Count,
            },
            renames = eligible.Select(r => new
            {
                id      = r.Item.Id,
                from    = r.Target.Name,
                to      = r.Name,
                renamed = outcomes.TryGetValue(r.Item.Id, out var o) ? o.Succeeded : (bool?)null,
                error   = outcomes.TryGetValue(r.Item.Id, out var e) && !e.Succeeded ? e.Error : null,
                sheetTitle = sheetPlan.TryGetValue(r.Item.Id, out var plan) ? plan : null,
            }).ToList(),
            skippedItems = skipped.Select(r => new
            {
                id       = r.Item.Id,
                current  = r.Target?.Name,
                proposed = r.Name,
                reason   = !r.Changed && r.Status == "Ok" ? "unchanged" : r.Status,
                issues   = IssuesOf(r.Issues),
            }).ToList(),
        };
    }

    /// <summary>revit.naming.audit { scope, categories?, profile?, onlyNonCompliant?, limit?, offset? } - checks CURRENT names against the profile and ranks the most common problems.</summary>
    public static object Audit(UIApplication app, JObject args)
    {
        var doc    = HandlerSupport.RequireUiDoc(app).Document;
        var scope  = ScopeOf(args);
        var rules  = RulesFor(app, args, scope);
        var limit  = HandlerSupport.ReadLimit(args);
        var offset = Math.Max(0, (int?)args["offset"] ?? 0);
        var only   = (bool?)args["onlyNonCompliant"] ?? true;

        var checkedItems = NamingTargets.Collect(doc, scope, FiltersOf(args, scope))
            .OrderBy(t => t.Category).ThenBy(t => t.FamilyName).ThenBy(t => t.Name)
            .Select(t =>
            {
                var issues = NamingValidator.CheckName(rules, t.Name);
                return (Target: t, Issues: issues, Status: NamingValidator.StatusOf(rules, t.Name, issues));
            })
            .ToList();

        var listed = checkedItems.Where(c => !only || c.Status != "Ok").ToList();

        return new
        {
            profile = rules.Profile.Name,
            scope,
            summary = new
            {
                total    = checkedItems.Count,
                ok       = checkedItems.Count(c => c.Status == "Ok"),
                warnings = checkedItems.Count(c => c.Status == "Warning"),
                errors   = checkedItems.Count(c => c.Status == "Error"),
            },
            commonProblems = checkedItems.SelectMany(c => c.Issues)
                .GroupBy(i => i.Code + (string.IsNullOrEmpty(i.Field) ? string.Empty : ":" + i.Field))
                .OrderByDescending(g => g.Count()).Take(10)
                .Select(g => new { problem = g.Key, count = g.Count() }).ToList(),
            offset,
            truncated = offset + limit < listed.Count,
            items = listed.Skip(offset).Take(limit).Select(c => new
            {
                id = c.Target.Id, kind = c.Target.Kind, category = c.Target.Category, family = c.Target.FamilyName,
                name = c.Target.Name, status = c.Status, issues = IssuesOf(c.Issues),
            }).ToList(),
        };
    }

    // ---- evaluation shared by validate and apply ----------------------------------------------

    private sealed class Item
    {
        public long Id { get; init; }
        public Dictionary<string, string> Fields { get; init; }
        public string Name { get; init; }

        /// <summary>Per-view override of the sheet-title decision: "keepCurrentName" | "followNewName".</summary>
        public string SheetTitle { get; init; }
    }

    private sealed class Evaluation
    {
        public Item Item { get; init; }
        public NamingTarget Target { get; init; }
        public string Name { get; init; }
        public List<NamingIssue> Issues { get; init; }
        public string Status { get; set; }
        public bool Changed => Target is not null && !string.Equals(Target.Name, Name, StringComparison.Ordinal);
    }

    private static object Summarize(IReadOnlyCollection<Evaluation> results) => new
    {
        total     = results.Count,
        ok        = results.Count(r => r.Status == "Ok"),
        warnings  = results.Count(r => r.Status == "Warning"),
        errors    = results.Count(r => r.Status == "Error"),
        unchanged = results.Count(r => !r.Changed),
    };

    private static List<Item> ParseItems(JObject args)
    {
        var items = (args["items"] as JArray)?.Select(ParseItem).ToList() ?? [];
        if (items.Count == 0)
            throw new ArgumentException("'items' must contain at least one { id, fields | name }.");
        return items;
    }

    private static Item ParseItem(JToken token) => new()
    {
        Id     = (long?)token["id"] ?? throw new ArgumentException("Every item needs an 'id'."),
        Name   = (string)token["name"],
        SheetTitle = (string)token["sheetTitle"],
        Fields = (token["fields"] as JObject)?.Properties()
                     .ToDictionary(p => p.Name, p => (string)p.Value, StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>Composes each proposed name, checks it against the rules, then against the names already in the model and in the batch.</summary>
    private static List<Evaluation> Evaluate(Document doc, NamingRuleSet rules, string scope, IReadOnlyList<Item> items)
    {
        var evaluations = items.Select(item =>
        {
            var target = NamingTargets.Describe(doc.GetElement(FrataLibrary.Revit.General.ElementIdExtensions.ToElementId(item.Id)));
            var (name, issues) = Propose(rules, item);

            if (target is null)
                issues.Add(new NamingIssue("unsupportedElement", string.Empty, "Not a type or family element."));

            return new Evaluation { Item = item, Target = target, Name = name, Issues = issues };
        }).ToList();

        // Names already taken inside each uniqueness domain (Revit requires unique type names per family, unique family names per document).
        var targets  = evaluations.Select(e => e.Target).Where(t => t is not null).ToList();
        var existing = NamingTargets.Collect(doc, scope, NamingTargets.FilterNamesOf(scope, targets))
            .GroupBy(t => t.UniquenessDomain)
            .ToDictionary(g => g.Key, g => g.ToList());

        var duplicated = evaluations
            .Where(e => e.Target is not null && !string.IsNullOrWhiteSpace(e.Name))
            .GroupBy(e => e.Target.UniquenessDomain + "|" + e.Name.Trim().ToLowerInvariant())
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(e => e.Item.Id))
            .ToHashSet();

        foreach (var e in evaluations)
        {
            if (e.Target is not null && !string.IsNullOrWhiteSpace(e.Name))
            {
                if (existing.TryGetValue(e.Target.UniquenessDomain, out var sameDomain)
                    && sameDomain.Any(o => o.Id != e.Target.Id && string.Equals(o.Name, e.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                    e.Issues.Add(new NamingIssue("nameExists", string.Empty,
                        $"Another element already uses the name '{e.Name}' (names must be unique per {e.Target.UniquenessScopeLabel})."));

                if (duplicated.Contains(e.Item.Id))
                    e.Issues.Add(new NamingIssue("duplicateTarget", string.Empty, $"Two proposals in this batch target the same name '{e.Name}'."));
            }

            e.Status = e.Target is null ? "Error" : NamingValidator.StatusOf(rules, e.Name, e.Issues);
        }

        return evaluations;
    }

    private static (string Name, List<NamingIssue> Issues) Propose(NamingRuleSet rules, Item item)
    {
        if (item.Name is null && item.Fields is null)
            return (string.Empty, [new NamingIssue("noProposal", string.Empty, "Give either 'fields' or 'name'.")]);

        // fields => build the name like BimSyntax and check every field value; name => check the finished name.
        if (item.Fields is not null && item.Name is null)
        {
            var name   = NamingValidator.Compose(rules, item.Fields);
            var issues = NamingValidator.CheckFieldValues(rules, item.Fields);
            issues.AddRange(NamingValidator.CheckNameShape(rules, name).Where(i => i.Code != "emptyName" || issues.Count == 0));
            return (name, issues);
        }

        return (item.Name, NamingValidator.CheckName(rules, item.Name));
    }

    // ---- views and sheets --------------------------------------------------------------------------

    /// <summary>Nothing is written: the caller must ask the user whether sheets keep the old view name, then call again with the answer.</summary>
    private static object DecisionRequired(
        bool dryRun, NamingRuleSet rules, string scope, int requested,
        IReadOnlyCollection<Evaluation> eligible, IReadOnlyCollection<Evaluation> exposed,
        Dictionary<long, List<SheetRef>> placements, Dictionary<long, string> sheetPlan) => new
    {
        dryRun,
        applied          = false,
        decisionRequired = true,
        profile          = rules.Profile.Name,
        scope,
        question =
            "These views are placed on sheets and currently show their view name as the title. Renaming them changes the text on the sheets. " +
            "Ask the user, for these views: keep the current name on the sheet (it is first copied into 'Title on Sheet', then the view is renamed with the standard), " +
            "or let the sheet follow the new name?",
        options = new[]
        {
            new { value = "keepCurrentName", meaning = "Copy the current view name into 'Title on Sheet' first, then rename. The sheet keeps showing the old name." },
            new { value = "followNewName",   meaning = "Just rename. The sheet will show the new name." },
        },
        howToAnswer   = "Call again with 'sheetTitleMode' for all of them, and/or 'sheetTitle' on individual items to override.",
        viewsOnSheets = exposed.Select(r => new
        {
            id           = r.Item.Id,
            currentName  = r.Target.Name,
            proposedName = r.Name,
            sheets       = placements[r.Item.Id].Select(s => new { number = s.Number, name = s.Name }).ToList(),
            decision     = sheetPlan[r.Item.Id] == "undecided" ? null : sheetPlan[r.Item.Id],
        }).ToList(),
        summary = new { requested, eligible = eligible.Count, needDecision = sheetPlan.Values.Count(v => v == "undecided") },
    };

    /// <summary>
    /// Renames views in one undo step. Views set to keepCurrentName first get their current name copied into 'Title on Sheet';
    /// if that copy is impossible the view is not renamed, and if the rename itself fails the copied title is cleared again.
    /// </summary>
    private static void RenameViews(
        Document doc, IReadOnlyList<Evaluation> eligible, IReadOnlyDictionary<long, string> sheetPlan,
        Dictionary<long, (bool Succeeded, string Error)> outcomes)
    {
        var keep       = eligible.Where(r => sheetPlan[r.Item.Id] == "keepCurrentName").ToList();
        var copyFailed = new HashSet<long>();

        using var group = new TransactionGroup(doc, "MCP - Rename views");
        group.Start();

        try
        {
            if (keep.Count > 0)
            {
                using var copy = new Transaction(doc, "MCP - Keep current names on sheets");
                copy.Start();
                foreach (var r in keep)
                {
                    if (SheetPlacements.TrySetTitle((View)r.Target.Element, r.Target.Name)) continue;

                    copyFailed.Add(r.Item.Id);
                    outcomes[r.Item.Id] = (false, "Could not copy the current name into 'Title on Sheet' (parameter missing or read-only), so the view was not renamed.");
                }
                copy.Commit();
            }

            var requests = eligible.Where(r => !copyFailed.Contains(r.Item.Id))
                .Select(r => new ViewRenameRequest(r.Item.Id, r.Name)).ToList();

            foreach (var o in ViewRenameService.RenameViews(doc, requests, "MCP - Rename views"))
                outcomes[o.ElementId] = (o.Succeeded, o.ErrorMessage);

            var notRenamed = keep.Where(r => !copyFailed.Contains(r.Item.Id) && !outcomes[r.Item.Id].Succeeded).ToList();
            if (notRenamed.Count > 0)
            {
                using var restore = new Transaction(doc, "MCP - Restore sheet titles");
                restore.Start();
                foreach (var r in notRenamed)
                    SheetPlacements.TrySetTitle((View)r.Target.Element, string.Empty);
                restore.Commit();
            }

            group.Assimilate();
        }
        catch
        {
            group.RollBack();
            throw;
        }
    }

    private static object ViewInfo(NamingTarget target, Dictionary<long, List<SheetRef>> placements)
    {
        var view = (View)target.Element;
        placements.TryGetValue(target.Id, out var sheets);

        return new
        {
            viewType     = view.ViewType.ToString(),
            level        = view.GenLevel?.Name,
            scale        = SafeScale(view),
            titleOnSheet = SheetPlacements.TitleOnSheet(view),
            sheets       = (sheets ?? []).Select(s => new { number = s.Number, name = s.Name }).ToList(),
        };
    }

    private static int? SafeScale(View view)
    {
        try { return view.Scale; }
        catch { return null; } // some view kinds (e.g. certain 3D views) have no scale
    }

    // ---- context helpers -------------------------------------------------------------------------

    private static Dictionary<long, int> CountInstances(Document doc, IReadOnlyCollection<NamingTarget> page)
    {
        var wanted = new HashSet<long>(page.Select(t => t.Id));
        var counts = new Dictionary<long, int>();

        foreach (var categoryName in NamingTargets.CategoryNamesOf(page))
        {
            if (!Enum.TryParse(categoryName, out BuiltInCategory category)) continue;

            foreach (var instance in new FilteredElementCollector(doc).OfCategory(category).WhereElementIsNotElementType())
            {
                var typeId = instance.GetTypeId().GetIdValue();
                if (wanted.Contains(typeId))
                    counts[typeId] = counts.TryGetValue(typeId, out var n) ? n + 1 : 1;
            }
        }

        return counts;
    }

    /// <summary>
    /// The values of exactly the parameters the user chose (BuiltInParameter name or display name) - nothing is assumed.
    /// Display strings as Revit shows them, plus a plain number for lengths/areas/volumes/angles.
    /// </summary>
    private static (Dictionary<string, string> Values, Dictionary<string, object> Measures) ChosenParameters(
        Document doc, NamingTarget target, IReadOnlyList<string> include)
    {
        var values   = new Dictionary<string, string>();
        var measures = new Dictionary<string, object>();

        foreach (var name in include)
        {
            var parameter = NamingParameters.Find(doc, target.Element, name);
            if (parameter is null) { values[name] = null; continue; } // asked for but absent on this element

            var text = NamingParameters.Display(doc, parameter);
            values[name] = string.IsNullOrWhiteSpace(text) ? null : text;

            if (NamingParameters.Read(parameter) is { } measure)
                measures[name] = new { value = measure.Value, unit = measure.Unit };
        }

        return (values, measures);
    }

    /// <summary>
    /// revit.naming.listParameters { scope, categories?, viewTypes?, limit? } - the parameters the targets actually have, so the user can say which ones
    /// should drive the names. Measurements (length, area, volume, angle) come first; the ones BimSyntax usually suggests for the category are flagged.
    /// Includes type parameters (e.g. a door type's Width and Height). Read-only.
    /// </summary>
    public static object ListParameters(UIApplication app, JObject args)
    {
        var doc   = HandlerSupport.RequireUiDoc(app).Document;
        var scope = ScopeOf(args);
        var limit = HandlerSupport.ReadLimit(args);

        var targets = NamingTargets.Collect(doc, scope, FiltersOf(args, scope));
        if (targets.Count == 0)
            throw new InvalidOperationException("Nothing found for that scope and filter.");

        const int sampleSize = 400; // enough to reflect the whole set without walking a huge model
        var examined = targets.Take(sampleSize).ToList();

        var suggested = new HashSet<string>(
            NamingTargets.FilterNamesOf(scope, examined)
                .SelectMany(c => NamingProfileStore.ContextParameterNames(scope == NamingTargets.ViewsScope ? "OST_Views" : c)),
            StringComparer.OrdinalIgnoreCase);

        var seen = new Dictionary<string, ParameterSummary>(StringComparer.OrdinalIgnoreCase);

        foreach (var target in examined)
        foreach (Parameter parameter in target.Element.Parameters)
        {
            var name = parameter.Definition?.Name;
            if (string.IsNullOrWhiteSpace(name)) continue;

            if (!seen.TryGetValue(name, out var summary))
                seen[name] = summary = new ParameterSummary
                {
                    Name          = name,
                    BuiltIn       = NamingParameters.BuiltInName(parameter),
                    DataType      = NamingParameters.DataTypeLabel(parameter),
                    IsMeasurement = NamingParameters.IsMeasurement(parameter),
                    ReadOnly      = parameter.IsReadOnly,
                    Shared        = parameter.IsShared,
                };

            if (!parameter.HasValue) continue;

            var text = NamingParameters.Display(doc, parameter);
            if (string.IsNullOrWhiteSpace(text)) continue;

            summary.Filled++;
            if (summary.Samples.Count < 4 && !summary.Samples.Contains(text))
                summary.Samples.Add(text);
        }

        var rows = seen.Values
            .Where(s => s.Filled > 0)
            .OrderByDescending(s => s.IsMeasurement)
            .ThenByDescending(s => s.BuiltIn is not null && suggested.Contains(s.BuiltIn))
            .ThenByDescending(s => s.Filled)
            .ThenBy(s => s.Name)
            .Select(s => new
            {
                name                = s.Name,
                builtIn             = s.BuiltIn,
                dataType            = s.DataType,
                isMeasurement       = s.IsMeasurement,
                suggestedByBimSyntax = s.BuiltIn is not null && suggested.Contains(s.BuiltIn),
                filledIn            = s.Filled,
                of                  = examined.Count,
                readOnly            = s.ReadOnly,
                shared              = s.Shared,
                samples             = s.Samples,
            }).ToList();

        return new
        {
            scope,
            elementsExamined = examined.Count,
            elementsTotal    = targets.Count,
            note             = "Show the user the measurement parameters (and the ones BimSyntax suggests) and ask which to use; do not choose for them. " +
                               "Pass the chosen names, or their builtIn names, as 'include' to revit_naming_get_context.",
            measurements = rows.Where(r => r.isMeasurement).Take(limit).ToList(),
            others       = rows.Where(r => !r.isMeasurement).Take(limit).ToList(),
        };
    }

    private sealed class ParameterSummary
    {
        public string Name { get; init; }
        public string BuiltIn { get; init; }
        public string DataType { get; init; }
        public bool IsMeasurement { get; init; }
        public bool ReadOnly { get; init; }
        public bool Shared { get; init; }
        public int Filled { get; set; }
        public List<string> Samples { get; } = [];
    }
}
