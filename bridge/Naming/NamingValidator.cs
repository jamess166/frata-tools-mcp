using System.Text.RegularExpressions;

namespace FrataToolsMcpBridge.Naming;

/// <summary>
/// Pure (Revit-free) port of the BimSyntax naming checks: a name is the fields' values joined by their separators;
/// Catalog fields must hold an active code of their catalog, Free fields obey allowed/forbidden characters and max length.
/// </summary>
public static class NamingValidator
{
    /// <summary>Characters Revit itself refuses in element names.</summary>
    internal const string RevitIllegalCharacters = "\\:{}[]|;<>?`~";

    /// <summary>Joins the field values (missing ones fall back to the field default; blanks are skipped) like BimSyntax's BuildProposedName.</summary>
    public static string Compose(NamingRuleSet rules, IReadOnlyDictionary<string, string> values)
    {
        var builder = new System.Text.StringBuilder();
        var first   = true;

        foreach (var field in rules.Fields)
        {
            var value = ValueOf(field, values);
            if (string.IsNullOrWhiteSpace(value)) continue;

            if (!first) builder.Append(rules.SeparatorBefore(field));
            builder.Append(value);
            first = false;
        }

        return builder.ToString();
    }

    /// <summary>Checks the values a proposal supplies, field by field (this is where inconsistent values are caught).</summary>
    public static List<NamingIssue> CheckFieldValues(NamingRuleSet rules, IReadOnlyDictionary<string, string> values)
    {
        var issues = new List<NamingIssue>();

        foreach (var field in rules.Fields)
        {
            var value = ValueOf(field, values);

            if (string.IsNullOrWhiteSpace(value))
            {
                if (field.IsRequired)
                    issues.Add(new NamingIssue("requiredFieldEmpty", field.Label, $"'{field.Label}' is required."));
                continue;
            }

            CheckSegment(rules, field, value, issues);

            foreach (var separator in SeparatorsOf(rules))
                if (value.Contains(separator))
                {
                    issues.Add(new NamingIssue("valueContainsSeparator", field.Label,
                        $"'{value}' contains the separator '{separator}', which would split the name into the wrong fields."));
                    break;
                }
        }

        return issues;
    }

    /// <summary>Name-level checks that do not depend on the fields: not empty, Revit-legal characters, global regex pattern.</summary>
    public static List<NamingIssue> CheckNameShape(NamingRuleSet rules, string name)
    {
        var issues = new List<NamingIssue>();

        if (string.IsNullOrWhiteSpace(name))
        {
            issues.Add(new NamingIssue("emptyName", string.Empty, "The name is empty."));
            return issues;
        }

        if (!string.Equals(name, name.Trim(), StringComparison.Ordinal))
            issues.Add(new NamingIssue("surroundingSpaces", string.Empty, "The name starts or ends with a space."));

        var illegal = name.Where(c => RevitIllegalCharacters.Contains(c)).Distinct().ToList();
        if (illegal.Count > 0)
            issues.Add(new NamingIssue("illegalCharacter", string.Empty,
                $"Revit does not allow these characters in names: {string.Join(" ", illegal)}"));

        var pattern = rules.Profile.GlobalNamePattern;
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            try
            {
                if (!Regex.IsMatch(name, pattern))
                    issues.Add(new NamingIssue("globalPatternMismatch", string.Empty, $"The name does not match the profile pattern '{pattern}'."));
            }
            catch (ArgumentException)
            {
                issues.Add(new NamingIssue("globalPatternInvalid", string.Empty, $"The profile pattern '{pattern}' is not a valid regular expression."));
            }
        }

