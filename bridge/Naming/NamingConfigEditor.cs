using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Naming;

public sealed class ConfigEditResult
{
    public NamingProfile Profile  { get; init; }
    public List<string>  Changes  { get; } = [];
    public List<NamingIssue> Errors   { get; } = [];
    public List<NamingIssue> Warnings { get; } = [];
}

/// <summary>
/// Applies edit operations to a copy of a BimSyntax profile (catalogs, fields, separator, pattern, per-scope rules) and validates the result.
/// Pure logic with no Revit or disk access, so the same rules can be checked offline.
/// </summary>
public static class NamingConfigEditor
{
    /// <summary>Scope keys BimSyntax understands (its ScopeItems).</summary>
    public static readonly string[] KnownScopes =
    [
        "views", "tables", "plans", "view_templates", "families", "types", "materials",
        "line_types", "line_styles", "text_types", "hatch", "arrows", "dimensions", "filters",
    ];

    public static ConfigEditResult Apply(NamingProfile source, IReadOnlyList<JObject> operations, Func<NamingProfile, NamingDefaults> defaultsFor)
    {
        var result = new ConfigEditResult { Profile = Clone(source) };

        for (var i = 0; i < operations.Count; i++)
        {
            try { Execute(result.Profile, operations[i], defaultsFor, result.Changes); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                result.Errors.Add(new NamingIssue("invalidOperation", $"change #{i + 1}", ex.Message));
            }
        }

        Validate(result.Profile, defaultsFor, result);
        return result;
    }

    // ---- operations ----------------------------------------------------------------------------

