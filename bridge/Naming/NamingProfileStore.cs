using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Naming;

/// <summary>Reads the user's BimSyntax profiles from %APPDATA%\FrataTools\BimSyntax and the add-in's embedded default catalogs.</summary>
public static class NamingProfileStore
{
    private static string BimSyntaxDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrataTools", "BimSyntax");

    private static string ProfilesDir => Path.Combine(BimSyntaxDir, "profiles");

    public static IReadOnlyList<string> ListProfileNames() =>
        Directory.Exists(ProfilesDir)
            ? Directory.GetFiles(ProfilesDir, "*.bimsyntax").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList()
            : [];

    /// <summary>
    /// Resolves a profile into the rules for one scope. Profile choice: the requested name, else BimSyntax's last used one,
    /// else "Default", else the first file, else the built-in defaults. Catalogs: the profile's own groups first,
    /// then the defaults for Revit's language, then English.
    /// </summary>
    public static NamingRuleSet Resolve(string requestedProfile, string scope, string revitLanguage)
    {
        var profile  = LoadProfile(requestedProfile) ?? new NamingProfile();
        var defaults = LoadDefaults(revitLanguage);

        if (profile.GeneralRule.Count == 0)
            profile.GeneralRule = defaults.GeneralRule;

        var fields = profile.ScopeOverrides.TryGetValue(scope, out var overrides) && overrides.Count > 0
            ? overrides
            : profile.GeneralRule;

        return new NamingRuleSet(profile, fields, EffectiveCatalogs(profile, revitLanguage));
    }

    /// <summary>
    /// Same rule as BimSyntax: a profile that carries catalog groups uses ONLY those; otherwise the default catalogs apply.
    /// The default set is the one (English or Spanish) whose group names match the profile's Catalog fields best.
    /// </summary>
    public static IReadOnlyList<CatalogGroup> EffectiveCatalogs(NamingProfile profile, string revitLanguage) =>
        profile.CatalogGroups.Count > 0 ? profile.CatalogGroups : BestDefaultsFor(profile, revitLanguage).CatalogGroups;

    public static NamingDefaults BestDefaultsFor(NamingProfile profile, string revitLanguage)
    {
        var wanted = profile.GeneralRule.Concat(profile.ScopeOverrides.Values.SelectMany(f => f))
            .Where(f => !f.IsFree).Select(f => f.CatalogGroup).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();

        return new[] { revitLanguage, "en-US", "es-ES" }.Distinct()
            .Select(LoadDefaults)
            .OrderByDescending(d => wanted.Count(n => d.CatalogGroups.Any(g => string.Equals(g.Name, n, StringComparison.OrdinalIgnoreCase))))
            .First();
    }

    // ---- writing (local profiles only) ---------------------------------------------------------

    public static string ProfilePath(string name) => Path.Combine(ProfilesDir, name + ".bimsyntax");

    public static bool ProfileExists(string name) => File.Exists(ProfilePath(name));

    /// <summary>Loads a profile for editing; throws when it does not exist among the local profiles.</summary>
    public static NamingProfile LoadForEdit(string requestedProfile, out string name)
    {
        var names = ListProfileNames();
        name = !string.IsNullOrWhiteSpace(requestedProfile) ? requestedProfile
             : LastUsedProfile() is { Length: > 0 } last && names.Contains(last) ? last
             : names.Contains("Default") ? "Default"
             : names.FirstOrDefault()
             ?? throw new InvalidOperationException("No local BimSyntax profile exists yet. Open BimSyntax once in Revit, or pass 'saveAs' with a base profile.");

        return LoadProfile(name)
            ?? throw new ArgumentException($"BimSyntax profile '{name}' not found among the local profiles. Available: {string.Join(", ", names)}");
    }

    /// <summary>Writes a profile atomically; if it already exists the previous file is first copied to backups\.</summary>
    public static string Save(NamingProfile profile, string name)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"'{name}' cannot be used as a profile file name.");

        Directory.CreateDirectory(ProfilesDir);
        var path = ProfilePath(name);

        string backup = null;
        if (File.Exists(path))
        {
            var backupDir = Path.Combine(BimSyntaxDir, "backups");
            Directory.CreateDirectory(backupDir);
            backup = Path.Combine(backupDir, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss}.bimsyntax.bak");
            File.Copy(path, backup, overwrite: false);
        }

        profile.Name = name;
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(profile, Formatting.Indented));

        if (File.Exists(path)) File.Replace(temp, path, null);
        else                   File.Move(temp, path);

        return backup;
    }

    private static NamingProfile LoadProfile(string requested)
    {
        var names = ListProfileNames();
        var name  = !string.IsNullOrWhiteSpace(requested) ? requested
                  : LastUsedProfile() is { Length: > 0 } last && names.Contains(last) ? last
                  : names.Contains("Default") ? "Default"
                  : names.FirstOrDefault();

        if (name is null) return null;

        var path = Path.Combine(ProfilesDir, name + ".bimsyntax");
        if (!File.Exists(path))
            throw new ArgumentException($"BimSyntax profile '{name}' not found. Available: {string.Join(", ", names)}");

        var profile = JsonConvert.DeserializeObject<NamingProfile>(File.ReadAllText(path)) ?? new NamingProfile();
        profile.Name = name;
        return profile;
    }

    private static string LastUsedProfile()
    {
        var path = Path.Combine(BimSyntaxDir, "settings.json");
        if (!File.Exists(path)) return null;

        try { return (string)JObject.Parse(File.ReadAllText(path))["lastConfigName"]; }
        catch { return null; }
    }

    private static NamingDefaults LoadDefaults(string language)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream($"Naming.Defaults.{language}.json")
                        ?? assembly.GetManifestResourceStream("Naming.Defaults.en-US.json");
        if (stream is null) return new NamingDefaults();

        using var reader = new StreamReader(stream);
        return JsonConvert.DeserializeObject<NamingDefaults>(reader.ReadToEnd()) ?? new NamingDefaults();
    }

    /// <summary>BuiltInParameter names that describe an element of the category, from the add-in's ContextParameters.json.</summary>
    public static IReadOnlyList<string> ContextParameterNames(string categoryName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("Naming.ContextParameters.json");
        if (stream is null) return [];

        using var reader = new StreamReader(stream);
        var json = JObject.Parse(reader.ReadToEnd());

        var specific = json["categories"]?[categoryName] as JArray;
        var chosen   = specific ?? json["fallback"] as JArray;
        return chosen?.Select(t => (string)t).ToList() ?? [];
    }
}
