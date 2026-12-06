using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Multiplayer.LiveTestsRunner;

/// <summary>One RimWorld process with its own profile, log and RIMAPI port.</summary>
internal sealed partial class Peer : IDisposable
{
    public const string Category = "Multiplayer live tests";
    public const string Assembly = "MultiplayerLiveTests";

    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false });
    private readonly Journal journal;
    private readonly JsonArray evidence;
    private Process? process;
    private JournalEntry? processEntry;

    public string Role { get; }
    public string LogPath { get; }
    public string RequestPath => Path.Combine(Profile, "request.json");
    public string Profile { get; }
    public int ApiPort { get; }
    private string BaseUrl => $"http://localhost:{ApiPort}";

    public Peer(string role, string runDir, Journal journal, JsonArray evidence)
    {
        Role = role;
        this.journal = journal;
        this.evidence = evidence;
        Profile = Path.Combine(runDir, "profiles", role);
        LogPath = Path.Combine(runDir, role + ".log");
        ApiPort = FreeTcpPort();
    }

    public void WriteProfile(GameInstall game, IEnumerable<string> activeMods, string rimApiFolder, int windowX)
    {
        var config = Path.Combine(Profile, "Config");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.Combine(Profile, "Saves"));
        new XDocument(new XElement("PrefsData",
            Fields(("volumeMaster", 0), ("volumeMusic", 0), ("volumeGame", 0), ("volumeAmbient", 0), ("volumeUI", 0),
                ("screenWidth", 1024), ("screenHeight", 768), ("windowPositionX", windowX), ("windowPositionY", 50),
                ("fullscreen", "False"), ("uiScale", 1), ("runInBackground", "True"), ("devMode", "True"),
                ("pauseOnError", "False"), ("openLogOnWarnings", "False"), ("resetModsConfigOnCrash", "False"))))
            .Save(Path.Combine(config, "Prefs.xml"));
        new XDocument(new XElement("ModsConfigData",
            new XElement("version", game.Version),
            new XElement("activeMods", activeMods.Select(id => new XElement("li", id))),
            // Known expansions suppress the new-expansion dialog on first start.
            new XElement("knownExpansions", game.Dlc.Select(d => new XElement("li", d.PackageId)))))
            .Save(Path.Combine(config, "ModsConfig.xml"));
        new XDocument(new XElement("SettingsBlock", new XElement("ModSettings", new XAttribute("Class", "RIMAPI.RIMAPI_Settings"),
            Fields(("serverIP", "localhost"), ("serverPort", ApiPort), ("enableLogging", "true"), ("loggingLevel", 1),
                ("enableCaching", "false"), ("cacheLogStatistics", "false")))))
            .Save(Path.Combine(config, $"Mod_{rimApiFolder}_RIMAPI_Mod.xml"));
    }

    private static IEnumerable<XElement> Fields(params (string Name, object Value)[] fields) =>
        fields.Select(f => new XElement(f.Name, f.Value));

    public void Launch(GameInstall game, string runDir, string username, bool quickTest)
    {
        // Current 1.7 builds ignore -logFile and log to stdout, so stdout becomes the log; older builds write here.
        string[] args =
        [
            "-savedatafolder=" + Profile, "-logFile", Path.ChangeExtension(LogPath, ".engine.log"), "-username=" + username,
            .. quickTest ? new[] { "-quicktest" } : []
        ];
        File.WriteAllText(Path.Combine(runDir, "steam_appid.txt"), GameInstall.SteamAppId);
        ProcessStartInfo info;
        if (OperatingSystem.IsWindows())
        {
            info = new ProcessStartInfo(game.Executable)
            {
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            logWriter = new StreamWriter(new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
                new UTF8Encoding(false)) { AutoFlush = true };
        }
        else
        {
            // The shell points stdout at the log and execs the game under the same PID, so the log keeps
            // filling after the runner exits (--keep-open) or dies; a pipe would close with the runner.
            info = new ProcessStartInfo("/bin/sh");
            foreach (var arg in new[] { "-c", "exec \"$0\" \"$@\" >\"$MPLIVETEST_LOG\" 2>&1", game.Executable }.Concat(args))
                info.ArgumentList.Add(arg);
            info.Environment["MPLIVETEST_LOG"] = LogPath;
        }
        info.WorkingDirectory = runDir;
        info.UseShellExecute = false;
        info.Environment["SteamAppId"] = GameInstall.SteamAppId;
        info.Environment["MPLIVETEST_REQUEST"] = RequestPath;
        process = new Process { StartInfo = info };
        if (logWriter != null)
        {
            process.OutputDataReceived += (_, e) => WriteLogLine(e.Data);
            process.ErrorDataReceived += (_, e) => WriteLogLine(e.Data);
        }
        if (!process.Start()) throw new SetupException("Could not start " + game.Executable);
        if (logWriter != null)
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        processEntry = new JournalEntry(EntryKind.Process, game.Executable, Pid: process.Id,
            StartTicks: Processes.StartTicks(process));
        journal.Add(processEntry);
    }

    private StreamWriter? logWriter;
    private readonly object logLock = new();

    private void WriteLogLine(string? line)
    {
        if (line == null) return;
        lock (logLock) logWriter?.WriteLine(line);
    }

    /// <summary>Asks the game to quit, then kills it after a grace period.</summary>
    public void Stop(TimeSpan grace)
    {
        if (process == null) return;
        if (!process.HasExited)
        {
            if (OperatingSystem.IsWindows()) process.CloseMainWindow();
            else _ = Kill(process.Id, 15 /* SIGTERM */);
            if (!process.WaitForExit(grace))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(10_000);
            }
        }
        // The parameterless wait also drains the redirected output into the log.
        process.WaitForExit();
        journal.Remove(processEntry!);
        process.Dispose();
        process = null;
        lock (logLock)
        {
            logWriter?.Dispose();
            logWriter = null;
        }
    }

    public void Dispose()
    {
        process?.Dispose();
        lock (logLock) logWriter?.Dispose();
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    public bool HasExited => process?.HasExited ?? true;

    public async Task WaitReadyAsync(bool playing, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (HasExited)
                throw new SetupException($"The {Role} game exited while loading. See {LogPath}");
            try
            {
                using var request = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, request.Token);
                var value = JsonNode.Parse(await Http.GetStringAsync(BaseUrl + "/api/v1/game/state", linked.Token));
                if ((bool?)value?["success"] == true &&
                    (!playing || (string?)value["data"]?["program_state"] == "Playing"))
                    return;
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException
                                          || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
            }
            if (DateTime.UtcNow >= deadline)
                throw new SetupException(playing
                    ? $"The {Role} game did not reach a playing colony in {timeout.TotalMinutes:0} minutes. See {LogPath}"
                    : $"RIMAPI on the {Role} game did not answer in {timeout.TotalMinutes:0} minutes. See {LogPath}");
            await Task.Delay(1000, ct);
        }
    }

    /// <summary>Invokes one exactly named test action. A POST is never retried: its outcome may be uncertain.</summary>
    public async Task InvokeAsync(string name, CancellationToken ct)
    {
        var fullName = "Live: " + name;
        // RIMAPI 1.12 does not URL-decode query strings, so filter on a value that needs no encoding.
        var listUrl = BaseUrl + "/api/v1/debug-actions/debug-actions?filter=" + Assembly;
        JsonNode? discovered;
        try
        {
            discovered = JsonNode.Parse(await Http.GetStringAsync(listUrl, ct));
        }
        catch (HttpRequestException e)
        {
            throw new InvalidOperationException($"Discovering '{fullName}' on {Role} failed: {e.Message}");
        }
        var matches = discovered?["actions"]?.AsArray()
            .Where(a => (string?)a?["name"] == fullName && (string?)a?["category"] == Category && (string?)a?["assembly"] == Assembly)
            .ToList() ?? [];
        if (matches.Count != 1)
            throw new InvalidOperationException($"Expected one '{fullName}' action on {Role}, found {matches.Count}");
        var action = matches[0]!;
        if ((bool?)action["is_runnable"] != true || string.IsNullOrEmpty((string?)action["id"]))
            throw new InvalidOperationException($"'{fullName}' is not runnable on {Role}");

        var runUrl = BaseUrl + "/api/v1/debug-actions/debug-actions/run?id=" + Uri.EscapeDataString((string)action["id"]!);
        JsonNode? result;
        try
        {
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync(runUrl, content, ct);
            result = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
        {
            throw new InvalidOperationException($"'{fullName}' on {Role}: outcome uncertain, not retried: {e.Message}");
        }
        evidence.Add((JsonNode)new JsonObject { ["peer"] = Role, ["action"] = name, ["result"] = result?.DeepClone() });
        if ((bool?)result?["success"] != true)
            throw new InvalidOperationException($"'{fullName}' failed on {Role}: {result?["error"] ?? result}");
    }

    /// <summary>Invokes an action and waits for the first new [MP-LIVE] event with the given phase.</summary>
    public async Task<JsonObject> EventAsync(string action, string phase, CancellationToken ct, int timeoutSeconds = 15)
    {
        var tail = new LogTail(LogPath);
        await InvokeAsync(action, ct);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while (true)
        {
            foreach (var line in tail.ReadNewLines())
            {
                var index = line.IndexOf(EventMarker, StringComparison.Ordinal);
                if (index < 0) continue;
                var value = JsonNode.Parse(line[(index + EventMarker.Length)..]);
                if ((string?)value?["phase"] != phase) continue;
                evidence.Add((JsonNode)new JsonObject { ["peer"] = Role, ["event"] = value.DeepClone() });
                return value["data"]!.AsObject();
            }
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"No fresh {phase} event from {Role}");
            await Task.Delay(100, ct);
        }
    }

    public Task<JsonObject> SnapshotAsync(CancellationToken ct) => EventAsync("snapshot", "snapshot", ct);

    /// <summary>Invokes one of the generic actions with its request, and waits for its event.</summary>
    public Task<JsonObject> RequestAsync(string action, string phase, JsonObject request, CancellationToken ct)
    {
        File.WriteAllText(RequestPath, request.ToJsonString());
        return EventAsync(action, phase, ct);
    }

    private const string EventMarker = "[MP-LIVE] ";

    public bool LogContains(string text)
    {
        if (!File.Exists(LogPath)) return false;
        // Shared read: the log is still open for writing.
        using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(stream).ReadToEnd().Contains(text);
    }

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static void RequireFreeUdpPort(int port)
    {
        try
        {
            using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        }
        catch (SocketException)
        {
            throw new SetupException($"UDP port {port} is in use. Close any running Multiplayer game or server and retry.");
        }
    }

    [GeneratedRegex(@"\x1b\[[0-9;]*m")]
    public static partial Regex Ansi();
}

/// <summary>Reads only lines appended after construction; a replaced or truncated log is an error.</summary>
internal sealed class LogTail
{
    private readonly string path;
    private long offset;
    private readonly long length;
    private byte[] pending = [];

    public LogTail(string path)
    {
        this.path = path;
        offset = length = File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    public List<string> ReadNewLines()
    {
        if (!File.Exists(path)) return [];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length < Math.Max(offset, length))
            throw new InvalidOperationException("Log replaced or truncated: " + path);
        stream.Seek(offset, SeekOrigin.Begin);
        var chunk = new byte[stream.Length - offset];
        stream.ReadExactly(chunk);
        offset += chunk.Length;
        // Split on bytes, so a multi-byte character cut by the writer is completed by the next read.
        var data = pending.Concat(chunk).ToArray();
        var end = Array.LastIndexOf(data, (byte)'\n');
        pending = data[(end + 1)..];
        if (end < 0) return [];
        return Encoding.UTF8.GetString(data, 0, end).Split('\n')
            .Select(l => Peer.Ansi().Replace(l.TrimEnd('\r'), "")).ToList();
    }
}
