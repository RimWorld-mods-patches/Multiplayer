namespace Multiplayer.LiveTestsRunner;

/// <summary>Puts test mods into the game's Mods folder through journaled links and parks colliding local copies.</summary>
internal sealed class ModStager(string modsDir, Journal journal, TextWriter log)
{
    public const string Prefix = "zz-mplivetest-";

    // Next to the resolved Mods folder: the same volume, so parking is an atomic rename, and never scanned for mods.
    public string ParkDir => Path.Combine(Path.GetDirectoryName(FsLinks.Resolve(modsDir))!, Prefix + "parked");

    /// <summary>Removes links this tool created that no journal entry covers any more.</summary>
    public void SweepStaleLinks()
    {
        foreach (var dir in Directory.EnumerateDirectories(modsDir, Prefix + "*"))
            if (FsLinks.IsLink(dir))
            {
                FsLinks.RemoveLink(dir);
                log.WriteLine($"Removed stale link {dir}");
            }
    }

    public string? FindInstalled(string packageId) =>
        ModFolder.Scan(modsDir).FirstOrDefault(m => m.PackageId == packageId)?.FolderName;

    /// <summary>
    /// Makes <paramref name="source"/> the only local copy of its package ID in the Mods folder and returns the
    /// folder name the game loads it from. A local copy of the same package ID would make RimWorld log an error and
    /// load whichever it lists first, so other copies are parked; Workshop copies get a "_steam" ID and can stay.
    /// </summary>
    public string Stage(ModFolder source, string key)
    {
        var installed = ModFolder.Scan(modsDir).Where(m => m.PackageId == source.PackageId).ToList();
        var same = installed.FirstOrDefault(m => FsLinks.SamePath(FsLinks.Resolve(m.Path), FsLinks.Resolve(source.Path)));
        foreach (var other in installed.Where(m => m != same))
            Park(other);
        if (same != null) return same.FolderName;

        var link = Path.Combine(modsDir, Prefix + key);
        var entry = new JournalEntry(EntryKind.Link, link, FsLinks.Normalize(source.Path));
        journal.Add(entry);
        try
        {
            FsLinks.CreateDirectoryLink(link, source.Path);
        }
        catch (Exception e)
        {
            journal.Remove(entry);
            throw new SetupException($"Could not link {source.Name} into {modsDir}: {e.Message}");
        }
        return Path.GetFileName(link);
    }

    private void Park(ModFolder mod)
    {
        Directory.CreateDirectory(ParkDir);
        var dest = Path.Combine(ParkDir, mod.FolderName);
        for (var i = 2; Directory.Exists(dest) || FsLinks.IsLink(dest); i++)
            dest = Path.Combine(ParkDir, $"{mod.FolderName}-{i}");
        var entry = new JournalEntry(EntryKind.Park, dest, mod.Path);
        journal.Add(entry);
        try
        {
            Directory.Move(mod.Path, dest);
        }
        catch (IOException e)
        {
            journal.Remove(entry);
            throw new SetupException(
                $"Could not move your {mod.Name} ({mod.Path}) aside for the run: {e.Message}. Move it out of Mods yourself and retry.");
        }
        log.WriteLine($"Moved your {$"{mod.Name} {mod.Version}".Trim()} ({mod.FolderName}) aside for the run; it is put back afterwards.");
    }

    public void RemoveEmptyParkDir()
    {
        if (Directory.Exists(ParkDir) && !Directory.EnumerateFileSystemEntries(ParkDir).Any())
            Directory.Delete(ParkDir);
    }
}
