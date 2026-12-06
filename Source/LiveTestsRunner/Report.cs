using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

internal sealed record LogError(string Peer, string Line, KnownIssue? Known);

internal sealed class Report
{
    public const string IssueRepo = "RimWorld-mods-patches/Multiplayer";

    public required string RunDir { get; init; }
    public required List<CaseResult> Cases { get; init; }
    public required JsonObject Environment { get; init; }
    public required JsonArray Evidence { get; init; }
    public List<LogError> LogErrors { get; } = [];
    public string? Error { get; set; }
    public bool Interrupted { get; set; }

    /// <summary>Why the batch stopped at a case this machine could not run; later cases stay NOT RUN.</summary>
    public string? Blocked { get; set; }
    public double Seconds { get; set; }

    public bool HasUnknownErrors => LogErrors.Any(e => e.Known == null);

    public string Status =>
        Interrupted ? "INTERRUPTED"
        : Error != null || HasUnknownErrors || Cases.Any(c => c.Status == "FAIL") ? "FAIL"
        : Blocked != null ? "BLOCKED"
        : "PASS";

    public void CollectLogErrors(IEnumerable<Peer> peers, IReadOnlyList<KnownIssue> known)
    {
        foreach (var peer in peers.Where(p => File.Exists(p.LogPath)))
            foreach (var line in Acceptance.LoggedErrors(File.ReadAllText(peer.LogPath)))
                LogErrors.Add(new LogError(peer.Role, line, KnownIssue.Match(known, line)));
    }

    public string Markdown()
    {
        var md = new StringBuilder();
        md.AppendLine($"# Multiplayer live tests: {Status}").AppendLine();
        md.Append(CaseTable()).AppendLine();
        if (Error != null) md.AppendLine("**Stopped:** " + Error).AppendLine();
        if (Blocked != null) md.AppendLine("**Stopped, blocked:** " + Blocked).AppendLine();
        var unknown = LogErrors.Where(e => e.Known == null).ToList();
        if (unknown.Count > 0)
        {
            md.AppendLine("**Unexpected log errors** (these fail the run):").AppendLine().AppendLine("```");
            foreach (var e in unknown.Take(20)) md.AppendLine($"[{e.Peer}] {e.Line}");
            if (unknown.Count > 20) md.AppendLine($"... {unknown.Count - 20} more in report.json");
            md.AppendLine("```").AppendLine();
        }
        foreach (var group in LogErrors.Where(e => e.Known != null).GroupBy(e => e.Known!.Id))
            md.AppendLine($"Known issue `{group.Key}` seen {group.Count()}x: {group.First().Known!.Description}");
        md.AppendLine().Append(EnvironmentTable());
        return md.ToString();
    }

    private string CaseTable()
    {
        var md = new StringBuilder("| Case | Result | Time | Description |\n|---|---|---|---|\n");
        foreach (var c in Cases)
            md.AppendLine($"| {c.Id} | {c.Status} | {(c.Seconds > 0 ? c.Seconds + "s" : "")} | {c.Name}{(c.Detail == null ? "" : ": " + Cell(c.Detail))} |");
        return md.ToString();
    }

    private static string Cell(string text)
    {
        text = text.Replace("|", "\\|").Replace("\n", " ");
        return text.Length > 300 ? text[..300] + "…" : text;
    }

    private string EnvironmentTable()
    {
        var md = new StringBuilder("| Environment | |\n|---|---|\n");
        foreach (var (key, value) in Environment) md.AppendLine($"| {key} | {value} |");
        return md.ToString();
    }

    public JsonObject Json() => new()
    {
        ["status"] = Status,
        ["duration_seconds"] = Math.Round(Seconds, 1),
        ["error"] = Error, ["blocked"] = Blocked,
        ["environment"] = Environment.DeepClone(),
        ["cases"] = new JsonArray(Cases.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["name"] = c.Name, ["status"] = c.Status, ["detail"] = c.Detail,
            ["seconds"] = c.Seconds, ["evidence"] = c.Evidence?.DeepClone()
        }).ToArray()),
        ["log_errors"] = new JsonArray(LogErrors.Select(e => (JsonNode)new JsonObject
        {
            ["peer"] = e.Peer, ["line"] = e.Line, ["known_issue"] = e.Known?.Id
        }).ToArray()),
        ["evidence"] = Evidence.DeepClone(),
    };

    /// <summary>Writes report.md/json and report.zip (with logs and mod lists), with personal paths removed.</summary>
    public string Write(IEnumerable<Peer> peers)
    {
        var scrubber = Scrubber.ForCurrentUser();
        File.WriteAllText(Path.Combine(RunDir, "report.md"), scrubber.Apply(Markdown()));
        File.WriteAllText(Path.Combine(RunDir, "report.json"),
            scrubber.Apply(Json().ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })));
        var zipPath = Path.Combine(RunDir, "report.zip");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        void Add(string file, string name)
        {
            if (!File.Exists(file)) return;
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            writer.Write(scrubber.Apply(new StreamReader(reader).ReadToEnd()));
        }
        Add(Path.Combine(RunDir, "report.md"), "report.md");
        Add(Path.Combine(RunDir, "report.json"), "report.json");
        foreach (var peer in peers)
        {
            Add(peer.LogPath, peer.Role + ".log");
            Add(Path.Combine(peer.Profile, "Config", "ModsConfig.xml"), peer.Role + "-ModsConfig.xml");
        }
        return zipPath;
    }

    /// <summary>A prefilled "new issue" link; the body stays well under browsers' URL limits.</summary>
    public string IssueUrl()
    {
        var suite = (string?)Environment["suite"] is { } name && name != "core" ? $" ({name})" : "";
        var title = $"Live tests{suite} {Status}: {Environment["multiplayer"]} on {Environment["os"]}, DLC: {Environment["dlc"]}";
        var body = new StringBuilder()
            .AppendLine(CaseTable())
            .AppendLine(Error == null ? "" : "Stopped: " + Cell(Error))
            .AppendLine(EnvironmentTable())
            .AppendLine("<!-- Please drag report.zip from the results folder into this issue. -->")
            .ToString();
        body = Scrubber.ForCurrentUser().Apply(body);
        if (body.Length > 5000) body = body[..5000] + "\n…";
        return $"https://github.com/{IssueRepo}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }
}

/// <summary>Game logs contain the home folder and the OS user name; reports are meant to be shared.</summary>
internal sealed class Scrubber(string home, string user)
{
    public static Scrubber ForCurrentUser() =>
        new(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), System.Environment.UserName);

    public string Apply(string text)
    {
        if (home.Length > 1)
        {
            text = text.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
            // JSON escapes Windows backslashes.
            text = text.Replace(home.Replace("\\", "\\\\"), "~", StringComparison.OrdinalIgnoreCase);
        }
        // Short names would also match ordinary words.
        if (user.Length >= 4) text = text.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        return text;
    }
}