        return issues;
    }

    /// <summary>Checks an existing name by splitting it into the profile's fields (used to audit current names).</summary>
    public static List<NamingIssue> CheckName(NamingRuleSet rules, string name)
    {
        var issues = CheckNameShape(rules, name);
        if (string.IsNullOrWhiteSpace(name)) return issues;

        if (!TrySplit(rules, name, out var segments))
        {
            issues.Add(new NamingIssue("structureMismatch", string.Empty,
                $"The name cannot be split into the {rules.Fields.Count} fields of the profile (separator '{rules.Profile.Separator}')."));
            return issues;
        }

        for (var i = 0; i < rules.Fields.Count; i++)
        {
            var field   = rules.Fields[i];
            var segment = segments[i];

            if (string.IsNullOrWhiteSpace(segment))
            {
                if (field.IsRequired)
                    issues.Add(new NamingIssue("requiredFieldEmpty", field.Label, $"'{field.Label}' is required but the name has no value for it."));
                continue;
            }

            CheckSegment(rules, field, segment, issues);
        }

        return issues;
    }

    /// <summary>OK when no issues; Warning when the structure is wrong but some catalog code is still recognisable; otherwise Error.</summary>
    public static string StatusOf(NamingRuleSet rules, string name, IReadOnlyCollection<NamingIssue> issues)
    {
        if (issues.Count == 0) return "Ok";
        if (string.IsNullOrWhiteSpace(name)) return "Error";

        var recognised = rules.Fields.Any(f =>
            !f.IsFree
            && !string.IsNullOrWhiteSpace(f.DefaultValue)
            && name.Contains(f.DefaultValue, StringComparison.OrdinalIgnoreCase));

        return recognised && issues.All(i => i.Code != "emptyName") ? "Warning" : "Error";
    }

    // ---- internals ---------------------------------------------------------------------------

    private static string ValueOf(NamingField field, IReadOnlyDictionary<string, string> values)
    {
        foreach (var pair in values)
            if (string.Equals(pair.Key, field.Label, StringComparison.OrdinalIgnoreCase))
                return pair.Value ?? string.Empty;

        return field.DefaultValue;
    }

    private static IEnumerable<string> SeparatorsOf(NamingRuleSet rules) =>
        rules.Fields.Skip(1).Select(rules.SeparatorBefore).Where(s => !string.IsNullOrEmpty(s)).Distinct();

    private static void CheckSegment(NamingRuleSet rules, NamingField field, string value, List<NamingIssue> issues)
    {
        if (field.IsFree)
        {
            if (!IsAllowed(value, field.AllowedCharacters))
                issues.Add(new NamingIssue("characterNotAllowed", field.Label,
                    $"'{value}' has characters outside letters, digits and the allowed set '{field.AllowedCharacters}'."));

            if (!string.IsNullOrEmpty(field.ForbiddenCharacters) && value.Any(c => field.ForbiddenCharacters.Contains(c)))
                issues.Add(new NamingIssue("characterForbidden", field.Label,
                    $"'{value}' contains forbidden characters ('{field.ForbiddenCharacters}')."));

            if (field.MaxLength is > 0 && value.Length > field.MaxLength)
                issues.Add(new NamingIssue("tooLong", field.Label, $"'{value}' is {value.Length} characters; the maximum is {field.MaxLength}."));

            return;
        }

        var catalog = rules.FindCatalog(field.CatalogGroup);
        if (catalog is null)
        {
            issues.Add(new NamingIssue("catalogMissing", field.Label, $"Catalog '{field.CatalogGroup}' was not found, so '{value}' cannot be verified."));
            return;
        }

        var item = catalog.Items.FirstOrDefault(i => string.Equals(i.Code, value, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            issues.Add(new NamingIssue("catalogCodeInvalid", field.Label, $"'{value}' is not a code of catalog '{catalog.Name}'."));
        else if (!item.IsActive)
            issues.Add(new NamingIssue("catalogCodeInactive", field.Label, $"'{value}' is an inactive code of catalog '{catalog.Name}'."));
        else if (!string.Equals(item.Code, value, StringComparison.Ordinal))
            issues.Add(new NamingIssue("catalogCodeCase", field.Label, $"'{value}' should be written '{item.Code}'."));
    }

    private static bool IsAllowed(string value, string allowedCharacters)
    {
        var allowed = allowedCharacters ?? string.Empty;

        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character)) continue;
            if (char.IsWhiteSpace(character) && allowed.Contains(' ')) continue;
            if (allowed.Contains(character)) continue;
            return false;
        }

        return true;
    }

    /// <summary>Port of BimSyntax's TryExtractFieldSegments: splits on the profile's separators, field by field.</summary>
    private static bool TrySplit(NamingRuleSet rules, string name, out string[] segments)
    {
        segments = [];
        var fields = rules.Fields;
        if (fields.Count == 0 || string.IsNullOrWhiteSpace(name)) return false;

        var separators = SeparatorsOf(rules).ToList();
        if (separators.Count == 0)
        {
            segments = fields.Select((_, index) => index == fields.Count - 1 ? name : string.Empty).ToArray();
            return true;
        }

        var pattern = string.Join("|", separators.OrderByDescending(s => s.Length).Select(Regex.Escape));
        var tokens  = Regex.Split(name, $"({pattern})").ToList();

        segments    = new string[fields.Count];
        segments[0] = tokens[0];
        var position = 1;

        for (var i = 1; i < fields.Count; i++)
        {
            var separator = rules.SeparatorBefore(fields[i]);

            if (position + 1 < tokens.Count && tokens[position] == separator)
            {
                segments[i] = tokens[position + 1];
                position += 2;
            }
            else
            {
                segments[i] = string.Empty;
            }
        }

        return position >= tokens.Count;
    }
}
