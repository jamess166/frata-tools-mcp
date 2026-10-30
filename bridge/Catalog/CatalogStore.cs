using System.IO;
using Manage.Addins.ParameterCatalog.Object;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Catalog;

/// <summary>Reads and writes the user's ParameterCatalog profiles (%APPDATA%\FrataTools\ParameterCatalog\profiles\*.parametercatalog). Local level only.</summary>
public static class CatalogStore
{
    private static string RootDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrataTools", "ParameterCatalog");
    private static string ProfilesDir => Path.Combine(RootDir, "profiles");

    public static IReadOnlyList<string> ListNames() =>
        Directory.Exists(ProfilesDir)
            ? Directory.GetFiles(ProfilesDir, "*.parametercatalog").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList()
            : [];

    public static string PathOf(string name) => Path.Combine(ProfilesDir, name + ".parametercatalog");

    public static bool Exists(string name) => File.Exists(PathOf(name));

    /// <summary>The requested profile, else the one ParameterCatalog used last, else "Default", else the first one.</summary>
    public static ParameterCatalogData Load(string requested, out string name)
    {
        var names = ListNames();
        name = !string.IsNullOrWhiteSpace(requested) ? requested
             : LastUsed() is { Length: > 0 } last && names.Contains(last) ? last
             : names.Contains("Default") ? "Default"
             : names.FirstOrDefault()
             ?? throw new InvalidOperationException("No local ParameterCatalog profile exists yet. Create one in the ParameterCatalog add-in first.");

        if (!Exists(name))
            throw new ArgumentException($"ParameterCatalog profile '{name}' not found among the local profiles. Available: {string.Join(", ", names)}");

        return JsonConvert.DeserializeObject<ParameterCatalogData>(File.ReadAllText(PathOf(name))) ?? new ParameterCatalogData();
    }

    /// <summary>Writes atomically; an existing file is first copied to backups\.</summary>
    public static string Save(ParameterCatalogData catalog, string name)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"'{name}' cannot be used as a profile file name.");

        Directory.CreateDirectory(ProfilesDir);
        var path = PathOf(name);

        string backup = null;
        if (File.Exists(path))
        {
            var backupDir = Path.Combine(RootDir, "backups");
            Directory.CreateDirectory(backupDir);
            backup = Path.Combine(backupDir, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss}.parametercatalog.bak");
            File.Copy(path, backup, overwrite: false);
        }

        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(catalog, Formatting.Indented));

        if (File.Exists(path)) File.Replace(temp, path, null);
        else                   File.Move(temp, path);

        return backup;
    }

    private static string LastUsed()
    {
        var path = Path.Combine(RootDir, "settings.json");
        if (!File.Exists(path)) return null;

        try { return (string)JObject.Parse(File.ReadAllText(path))["lastConfigName"]; }
        catch { return null; }
    }
}
