using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Multiplayer.LiveTestsRunner;

internal sealed class SetupException(string message) : Exception(message);

internal sealed record ModFolder(string Path, string PackageId, string Name, string? Version)
{
    public string FolderName => System.IO.Path.GetFileName(Path);

    /// <summary>Reads About/About.xml; null when the folder is not a mod.</summary>
    public static ModFolder? Read(string folder)
    {
        var about = System.IO.Path.Combine(folder, "About", "About.xml");
        if (!File.Exists(about)) return null;
        try
        {
            var root = XDocument.Load(about).Root!;
            string? Field(string name) => root.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            var id = Field("packageId");
            return id == null ? null : new ModFolder(folder, id.ToLowerInvariant(), Field("name") ?? id, Field("modVersion"));
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException)
        {
            return null;
        }
    }

    /// <summary>Whether About.xml lists the game's major.minor version, as RimWorld checks it.</summary>
    public bool Supports(string gameVersion)
    {
        var wanted = string.Join('.', gameVersion.Split('.', ' ').Take(2));
        try
        {
            var root = XDocument.Load(System.IO.Path.Combine(Path, "About", "About.xml")).Root!;
            return root.Elements().Where(e => e.Name.LocalName.Equals("supportedVersions", StringComparison.OrdinalIgnoreCase))
                .Elements().Any(e => e.Value.Trim() == wanted);
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException)
        {
            return false;
        }
    }

    public static List<ModFolder> Scan(string modsDir) =>
        Directory.Exists(modsDir)
            ? Directory.EnumerateDirectories(modsDir).Select(Read).OfType<ModFolder>().ToList()
            : [];
}

internal sealed record GameInstall(string Root, string Executable, string ModsDir, string Version, IReadOnlyList<ModFolder> Dlc)
{
    public const string SteamAppId = "294100";

    /// <summary>The library's Workshop items for RimWorld, beside steamapps/common; null outside Steam.</summary>
    public string? WorkshopDir =>
        Path.GetFullPath(Path.Combine(Root, "..", "..", "workshop", "content", SteamAppId)) is var dir && Directory.Exists(dir) ? dir : null;

    public static GameInstall Locate(string? explicitPath)
    {
        var root = explicitPath != null ? RootFrom(explicitPath) : FindSteamInstall()
            ?? throw new SetupException("Could not find RimWorld in your Steam libraries. Pass its folder with --game <path>.");
        var versionFile = Path.Combine(root, "Version.txt");
        if (!File.Exists(versionFile))
            throw new SetupException($"{root} is not a RimWorld folder (no Version.txt). Pass the game folder with --game.");
        var version = File.ReadAllText(versionFile).Trim();
        if (!version.StartsWith("1.7"))
            throw new SetupException($"These tests need RimWorld 1.7; {root} has {version}.");
        var executable = FindExecutable(root)
            ?? throw new SetupException($"Could not find the RimWorld executable in {root}.");
        var mods = Path.Combine(root, "Mods");
        if (!Directory.Exists(mods))
            throw new SetupException($"{mods} does not exist. Start RimWorld once normally so it creates its Mods folder.");
        var dlc = ModFolder.Scan(Path.Combine(root, "Data")).Where(m => m.PackageId != "ludeon.rimworld").ToList();
        return new GameInstall(root, executable, mods, version, dlc);
    }

    private static string RootFrom(string path)
    {
        path = FsLinks.Normalize(path);
        if (File.Exists(path)) return Path.GetDirectoryName(path)!;
        if (path.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return Path.GetDirectoryName(path)!;
        if (Directory.Exists(path)) return path;
        throw new SetupException($"--game path does not exist: {path}");
    }

    private static string? FindExecutable(string root)
    {
        if (OperatingSystem.IsWindows())
            return Existing(Path.Combine(root, "RimWorldWin64.exe"));
        if (OperatingSystem.IsMacOS())
        {
            // Launch the bundle binary directly: `open` would only focus an already running instance.
            foreach (var app in Directory.EnumerateDirectories(root, "*.app"))
            {
                var plist = Path.Combine(app, "Contents", "Info.plist");
                if (!File.Exists(plist)) continue;
                var name = Regex.Match(File.ReadAllText(plist),
                    @"<key>CFBundleExecutable</key>\s*<string>([^<]+)</string>").Groups[1].Value;
                var exe = Existing(Path.Combine(app, "Contents", "MacOS", name));
                if (name.Length > 0 && exe != null) return exe;
            }
            return null;
        }
        return Existing(Path.Combine(root, "RimWorldLinux"));
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string? FindSteamInstall() =>
        SteamRoots().SelectMany(LibraryFolders)
            .Select(lib => Path.Combine(lib, "steamapps", "common", "RimWorld"))
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "Version.txt")));

    private static IEnumerable<string> SteamRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string reg)
                yield return reg;
            yield return @"C:\Program Files (x86)\Steam";
        }
        else if (OperatingSystem.IsMacOS())
            yield return Path.Combine(home, "Library", "Application Support", "Steam");
        else
        {
            yield return Path.Combine(home, ".local", "share", "Steam");
            yield return Path.Combine(home, ".steam", "steam");
        }
    }

    private static IEnumerable<string> LibraryFolders(string steamRoot)
    {
        yield return steamRoot;
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        foreach (var path in ParseLibraryFolders(File.ReadAllText(vdf)))
            yield return path;
    }

    public static IEnumerable<string> ParseLibraryFolders(string vdf) =>
        Regex.Matches(vdf, "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"")
            .Select(m => Regex.Unescape(m.Groups[1].Value));
}