    private static void Execute(NamingProfile profile, JObject op, Func<NamingProfile, NamingDefaults> defaultsFor, List<string> changes)
    {
        var name = Text(op, "op") ?? throw new ArgumentException("Every change needs an 'op'.");

        switch (name)
        {
            case "setSeparator":
            {
                var value = Text(op, "value");
                if (string.IsNullOrEmpty(value)) throw new ArgumentException("setSeparator needs a non-empty 'value'.");
                changes.Add($"separator: '{profile.Separator}' -> '{value}'");
                profile.Separator = value;
                break;
            }
            case "setGlobalNamePattern":
            {
                var value = Text(op, "value") ?? string.Empty;
                changes.Add($"global name pattern: '{profile.GlobalNamePattern}' -> '{value}'");
                profile.GlobalNamePattern = value;
                break;
            }

            case "addCatalogGroup":
            {
                EnsureCatalogs(profile, defaultsFor, changes);
                var group = Required(op, "group");
                if (FindGroup(profile, group) is not null) throw new ArgumentException($"Catalog '{group}' already exists.");

                var created = new CatalogGroup { Name = group };
                foreach (var item in (op["items"] as JArray) ?? [])
                    created.Items.Add(ParseItem((JObject)item));

                profile.CatalogGroups.Add(created);
                changes.Add($"catalog '{group}': created with {created.Items.Count} code(s)");
                break;
            }
            case "removeCatalogGroup":
            {
                EnsureCatalogs(profile, defaultsFor, changes);
                var group = GetGroup(profile, Required(op, "group"));
                profile.CatalogGroups.Remove(group);
                changes.Add($"catalog '{group.Name}': removed ({group.Items.Count} code(s))");
                break;
            }
            case "addCatalogItem":
            {
                EnsureCatalogs(profile, defaultsFor, changes);
                var group = GetGroup(profile, Required(op, "group"));
                var item  = ParseItem(op);
                if (FindItem(group, item.Code) is not null) throw new ArgumentException($"Code '{item.Code}' already exists in catalog '{group.Name}'.");

                group.Items.Add(item);
                changes.Add($"catalog '{group.Name}': added '{item.Code}' ({item.Description})");
                break;
            }
            case "updateCatalogItem":
            {
                EnsureCatalogs(profile, defaultsFor, changes);
                var group = GetGroup(profile, Required(op, "group"));
                var code  = Required(op, "code");
                var item  = FindItem(group, code) ?? throw new ArgumentException($"Code '{code}' not found in catalog '{group.Name}'.");

                if (Has(op, "description") is not null) { changes.Add($"catalog '{group.Name}' / {item.Code}: description '{item.Description}' -> '{Text(op, "description")}'"); item.Description = Text(op, "description") ?? string.Empty; }
                if (Has(op, "isActive") is not null) { var active = (bool)op.GetValue("isActive", StringComparison.OrdinalIgnoreCase); changes.Add($"catalog '{group.Name}' / {item.Code}: {(active ? "activated" : "deactivated")}"); item.IsActive = active; }
                break;
            }
            case "removeCatalogItem":
            {
                EnsureCatalogs(profile, defaultsFor, changes);
                var group = GetGroup(profile, Required(op, "group"));
                var code  = Required(op, "code");
                var item  = FindItem(group, code) ?? throw new ArgumentException($"Code '{code}' not found in catalog '{group.Name}'.");

                group.Items.Remove(item);
                changes.Add($"catalog '{group.Name}': removed '{item.Code}' (names already using it become invalid; deactivating keeps history)");
                break;
            }

            case "addField":
            {
                var fields = FieldList(profile, Text(op, "scope"));
                var field  = ParseField(op["field"] as JObject ?? throw new ArgumentException("addField needs a 'field' object."), new NamingField());
                if (fields.Any(f => SameLabel(f, field.Label))) throw new ArgumentException($"A field '{field.Label}' already exists in {ScopeName(op)}.");

                var after = Text(op, "afterLabel");
                var index = after is null ? fields.Count : fields.FindIndex(f => SameLabel(f, after)) + 1;
                if (after is not null && index == 0) throw new ArgumentException($"afterLabel '{after}' not found in {ScopeName(op)}.");

                fields.Insert(index, field);
                changes.Add($"{ScopeName(op)}: added field '{field.Label}' ({field.FieldType}) at position {index + 1}");
                break;
            }
            case "updateField":
            {
                var fields = FieldList(profile, Text(op, "scope"));
                var label  = Required(op, "label");
                var field  = fields.FirstOrDefault(f => SameLabel(f, label)) ?? throw new ArgumentException($"Field '{label}' not found in {ScopeName(op)}.");

                ParseField(op["set"] as JObject ?? throw new ArgumentException("updateField needs a 'set' object with the properties to change."), field);
                changes.Add($"{ScopeName(op)}: updated field '{field.Label}'");
                break;
            }
            case "removeField":
            {
                var fields = FieldList(profile, Text(op, "scope"));
                var label  = Required(op, "label");
                var field  = fields.FirstOrDefault(f => SameLabel(f, label)) ?? throw new ArgumentException($"Field '{label}' not found in {ScopeName(op)}.");

                fields.Remove(field);
                changes.Add($"{ScopeName(op)}: removed field '{field.Label}'");
                break;
            }

            case "createScopeOverride":
            {
                var scope = Required(op, "scope");
                if (profile.ScopeOverrides.ContainsKey(scope)) throw new ArgumentException($"Scope '{scope}' already has its own rule.");

                profile.ScopeOverrides[scope] = Clone(profile.GeneralRule);
                changes.Add($"scope '{scope}': created its own rule as a copy of the general rule");
                break;
            }
            case "setScopeFields":
            {
                var scope  = Required(op, "scope");
                var fields = ((op["fields"] as JArray) ?? throw new ArgumentException("setScopeFields needs a 'fields' array."))
                    .Select(f => ParseField((JObject)f, new NamingField())).ToList();

                profile.ScopeOverrides[scope] = fields;
                changes.Add($"scope '{scope}': rule set to [{string.Join(", ", fields.Select(f => f.Label))}]");
                break;
            }
            case "removeScopeOverride":
            {
                var scope = Required(op, "scope");
                if (!profile.ScopeOverrides.Remove(scope)) throw new ArgumentException($"Scope '{scope}' has no rule of its own.");
                changes.Add($"scope '{scope}': own rule removed (falls back to the general rule)");
                break;
            }

            default:
                throw new ArgumentException($"Unknown change '{name}'.");
        }
    }

    /// <summary>BimSyntax replaces its default catalogs with the profile's own once the profile has any, so the defaults must be copied in before the first catalog edit.</summary>
    private static void EnsureCatalogs(NamingProfile profile, Func<NamingProfile, NamingDefaults> defaultsFor, List<string> changes)
    {
        if (profile.CatalogGroups.Count > 0) return;

        profile.CatalogGroups = Clone(defaultsFor(profile).CatalogGroups);
        changes.Add($"copied the {profile.CatalogGroups.Count} default catalogs into the profile (BimSyntax uses a profile's own catalogs instead of the defaults once it has any)");
    }

    // ---- validation ----------------------------------------------------------------------------

