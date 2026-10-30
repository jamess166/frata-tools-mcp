using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FrataLibrary.Revit.Filters;
using FrataLibrary.Revit.General;
using FrataLibrary.Revit.Parameters;
using Manage.Addins.ParameterCatalog.Object; // linked from the ParameterCatalog add-in
using FrataToolsMcpBridge.Catalog;
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// frata-tools-revit / Manage / ParameterCatalog for MCP. A catalog lists parameters (e.g. PR-Bloque) with the only values they may hold.
/// Reading and validating never change the model; fixing wrong values is done with revit_set_parameters from the ids reported here.
/// Editing the catalog changes the user's local ParameterCatalog profile file, not the model.
/// </summary>
public static class CatalogHandlers
{
    private const int IdsPerValue = 200;

    /// <summary>revit.catalog.get { profile? } - the catalogs on disk: every entry with its allowed values, and whether the parameter exists in this project.</summary>
    public static object Get(UIApplication app, JObject args)
    {
        var doc     = HandlerSupport.RequireUiDoc(app).Document;
        var catalog = CatalogStore.Load((string)args["profile"], out var name);
        var infos   = ParameterCollector.GetAllCompatibleParameters(doc, includeReadOnly: true);

        return new
        {
            profilesAvailable = CatalogStore.ListNames(),
            profile           = name,
            file              = CatalogStore.PathOf(name),
            entries           = catalog.Entries.Select(e => new
            {
                parameter       = e.Name,
                shared          = e.SharedParameterGuid is not null,
                isInstance      = e.IsInstance,
                inThisProject   = MatchInfo(infos, e) is not null,
                allowedValues   = e.AllowedValues,
            }).ToList(),
        };
    }

    /// <summary>
    /// revit.catalog.validate { profile?, parameters?, categories?, ids?, includeEmpty?, limit? } - finds elements whose value is not one of the
    /// allowed values, grouped by wrong value with a suggested correction. Without categories/ids it checks every category the parameter is bound to.
    /// </summary>
    public static object Validate(UIApplication app, JObject args)
    {
        var doc          = HandlerSupport.RequireUiDoc(app).Document;
        var catalog      = CatalogStore.Load((string)args["profile"], out var profileName);
        var onlyNames    = HandlerSupport.ReadStrings(args, "parameters");
        var includeEmpty = (bool?)args["includeEmpty"] ?? false;
        var limit        = HandlerSupport.ReadLimit(args);
        var infos        = ParameterCollector.GetAllCompatibleParameters(doc, includeReadOnly: true);
        var explicitIds  = HandlerSupport.ReadIds(args);

