using Autodesk.Revit.UI;
using FrataLibrary.General;
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>
/// Reads and edits the user's BimSyntax configuration files (%APPDATA%\FrataTools\BimSyntax\profiles). This changes naming rules,
/// not the Revit model. Only local profiles are written; company/project profiles are shared and are never touched.
/// </summary>
public static class NamingConfigHandlers
{
    private static string Language(UIApplication app) => LanguageUtils.GetRevitLanguage(app.Application.Language);

    /// <summary>revit.naming.getConfig { profile? } - everything editable: fields per scope, separator, pattern, and ALL catalogs (also the ones no field uses yet).</summary>
    public static object GetConfig(UIApplication app, JObject args)
    {
        var rules   = NamingProfileStore.Resolve((string)args["profile"], NamingTargets.TypesScope, Language(app));
        var profile = rules.Profile;

        var usage = profile.GeneralRule.Select(f => (Scope: "general", Field: f))
            .Concat(profile.ScopeOverrides.SelectMany(p => p.Value.Select(f => (Scope: p.Key, Field: f))))
            .Where(x => !x.Field.IsFree)
            .ToLookup(x => x.Field.CatalogGroup, x => $"{x.Scope}/{x.Field.Label}", StringComparer.OrdinalIgnoreCase);

        return new
        {
            profilesAvailable = NamingProfileStore.ListProfileNames(),
            profile           = profile.Name,
            file              = NamingProfileStore.ProfilePath(profile.Name),
            editable          = NamingProfileStore.ProfileExists(profile.Name),
            separator         = profile.Separator,
            globalNamePattern = profile.GlobalNamePattern,
            catalogsSource    = profile.CatalogGroups.Count > 0 ? "profile" : "defaults (copied into the profile on the first catalog edit)",
            general           = profile.GeneralRule.Select(FieldInfo).ToList(),
            scopeOverrides    = profile.ScopeOverrides.ToDictionary(p => p.Key, p => p.Value.Select(FieldInfo).ToList()),
            knownScopes       = NamingConfigEditor.KnownScopes,
            catalogs = rules.Catalogs.Select(g => new
            {
                name   = g.Name,
                usedBy = usage[g.Name].ToList(),
                items  = g.Items.Select(i => new { code = i.Code, description = i.Description, isActive = i.IsActive }).ToList(),
            }).ToList(),
        };
    }

    /// <summary>
    /// revit.naming.updateConfig { profile?, saveAs?, changes: [{op, ...}], dryRun?: bool (default true) }.
    /// Applies the changes to a copy, validates the result, and (dryRun=false, no errors) saves it after backing up the original.
    /// </summary>
    public static object UpdateConfig(UIApplication app, JObject args)
    {
        var dryRun  = (bool?)args["dryRun"] ?? true;
        var changes = (args["changes"] as JArray)?.OfType<JObject>().ToList() ?? [];
        if (changes.Count == 0)
            throw new ArgumentException("'changes' must contain at least one { op, ... }.");

        var language = Language(app);
        var source   = NamingProfileStore.LoadForEdit((string)args["profile"], out var name);
        var saveAs   = (string)args["saveAs"];
        var target   = string.IsNullOrWhiteSpace(saveAs) ? name : saveAs.Trim();

        if (target != name && NamingProfileStore.ProfileExists(target))
            throw new ArgumentException($"A profile named '{target}' already exists; choose another 'saveAs' name or edit it directly.");

        var result  = NamingConfigEditor.Apply(source, changes, p => NamingProfileStore.BestDefaultsFor(p, language));
        var canSave = result.Errors.Count == 0 && result.Changes.Count > 0;

        string backup = null;
        if (!dryRun && canSave)
            backup = NamingProfileStore.Save(result.Profile, target);

        return new
        {
            dryRun,
            applied        = !dryRun && canSave,
            profile        = name,
            savedAs        = target,
            file           = NamingProfileStore.ProfilePath(target),
            backup,
            changes        = result.Changes,
            errors         = result.Errors.Select(i => new { code = i.Code, where = i.Field, detail = i.Detail }).ToList(),
            warnings       = result.Warnings.Select(i => new { code = i.Code, where = i.Field, detail = i.Detail }).ToList(),
            exampleName    = canSave ? NamingValidator.Compose(
                                 new NamingRuleSet(result.Profile, result.Profile.GeneralRule, NamingProfileStore.EffectiveCatalogs(result.Profile, language)),
                                 new Dictionary<string, string>()) : null,
            note           = !dryRun && canSave
                ? "Saved. If the BimSyntax window is open in Revit, close and reopen it to load the change; saving from that window would overwrite this file."
                : result.Errors.Count > 0 ? "Nothing saved: fix the errors first." : null,
        };
    }

    private static object FieldInfo(NamingField f) => new
    {
        label = f.Label, fieldType = f.IsFree ? "Free" : "Catalog", isRequired = f.IsRequired, defaultValue = f.DefaultValue,
        catalogGroup = f.CatalogGroup, allowedCharacters = f.AllowedCharacters, forbiddenCharacters = f.ForbiddenCharacters,
        maxLength = f.MaxLength, separatorBefore = f.SeparatorBefore,
    };
}
