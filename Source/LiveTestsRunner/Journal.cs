using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

internal enum EntryKind { Process, Link, Park }

/// <param name="Path">Process: executable. Link: the link. Park: where the folder was moved to.</param>
/// <param name="Target">Link: what it points at. Park: the folder's original location.</param>
internal sealed record JournalEntry(EntryKind Kind, string Path, string? Target = null, int Pid = 0, long StartTicks = 0);

/// <summary>
/// Every change outside the work directory (game processes, links in Mods/, parked mod folders) is recorded
/// here before it is made and removed after it is undone, so a crashed or killed run is undone by the next one.
/// </summary>
internal sealed class Journal(string file, TextWriter log)
{
    private readonly List<JournalEntry> entries = Load(file);

    public IReadOnlyList<JournalEntry> Entries => entries;

    public void Add(JournalEntry entry)
    {
        entries.Add(entry);
        Save();
    }

    public void Remove(JournalEntry entry)
    {
        entries.Remove(entry);
        Save();
    }

    /// <summary>Undo everything recorded: stop processes, then remove links, then restore parked folders.</summary>
    public void Replay()
    {
        foreach (var kind in new[] { EntryKind.Process, EntryKind.Link, EntryKind.Park })
            foreach (var entry in entries.Where(e => e.Kind == kind).Reverse().ToList())
            {
                try
                {
                    Undo(entry);
                }
                catch (Exception e)
                {
                    // Leave a failed entry for the next replay rather than forget it.
                    log.WriteLine($"Cleanup could not undo {entry.Kind} {entry.Path}: {e.Message}");
                    continue;
                }
                Remove(entry);
            }
    }

    private void Undo(JournalEntry entry)
    {
        switch (entry.Kind)
        {
            case EntryKind.Process:
                Processes.KillIfSame(entry.Pid, entry.StartTicks);
                break;
            case EntryKind.Link:
                if (!FsLinks.RemoveLinkIfTarget(entry.Path, entry.Target!))
                    log.WriteLine($"Left {entry.Path} alone: it is no longer the link this tool created.");
                break;
            case EntryKind.Park:
                if (!Directory.Exists(entry.Path) && !FsLinks.IsLink(entry.Path))
                    log.WriteLine($"Parked folder {entry.Path} is gone; nothing to restore to {entry.Target}.");
                else if (Directory.Exists(entry.Target) || FsLinks.IsLink(entry.Target!))
                    log.WriteLine($"Did not restore {entry.Path}: {entry.Target} exists again. Move it back yourself.");
                else
                {
                    Directory.Move(entry.Path, entry.Target!);
                    log.WriteLine($"Restored {entry.Target}");
                }
                break;
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var array = new JsonArray();
        foreach (var e in entries)
            array.Add((JsonNode)new JsonObject
            {
                ["kind"] = e.Kind.ToString(), ["path"] = e.Path, ["target"] = e.Target,
                ["pid"] = e.Pid, ["startTicks"] = e.StartTicks
            });
        var temp = file + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(array.ToJsonString());
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, file, overwrite: true);
    }

    private static List<JournalEntry> Load(string file)
    {
        if (!File.Exists(file)) return [];
        return JsonNode.Parse(File.ReadAllText(file))!.AsArray().Select(n => new JournalEntry(
            Enum.Parse<EntryKind>((string)n!["kind"]!), (string)n["path"]!, (string?)n["target"],
            (int)n["pid"]!, (long)n["startTicks"]!)).ToList();
    }
}

internal static class Processes
{
    public static long StartTicks(Process p) => p.StartTime.ToUniversalTime().Ticks;

    /// <summary>Kills the process only if the PID still belongs to the one that was recorded.</summary>
    public static void KillIfSame(int pid, long startTicks)
    {
        Process p;
        try { p = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (p)
        {
            if (p.HasExited || Math.Abs(StartTicks(p) - startTicks) > TimeSpan.TicksPerSecond) return;
            p.Kill(entireProcessTree: true);
            p.WaitForExit(10_000);
        }
    }
}