        var entries = catalog.Entries
            .Where(e => onlyNames.Count == 0 || onlyNames.Any(n => string.Equals(n, e.Name, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (entries.Count == 0)
            throw new ArgumentException("No catalog entry matches. Check revit_catalog_get for the entries of this profile.");

        var results = new List<object>();
        foreach (var entry in entries)
            results.Add(ValidateEntry(doc, entry, MatchInfo(infos, entry), args, explicitIds, includeEmpty, limit));

        return new { profile = profileName, entries = results };
    }

    /// <summary>
    /// revit.catalog.update { profile?, saveAs?, changes: [{op, parameter, values?}], dryRun? (default true) } - edits the allowed values of a local ParameterCatalog profile.
    /// Validates first, backs up the previous file when saving, never touches company/project profiles.
    /// </summary>
    public static object Update(UIApplication app, JObject args)
    {
        var doc     = HandlerSupport.RequireUiDoc(app).Document;
        var dryRun  = (bool?)args["dryRun"] ?? true;
        var changes = (args["changes"] as JArray)?.OfType<JObject>().ToList() ?? [];
        if (changes.Count == 0)
            throw new ArgumentException("'changes' must contain at least one { op, parameter, ... }.");

        var source = CatalogStore.Load((string)args["profile"], out var name);
        var saveAs = (string)args["saveAs"];
        var target = string.IsNullOrWhiteSpace(saveAs) ? name : saveAs.Trim();

        if (target != name && CatalogStore.Exists(target))
            throw new ArgumentException($"A profile named '{target}' already exists; choose another 'saveAs' name or edit it directly.");

        var infos  = ParameterCollector.GetAllCompatibleParameters(doc, includeReadOnly: false);
        var result = CatalogEditor.Apply(source, changes, parameterName => Resolve(infos, parameterName));

        var canSave = result.Errors.Count == 0 && result.Changes.Count > 0;
        var backup  = !dryRun && canSave ? CatalogStore.Save(result.Catalog, target) : null;

        return new
        {
            dryRun,
            applied  = !dryRun && canSave,
            profile  = name,
            savedAs  = target,
            file     = CatalogStore.PathOf(target),
            backup,
            changes  = result.Changes,
            errors   = result.Errors.Select(i => new { code = i.Code, where = i.Field, detail = i.Detail }).ToList(),
            warnings = result.Warnings.Select(i => new { code = i.Code, where = i.Field, detail = i.Detail }).ToList(),
            note     = !dryRun && canSave
                ? "Saved. If the ParameterCatalog window is open in Revit, close and reopen it; saving from that window would overwrite this file."
                : result.Errors.Count > 0 ? "Nothing saved: fix the errors first." : null,
        };
    }

    // ---- validation of one entry -------------------------------------------------------------------

    private static object ValidateEntry(
        Document doc, CatalogEntry entry, ParameterRvtInfo info, JObject args, List<ElementId> explicitIds, bool includeEmpty, int limit)
    {
        if (entry.AllowedValues.Count == 0)
            return new { parameter = entry.Name, status = "skipped", reason = "The entry has no allowed values, so there is nothing to validate against." };

        var elements = CollectElements(doc, entry, info, args, explicitIds, out var scopeNote);
        if (elements is null)
            return new { parameter = entry.Name, status = "skipped", reason = scopeNote };

        var allowed       = new HashSet<string>(entry.AllowedValues, StringComparer.Ordinal);
        var wrongByValue  = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        var emptyIds      = new List<long>();
        int conforming = 0, notApplicable = 0;

        foreach (var element in elements)
        {
            var parameter = FindFor(doc, element, entry);
            if (parameter is null) { notApplicable++; continue; }

            var value = parameter.AsString() ?? parameter.AsValueString();
            var id    = element.Id.GetIdValue();

            if (string.IsNullOrWhiteSpace(value)) emptyIds.Add(id);
            else if (allowed.Contains(value))     conforming++;
            else
            {
                if (!wrongByValue.TryGetValue(value, out var ids)) wrongByValue[value] = ids = [];
                ids.Add(id);
            }
        }

        var invalidCount = wrongByValue.Values.Sum(v => v.Count);

        return new
        {
            parameter     = entry.Name,
            status        = "checked",
            note          = scopeNote,
            allowedValues = entry.AllowedValues,
            checkedElements = elements.Count - notApplicable,
            conforming,
            invalid       = invalidCount,
            empty         = emptyIds.Count,
            notApplicable,
            wrongValues   = wrongByValue
                .OrderByDescending(p => p.Value.Count)
                .Take(limit)
                .Select(p => new
                {
                    value        = p.Key,
                    count        = p.Value.Count,
                    suggestion   = CatalogMatcher.Suggest(p.Key, entry.AllowedValues) is { } s ? new { value = s.Value, reason = s.Reason } : null,
                    ids          = p.Value.Take(IdsPerValue).ToList(),
                    idsTruncated = p.Value.Count > IdsPerValue,
                }).ToList(),
            emptyIds = includeEmpty ? emptyIds.Take(IdsPerValue).ToList() : null,
            emptyIdsTruncated = includeEmpty && emptyIds.Count > IdsPerValue,
        };
    }

    /// <summary>The elements to check: explicit ids, else the given categories, else every category the parameter is bound to.</summary>
    private static List<Element> CollectElements(
        Document doc, CatalogEntry entry, ParameterRvtInfo info, JObject args, List<ElementId> explicitIds, out string note)
    {
        note = null;

        if (explicitIds.Count > 0)
            return HandlerSupport.ResolveElements(doc, explicitIds);

        var categoryIds = new List<ElementId>();
        var named       = HandlerSupport.ReadStrings(args, "categories");

        if (named.Count > 0)
        {
            categoryIds = named
                .Select(n => Enum.TryParse(n, out BuiltInCategory c) ? c : throw new ArgumentException($"'{n}' is not a BuiltInCategory."))
                .Select(c => doc.Settings.Categories.get_Item(c)?.Id)
                .Where(id => id is not null).ToList();
        }
        else if (info is not null)
        {
            categoryIds = ParameterFilterTools.GetFilterCategoriesFromBinding(doc, info).ToList();
            note        = $"checked the {categoryIds.Count} categories this parameter is bound to";
        }
        else
        {
            note = $"'{entry.Name}' was not found as a project or shared parameter in this document; pass 'categories' or 'ids' to check it anyway.";
            return null;
        }

        var elements = new List<Element>();
        foreach (var categoryId in categoryIds)
        {
            var collector = new FilteredElementCollector(doc).OfCategoryId(categoryId);
            elements.AddRange(entry.IsInstance ? collector.WhereElementIsNotElementType() : collector.WhereElementIsElementType());
        }

        return elements;
    }

    // ---- parameter lookup --------------------------------------------------------------------------

    /// <summary>Same matching as the add-in (shared GUID, else parameter id), plus the display name as a last resort for other documents.</summary>
    private static ParameterRvtInfo MatchInfo(IReadOnlyList<ParameterRvtInfo> infos, CatalogEntry entry) =>
        infos.FirstOrDefault(i => entry.SharedParameterGuid is not null && i.SharedParameterGuid == entry.SharedParameterGuid)
        ?? infos.FirstOrDefault(i => entry.SharedParameterGuid is null && i.ParameterId == entry.ParameterId)
        ?? infos.FirstOrDefault(i => string.Equals(i.Name, entry.Name, StringComparison.OrdinalIgnoreCase));

    private static Parameter FindFor(Document doc, Element element, CatalogEntry entry)
    {
        var found = Lookup(element, entry) ?? NamingParameters.Find(doc, element, entry.Name);
        if (found is null && !entry.IsInstance && doc.GetElement(element.GetTypeId()) is { } type)
            found = Lookup(type, entry);
        return found;
    }

    private static Parameter Lookup(Element element, CatalogEntry entry)
    {
        foreach (Parameter parameter in element.Parameters)
        {
            if (entry.SharedParameterGuid is { } guid ? parameter.IsShared && parameter.GUID == guid : parameter.Id.GetIdValue() == entry.ParameterId)
                return parameter;
        }
        return null;
    }

    private static ParameterRef Resolve(IReadOnlyList<ParameterRvtInfo> infos, string name)
    {
        var info = infos.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        return info is null ? null : new ParameterRef(info.Name, info.ParameterId, info.SharedParameterGuid, info.IsInstance);
    }
}
