using System.IO;
using Newtonsoft.Json;

namespace FrataToolsMcpBridge.Cover;

/// <summary>Reads and writes the category -> rebar cover rules (%APPDATA%\FrataTools\RebarCover\profiles\*.rebarcover). Local level only.</summary>
public static class CoverMapStore
{
    private const string DefaultName = "Default";

    private static string RootDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrataTools", "RebarCover");
    private static string ProfilesDir => Path.Combine(RootDir, "profiles");

    public static IReadOnlyList<string> ListNames() =>
        Directory.Exists(ProfilesDir)
            ? Directory.GetFiles(ProfilesDir, "*.rebarcover").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList()
            : [];

    public static string PathOf(string name) => Path.Combine(ProfilesDir, name + ".rebarcover");

    public static bool Exists(string name) => File.Exists(PathOf(name));

    /// <summary>The requested profile, else "Default", else the first one; an empty "Default" map when none exists yet (the first save creates it).</summary>
    public static CoverMap LoadOrNew(string requested, out string name)
    {
        var names = ListNames();
        name = !string.IsNullOrWhiteSpace(requested) ? requested
             : names.Contains(DefaultName) ? DefaultName
             : names.FirstOrDefault() ?? DefaultName;

        if (!Exists(name))
        {
            if (!string.IsNullOrWhiteSpace(requested))
                throw new ArgumentException($"Rebar cover profile '{name}' not found. Available: {(names.Count == 0 ? "none yet" : string.Join(", ", names))}");

            return new CoverMap { Name = name };
        }

        var map = JsonConvert.DeserializeObject<CoverMap>(File.ReadAllText(PathOf(name))) ?? new CoverMap();
        map.Name = name;
        return map;
    }

    /// <summary>Writes atomically; an existing file is first copied to backups\. Returns the backup path, or null for a new file.</summary>
    public static string Save(CoverMap map, string name)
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
            backup = Path.Combine(backupDir, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss}.rebarcover.bak");
            File.Copy(path, backup, overwrite: false);
        }

        map.Name = name;
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(map, Formatting.Indented));

        if (File.Exists(path)) File.Replace(temp, path, null);
        else                   File.Move(temp, path);

        return backup;
    }
}