    private static void Validate(NamingProfile profile, Func<NamingProfile, NamingDefaults> defaultsFor, ConfigEditResult result)
    {
        var catalogs = profile.CatalogGroups.Count > 0 ? profile.CatalogGroups : defaultsFor(profile).CatalogGroups;

        if (string.IsNullOrEmpty(profile.Separator))
            result.Errors.Add(new NamingIssue("separatorEmpty", "separator", "The separator cannot be empty."));

        if (!string.IsNullOrWhiteSpace(profile.GlobalNamePattern))
        {
            try { _ = Regex.IsMatch(string.Empty, profile.GlobalNamePattern); }
            catch (ArgumentException) { result.Errors.Add(new NamingIssue("patternInvalid", "globalNamePattern", $"'{profile.GlobalNamePattern}' is not a valid regular expression.")); }
        }

        if (profile.GeneralRule.Count == 0)
            result.Errors.Add(new NamingIssue("noFields", "general", "The general rule has no fields."));

        var separators = profile.GeneralRule.Concat(profile.ScopeOverrides.Values.SelectMany(f => f))
            .Select(f => f.SeparatorBefore).Append(profile.Separator).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();

        var ruleSets = new List<(string Scope, List<NamingField> Fields)> { ("general", profile.GeneralRule) };
        ruleSets.AddRange(profile.ScopeOverrides.Select(p => (p.Key, p.Value)));

        foreach (var (scope, fields) in ruleSets)
        {
            if (scope != "general" && !KnownScopes.Contains(scope))
                result.Warnings.Add(new NamingIssue("unknownScope", scope, $"'{scope}' is not a scope BimSyntax knows ({string.Join(", ", KnownScopes)}); it will be ignored."));

            foreach (var duplicate in fields.GroupBy(f => f.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                result.Errors.Add(new NamingIssue("duplicateField", scope, $"Field '{duplicate.Key}' appears more than once."));

            foreach (var field in fields)
                ValidateField(profile, scope, field, catalogs, separators, result);
        }

        foreach (var duplicate in catalogs.GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            result.Errors.Add(new NamingIssue("duplicateCatalog", duplicate.Key, $"Catalog '{duplicate.Key}' is defined more than once."));

        foreach (var group in catalogs)
        {
            if (string.IsNullOrWhiteSpace(group.Name))
                result.Errors.Add(new NamingIssue("catalogNameEmpty", string.Empty, "A catalog has no name."));

            foreach (var duplicate in group.Items.GroupBy(i => i.Code, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                result.Errors.Add(new NamingIssue("duplicateCode", group.Name, $"Code '{duplicate.Key}' appears more than once in catalog '{group.Name}'."));

            foreach (var item in group.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Code))
                    result.Errors.Add(new NamingIssue("codeEmpty", group.Name, $"Catalog '{group.Name}' has an empty code."));
                else if (separators.FirstOrDefault(s => item.Code.Contains(s)) is { } clash)
                    result.Errors.Add(new NamingIssue("codeContainsSeparator", group.Name, $"Code '{item.Code}' contains the separator '{clash}', which would split names into the wrong fields."));
                else if (item.Code.Any(c => NamingValidator.RevitIllegalCharacters.Contains(c)))
                    result.Errors.Add(new NamingIssue("codeIllegalCharacter", group.Name, $"Code '{item.Code}' has characters Revit does not allow in names."));
                else if (item.Code.Any(char.IsWhiteSpace))
                    result.Warnings.Add(new NamingIssue("codeHasSpace", group.Name, $"Code '{item.Code}' contains a space."));
            }
        }
    }

    private static void ValidateField(
        NamingProfile profile, string scope, NamingField field, IReadOnlyList<CatalogGroup> catalogs,
        IReadOnlyCollection<string> separators, ConfigEditResult result)
    {
        var where = $"{scope}/{field.Label}";

        if (string.IsNullOrWhiteSpace(field.Label))
            result.Errors.Add(new NamingIssue("fieldLabelEmpty", scope, "A field has no label."));

        if (field.FieldType is not ("Catalog" or "Free" or "Catalogo" or "Libre"))
        {
            result.Errors.Add(new NamingIssue("fieldTypeInvalid", where, $"FieldType '{field.FieldType}' must be 'Catalog' or 'Free'."));
            return;
        }

        if (field.MaxLength is < 0)
            result.Errors.Add(new NamingIssue("maxLengthInvalid", where, "MaxLength cannot be negative."));

        if (field.IsFree)
        {
            var clash = separators.FirstOrDefault(s => (field.AllowedCharacters ?? string.Empty).Contains(s));
            if (clash is not null)
                result.Warnings.Add(new NamingIssue("allowedContainsSeparator", where,
                    $"Allowed characters include '{clash}', which is also a separator: a value using it would split the name into extra fields."));
            return;
        }

        if (string.IsNullOrWhiteSpace(field.CatalogGroup))
        {
            result.Errors.Add(new NamingIssue("catalogNotSet", where, "A Catalog field needs a catalog group."));
            return;
        }

        var group = catalogs.FirstOrDefault(g => string.Equals(g.Name, field.CatalogGroup, StringComparison.OrdinalIgnoreCase));
        if (group is null)
        {
            result.Errors.Add(new NamingIssue("catalogMissing", where, $"Catalog '{field.CatalogGroup}' does not exist."));
            return;
        }

        if (!string.IsNullOrWhiteSpace(field.DefaultValue)
            && !group.Items.Any(i => i.IsActive && string.Equals(i.Code, field.DefaultValue, StringComparison.OrdinalIgnoreCase)))
            result.Warnings.Add(new NamingIssue("defaultNotInCatalog", where, $"Default '{field.DefaultValue}' is not an active code of catalog '{group.Name}'."));
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static T Clone<T>(T value) => JsonConvert.DeserializeObject<T>(JsonConvert.SerializeObject(value));

    private static JToken Has(JObject o, string key) => o.GetValue(key, StringComparison.OrdinalIgnoreCase);

    private static string Text(JObject o, string key) => (string)Has(o, key);

    private static string Required(JObject o, string key) =>
        Text(o, key) is { Length: > 0 } v ? v : throw new ArgumentException($"'{key}' is required for '{Text(o, "op")}'.");

    private static string ScopeName(JObject op) => Text(op, "scope") is { Length: > 0 } s && s != "general" ? $"scope '{s}'" : "general rule";

    private static bool SameLabel(NamingField f, string label) => string.Equals(f.Label, label, StringComparison.OrdinalIgnoreCase);

    private static CatalogGroup FindGroup(NamingProfile p, string name) =>
        p.CatalogGroups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

    private static CatalogGroup GetGroup(NamingProfile p, string name) =>
        FindGroup(p, name) ?? throw new ArgumentException($"Catalog '{name}' not found. Existing: {string.Join(", ", p.CatalogGroups.Select(g => g.Name))}");

    private static CatalogItem FindItem(CatalogGroup g, string code) =>
        g.Items.FirstOrDefault(i => string.Equals(i.Code, code, StringComparison.OrdinalIgnoreCase));

    private static CatalogItem ParseItem(JObject o) => new()
    {
        Code        = Required(o, "code").Trim(),
        Description = Text(o, "description") ?? string.Empty,
        IsActive    = Has(o, "isActive") is { } a ? (bool)a : true,
    };

    private static List<NamingField> FieldList(NamingProfile profile, string scope)
    {
        if (string.IsNullOrWhiteSpace(scope) || scope == "general") return profile.GeneralRule;

        return profile.ScopeOverrides.TryGetValue(scope, out var fields)
            ? fields
            : throw new ArgumentException($"Scope '{scope}' has no rule of its own yet; run createScopeOverride first.");
    }

    /// <summary>Copies the properties present in <paramref name="o"/> onto <paramref name="field"/> (JSON keys are case-insensitive).</summary>
    private static NamingField ParseField(JObject o, NamingField field)
    {
        if (Has(o, "label") is not null)               field.Label               = Text(o, "label") ?? string.Empty;
        if (Has(o, "fieldType") is not null)           field.FieldType           = NormalizeFieldType(Text(o, "fieldType"));
        if (Has(o, "isRequired") is { } req)           field.IsRequired          = (bool)req;
        if (Has(o, "defaultValue") is not null)        field.DefaultValue        = Text(o, "defaultValue") ?? string.Empty;
        if (Has(o, "catalogGroup") is not null)        field.CatalogGroup        = Text(o, "catalogGroup") ?? string.Empty;
        if (Has(o, "allowedCharacters") is not null)   field.AllowedCharacters   = Text(o, "allowedCharacters") ?? string.Empty;
        if (Has(o, "forbiddenCharacters") is not null) field.ForbiddenCharacters = Text(o, "forbiddenCharacters") ?? string.Empty;
        if (Has(o, "separatorBefore") is not null)     field.SeparatorBefore     = Text(o, "separatorBefore") ?? string.Empty;
        if (Has(o, "maxLength") is { } max)            field.MaxLength           = max.Type == JTokenType.Null ? null : (int)max;

        if (string.IsNullOrWhiteSpace(field.Label)) throw new ArgumentException("A field needs a 'label'.");
        if (string.IsNullOrWhiteSpace(field.FieldType)) field.FieldType = "Free";
        return field;
    }

    private static string NormalizeFieldType(string type) => type?.Trim().ToLowerInvariant() switch
    {
        "catalog" or "catalogo" => "Catalog",
        "free" or "libre"       => "Free",
        _                       => type,
    };
}
