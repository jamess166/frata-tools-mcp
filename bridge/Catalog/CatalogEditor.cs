using Manage.Addins.ParameterCatalog.Object; // CatalogEntry, ParameterCatalogData: linked from the ParameterCatalog add-in
using FrataToolsMcpBridge.Naming;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Catalog;

/// <summary>What the document says about a parameter: needed to create a catalog entry that matches it later.</summary>
public sealed record ParameterRef(string Name, int ParameterId, Guid? SharedGuid, bool IsInstance);

public sealed class CatalogEditResult
{
    public ParameterCatalogData Catalog  { get; init; }
    public List<string>         Changes  { get; } = [];
    public List<NamingIssue>    Errors   { get; } = [];
    public List<NamingIssue>    Warnings { get; } = [];
}

/// <summary>
/// Edits a ParameterCatalog profile (a list of parameters, each with its allowed values) on a copy and validates the result.
/// Pure logic: the caller resolves parameter names to <see cref="ParameterRef"/>s, so nothing here needs Revit or the disk.
/// </summary>
public static class CatalogEditor
{
    public static CatalogEditResult Apply(
        ParameterCatalogData source, IReadOnlyList<JObject> operations, Func<string, ParameterRef> resolveParameter)
    {
        var result = new CatalogEditResult { Catalog = JsonConvert.DeserializeObject<ParameterCatalogData>(JsonConvert.SerializeObject(source)) };

        for (var i = 0; i < operations.Count; i++)
        {
            try { Execute(result.Catalog, operations[i], resolveParameter, result.Changes, result.Warnings); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                result.Errors.Add(new NamingIssue("invalidOperation", $"change #{i + 1}", ex.Message));
            }
        }

        Validate(result);
        return result;
    }

    private static void Execute(
        ParameterCatalogData catalog, JObject op, Func<string, ParameterRef> resolve, List<string> changes, List<NamingIssue> warnings)
    {
        var name = Text(op, "op") ?? throw new ArgumentException("Every change needs an 'op'.");
        var parameter = Text(op, "parameter") ?? throw new ArgumentException($"'{name}' needs a 'parameter'.");

        switch (name)
        {
            case "addEntry":
            {
                if (Find(catalog, parameter) is not null) throw new ArgumentException($"'{parameter}' is already in the catalog.");

                var info = resolve(parameter) ?? throw new ArgumentException($"Parameter '{parameter}' was not found among the writable parameters of this project.");
                var entry = new CatalogEntry
                {
                    Name = info.Name, ParameterId = info.ParameterId, SharedParameterGuid = info.SharedGuid, IsInstance = info.IsInstance,
                    AllowedValues = Values(op, required: false),
                };

                catalog.Entries.Add(entry);
                changes.Add($"entry '{entry.Name}': added with {entry.AllowedValues.Count} allowed value(s)");
                break;
            }
            case "removeEntry":
            {
                var entry = Get(catalog, parameter);
                catalog.Entries.Remove(entry);
                changes.Add($"entry '{entry.Name}': removed ({entry.AllowedValues.Count} allowed value(s))");
                break;
            }
            case "addAllowedValues":
            {
                var entry = Get(catalog, parameter);
                var added = new List<string>();

                foreach (var value in Values(op, required: true))
                {
                    if (entry.AllowedValues.Contains(value)) { warnings.Add(new NamingIssue("alreadyAllowed", entry.Name, $"'{value}' was already allowed.")); continue; }
                    entry.AllowedValues.Add(value);
                    added.Add(value);
                }

                if (added.Count > 0) changes.Add($"entry '{entry.Name}': added {string.Join(", ", added.Select(v => $"'{v}'"))}");
                break;
            }
            case "removeAllowedValues":
            {
                var entry   = Get(catalog, parameter);
                var removed = new List<string>();

                foreach (var value in Values(op, required: true))
                {
                    if (entry.AllowedValues.Remove(value)) removed.Add(value);
                    else warnings.Add(new NamingIssue("notAllowed", entry.Name, $"'{value}' was not in the allowed values."));
                }

                if (removed.Count > 0) changes.Add($"entry '{entry.Name}': removed {string.Join(", ", removed.Select(v => $"'{v}'"))} (elements still holding them become non-conforming)");
                break;
            }
            case "setAllowedValues":
            {
                var entry = Get(catalog, parameter);
                entry.AllowedValues = Values(op, required: true);
                changes.Add($"entry '{entry.Name}': allowed values replaced with [{string.Join(", ", entry.AllowedValues)}]");
                break;
            }
            default:
                throw new ArgumentException($"Unknown change '{name}'.");
        }
    }

    private static void Validate(CatalogEditResult result)
    {
        foreach (var duplicate in result.Catalog.Entries.GroupBy(e => e.SharedParameterGuid?.ToString() ?? e.ParameterId.ToString()).Where(g => g.Count() > 1))
            result.Errors.Add(new NamingIssue("duplicateEntry", duplicate.First().Name, $"'{duplicate.First().Name}' appears more than once in the catalog."));

        foreach (var entry in result.Catalog.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                result.Errors.Add(new NamingIssue("entryNameEmpty", string.Empty, "A catalog entry has no parameter name."));

            if (entry.AllowedValues.Any(string.IsNullOrWhiteSpace))
                result.Errors.Add(new NamingIssue("emptyValue", entry.Name, "An allowed value is empty."));

            foreach (var duplicate in entry.AllowedValues.GroupBy(v => CatalogMatcher.Normalize(v)).Where(g => g.Count() > 1))
                result.Errors.Add(new NamingIssue("duplicateValue", entry.Name,
                    $"Values {string.Join(", ", duplicate.Select(v => $"'{v}'"))} differ only by case, spacing or accents; keep one so validation stays unambiguous."));

            foreach (var value in entry.AllowedValues.Where(v => !string.IsNullOrWhiteSpace(v) && v != v.Trim()))
                result.Warnings.Add(new NamingIssue("surroundingSpaces", entry.Name, $"'{value}' starts or ends with a space."));
        }
    }

    private static CatalogEntry Find(ParameterCatalogData catalog, string parameter) =>
        catalog.Entries.FirstOrDefault(e => string.Equals(e.Name, parameter, StringComparison.OrdinalIgnoreCase));

    private static CatalogEntry Get(ParameterCatalogData catalog, string parameter) =>
        Find(catalog, parameter) ?? throw new ArgumentException(
            $"'{parameter}' is not in the catalog. Entries: {string.Join(", ", catalog.Entries.Select(e => e.Name))}");

    private static string Text(JObject o, string key) => (string)o.GetValue(key, StringComparison.OrdinalIgnoreCase);

    private static List<string> Values(JObject op, bool required)
    {
        var values = (op.GetValue("values", StringComparison.OrdinalIgnoreCase) as JArray ?? op.GetValue("allowedValues", StringComparison.OrdinalIgnoreCase) as JArray)
            ?.Select(t => (string)t).ToList() ?? [];

        if (required && values.Count == 0) throw new ArgumentException($"'{Text(op, "op")}' needs a non-empty 'values' list.");
        return values;
    }
}
