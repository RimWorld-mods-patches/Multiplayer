using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

/// <param name="Embed">CI puts it into the bundle; otherwise it is downloaded on first run (RIMAPI is GPL-3.0).</param>
internal sealed record PinnedMod(string Key, string PackageId, string Version, string Url, string Sha256, bool Embed);

internal static class Downloads
{
    // pins.json is shared with the CI packaging step, which embeds the mods marked "embed".
    public static readonly IReadOnlyList<PinnedMod> Pins = LoadPins();

    public static PinnedMod Harmony => Pin("harmony");
    public static PinnedMod RimApi => Pin("rimapi");
    public static PinnedMod DebugActions => Pin("debugactions");

    private static PinnedMod Pin(string key) => Pins.First(p => p.Key == key);

    private static List<PinnedMod> LoadPins()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("pins.json")!;
        return JsonNode.Parse(stream)!.AsArray().Select(n => new PinnedMod((string)n!["key"]!, (string)n["packageId"]!,
            (string)n["version"]!, (string)n["url"]!, (string)n["sha256"]!, (bool)n["embed"]!)).ToList();
    }

    /// <summary>The bundled copy if this build has one, otherwise a cached download.</summary>
    public static async Task<ModFolder> EnsureAsync(PinnedMod mod, Bundle? bundle, string cacheDir, HttpClient http, CancellationToken ct)
    {
        if (bundle != null && FindMod(Path.Combine(bundle.Dir, "mods", mod.Key), mod) is { } bundled)
            return bundled;

        var dir = Path.Combine(cacheDir, $"{mod.Key}-{mod.Version}");
        var cached = FindMod(dir, mod);
        if (cached != null) return cached;

        Console.WriteLine($"Downloading {mod.Key} {mod.Version}...");
        Directory.CreateDirectory(cacheDir);
        byte[] bytes;
        try
        {
            bytes = await http.GetByteArrayAsync(mod.Url, ct);
        }
        catch (HttpRequestException e)
        {
            throw new SetupException($"Could not download {mod.Url}: {e.Message}. Check your internet connection.");
        }
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (hash != mod.Sha256)
            throw new SetupException($"{mod.Url} has SHA-256 {hash}, expected {mod.Sha256}. Refusing to use it.");

        // Extract beside the final folder and rename, so an interrupted extraction is never mistaken for a cache hit.
        var temp = dir + ".partial";
        if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        using (var archive = new ZipArchive(new MemoryStream(bytes)))
            archive.ExtractToDirectory(temp);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.Move(temp, dir);
        return FindMod(dir, mod) ?? throw new SetupException($"{mod.Url} does not contain {mod.PackageId}.");
    }

    // Release zips differ: some have the mod at the root, some in one subfolder.
    private static ModFolder? FindMod(string dir, PinnedMod mod)
    {
        if (!Directory.Exists(dir)) return null;
        return new[] { dir }.Concat(Directory.EnumerateDirectories(dir))
            .Select(ModFolder.Read)
            .FirstOrDefault(m => m?.PackageId == mod.PackageId);
    }
}

/// <summary>
/// The mods CI embeds into the executable (bundle.zip), unpacked once per content hash so testers download one file.
/// Developer builds have no bundle and take --multiplayer/--test-mod instead.
/// </summary>
internal sealed class Bundle(string dir)
{
    public string Dir { get; } = dir;

    public static Bundle? Extract(string workDir)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle.zip");
        if (resource == null) return null;
        var bytes = new byte[resource.Length];
        resource.ReadExactly(bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        var root = Path.Combine(workDir, "bundle");
        var dir = Path.Combine(root, hash);
        if (!Directory.Exists(dir))
        {
            var temp = dir + ".partial";
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            using (var archive = new ZipArchive(new MemoryStream(bytes)))
                archive.ExtractToDirectory(temp);
            Directory.Move(temp, dir);
        }
        // Older versions' bundles are never linked again once their run's journal is replayed.
        foreach (var old in Directory.EnumerateDirectories(root).Where(d => !FsLinks.SamePath(d, dir)))
            Directory.Delete(old, recursive: true);
        return new Bundle(dir);
    }
}
