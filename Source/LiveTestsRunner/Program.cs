using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

internal static class ExitCodes
{
    public const int Pass = 0, Fail = 1, Setup = 2, Interrupted = 3;
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var code = await RunAsync(args);
        if (StartedByDoubleClick())
        {
            Console.WriteLine("\nPress Enter to close this window.");
            Console.ReadLine();
        }
        return code;
    }

    // A console program started from Explorer gets its own window, which closes when it exits.
    private static bool StartedByDoubleClick() =>
        OperatingSystem.IsWindows() && !Console.IsInputRedirected && GetConsoleProcessList(new uint[2], 2) == 1;

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processList, uint count);

    private static async Task<int> RunAsync(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (SetupException e)
        {
            Console.Error.WriteLine(e.Message + "\n\n" + Options.Usage);
            return ExitCodes.Setup;
        }
        if (options.Help)
        {
            Console.WriteLine(Options.Usage);
            return ExitCodes.Pass;
        }

        using var cts = new CancellationTokenSource();
        void OnSignal(PosixSignalContext context)
        {
            // The first signal cancels and lets cleanup run; a second one terminates as usual.
            if (cts.IsCancellationRequested) return;
            context.Cancel = true;
            Console.Error.WriteLine("\nStopping and cleaning up... (press Ctrl+C again to quit at once)");
            cts.Cancel();
        }
        // SIGHUP also covers closing the console window on Windows.
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
        using var sighup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal);

        var workDir = Path.GetFullPath(options.WorkDir ?? DefaultWorkDir);
        try
        {
            using var _ = AcquireLock(workDir);
            var journal = new Journal(Path.Combine(workDir, "state", "journal.json"), Console.Out);
            // Undo whatever a crashed or killed run left behind before touching anything.
            journal.Replay();
            if (options.Command == "cleanup")
            {
                var game = GameInstall.Locate(options.Game);
                var stager = new ModStager(game.ModsDir, journal, Console.Out);
                stager.SweepStaleLinks();
                stager.RemoveEmptyParkDir();
                Console.WriteLine("Clean.");
                return ExitCodes.Pass;
            }
            return await new Run(options, workDir, journal).ExecuteAsync(cts.Token);
        }
        catch (SetupException e)
        {
            Console.Error.WriteLine("Setup error: " + e.Message);
            return ExitCodes.Setup;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Console.Error.WriteLine("Interrupted.");
            return ExitCodes.Interrupted;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Unexpected error: " + (options.Verbose ? e.ToString() : e.Message + " (use --verbose for details)"));
            return ExitCodes.Fail;
        }
    }

    // Replaying the journal of a run that is still going would kill its games.
    private static FileStream AcquireLock(string workDir)
    {
        var path = Path.Combine(workDir, "state", "lock");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new SetupException("Another live-test run is using " + workDir + ". Wait for it or stop it first.");
        }
    }

    // A per-user folder, so a runner started from Downloads does not scatter folders around it.
    private static string DefaultWorkDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "multiplayer-livetests");

    internal static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
}

internal sealed class Run(Options options, string workDir, Journal journal)
{
    private const int MultiplayerPort = 30512; // Hardcoded in the test mod's host and join actions.
    private static readonly string[] DlcOrder = ["royalty", "ideology", "biotech", "anomaly", "odyssey"];

    public async Task<int> ExecuteAsync(CancellationToken ct)
    {
        var started = Stopwatch.StartNew();
        var game = GameInstall.Locate(options.Game);
        var dlc = options.SelectDlc(game.Dlc)
            .OrderBy(d => Array.IndexOf(DlcOrder, d.PackageId.Split('.').Last()) is var i && i < 0 ? 99 : i).ToList();
        var bundle = Bundle.Extract(workDir);
        var multiplayer = RequireMod(options.Multiplayer, bundle, "Multiplayer", "rwmt.multiplayer", "--multiplayer");
        var testMod = RequireMod(options.TestMod, bundle, "MultiplayerLiveTests", "rwmt.multiplayer.livetests", "--test-mod");
        var extraMods = options.Mods
            .Select(path => ModFolder.Read(FsLinks.Normalize(path)) ?? throw new SetupException($"--mod {path} is not a mod folder (no About/About.xml)."))
            .ToList();
        if (options.Suite == "vanilla-expanded")
        {
            var missing = VanillaExpandedSuite.RequiredMods.Where(r => extraMods.All(m => m.PackageId != r.PackageId)).ToList();
            if (missing.Count > 0)
                throw new SetupException("The vanilla-expanded suite needs " + string.Join(", ", missing.Select(r => r.Name))
                    + ". Pass each mod folder with --mod, in load order.");
        }
        Peer.RequireFreeUdpPort(MultiplayerPort);

        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("multiplayer-livetests/" + Program.Version.Split('+')[0]);
        var cache = Path.Combine(workDir, "cache");
        var rimApi = await Downloads.EnsureAsync(Downloads.RimApi, bundle, cache, http, ct);
        var debugActions = await Downloads.EnsureAsync(Downloads.DebugActions, bundle, cache, http, ct);
        var stager = new ModStager(game.ModsDir, journal, Console.Out);
        stager.SweepStaleLinks();
        var harmonyFolder = stager.FindInstalled(Downloads.Harmony.PackageId);
        var harmonyDownload = harmonyFolder == null ? await Downloads.EnsureAsync(Downloads.Harmony, bundle, cache, http, ct) : null;

        var runDir = Path.Combine(workDir, "results", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(runDir);
        var evidence = new JsonArray();
        using var host = new Peer("host", runDir, journal, evidence);
        using var client = new Peer("client", runDir, journal, evidence);
        Report? report = null;
        try
        {
            harmonyFolder ??= stager.Stage(harmonyDownload!, "harmony");
            stager.Stage(multiplayer, "multiplayer");
            foreach (var mod in extraMods) stager.Stage(mod, "mod-" + mod.PackageId);
            var rimApiFolder = stager.Stage(rimApi, "rimapi");
            stager.Stage(debugActions, "debugactions");
            stager.Stage(testMod, "testmod");

            string[] active =
            [
                Downloads.Harmony.PackageId, "ludeon.rimworld", .. dlc.Select(d => d.PackageId),
                multiplayer.PackageId, .. extraMods.Select(m => m.PackageId), rimApi.PackageId, debugActions.PackageId, testMod.PackageId
            ];
            host.WriteProfile(game, active, rimApiFolder, windowX: 30);
            client.WriteProfile(game, active, rimApiFolder, windowX: 1080);

            report = new Report
            {
                RunDir = runDir,
                Cases = [],
                Evidence = evidence,
                Environment = new JsonObject
                {
                    ["multiplayer"] = $"{multiplayer.Name} {multiplayer.Version}".Trim(),
                    ["suite"] = options.Suite,
                    ["os"] = $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}",
                    ["game"] = game.Version,
                    ["dlc"] = dlc.Count == 0 ? "none" : string.Join(", ", dlc.Select(d => d.FolderName)),
                    ["mods"] = extraMods.Count == 0 ? "none" : string.Join(", ", extraMods.Select(m => $"{m.Name} {m.Version}".Trim())),
                    ["harmony"] = ModFolder.Read(Path.Combine(game.ModsDir, harmonyFolder))?.Version ?? harmonyFolder,
                    ["rimapi"] = rimApi.Version,
                    ["runner"] = Program.Version,
                    // The test mod's LongEventDisplayPatch; players' games still wait for the loading window.
                    ["long_events"] = "run without waiting for the loading window",
                },
            };

            Console.WriteLine($"Starting two RimWorld {game.Version} games (muted, about 1-3 minutes)...");
            host.Launch(game, runDir, "MPLiveHost", quickTest: true);
            client.Launch(game, runDir, "MPLiveClient", quickTest: false);
            await host.WaitReadyAsync(playing: true, TimeSpan.FromMinutes(6), ct);
            await client.WaitReadyAsync(playing: false, TimeSpan.FromMinutes(6), ct);
            foreach (var peer in new[] { host, client })
                if (!peer.LogContains("[MP-LIVE] registered"))
                    throw new SetupException($"The test mod did not load in the {peer.Role} game. See {peer.LogPath}");

            SuiteBase suite = options.Suite == "vanilla-expanded"
                ? new VanillaExpandedSuite(host, client, ct)
                : new CoreSuite(host, client, ct);
            report.Cases.AddRange(suite.Cases);
            try
            {
                await suite.RunAsync();
            }
            catch (CaseFailure e)
            {
                report.Error = e.Message;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                report.Interrupted = true;
            }
        }
        finally
        {
            if (options.KeepOpen && !ct.IsCancellationRequested)
                Console.WriteLine("Games left running. Close them and run `multiplayer-livetests cleanup` when done.");
            else
            {
                var grace = TimeSpan.FromSeconds(ct.IsCancellationRequested ? 2 : 10);
                host.Stop(grace);
                client.Stop(grace);
                journal.Replay();
                stager.RemoveEmptyParkDir();
            }
        }

        report.Seconds = started.Elapsed.TotalSeconds;
        report.CollectLogErrors([host, client], KnownIssue.LoadEmbedded());
        var zip = report.Write([host, client]);
        Console.WriteLine();
        Console.WriteLine($"Result: {report.Status}");
        if (report.Error != null) Console.WriteLine(report.Error);
        foreach (var error in report.LogErrors.Where(e => e.Known == null).Take(5))
            Console.WriteLine($"Log error [{error.Peer}]: {error.Line}");
        Console.WriteLine($"Results: {runDir}");
        Console.WriteLine($"Send this run: open the link below, then drag {zip} into the issue.");
        Console.WriteLine(report.IssueUrl());
        if (!options.NoOpen)
        {
            Open(runDir);
            Open(report.IssueUrl());
        }
        return report.Status switch
        {
            "PASS" => ExitCodes.Pass,
            "INTERRUPTED" => ExitCodes.Interrupted,
            _ => ExitCodes.Fail,
        };
    }

    private static ModFolder RequireMod(string? path, Bundle? bundle, string bundledName, string packageId, string flag)
    {
        path ??= bundle != null
            ? Path.Combine(bundle.Dir, "mods", bundledName)
            : throw new SetupException($"This build has no bundled mods. Pass {flag} <folder>.");
        var mod = ModFolder.Read(path) ?? throw new SetupException($"No mod at {path}.");
        if (mod.PackageId != packageId)
            throw new SetupException($"{path} is {mod.PackageId}, expected {packageId}.");
        return mod;
    }

    /// <summary>Opens a folder or URL with the desktop's default handler.</summary>
    private static void Open(string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            else
                Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [target]))?.Dispose();
        }
        catch (Exception)
        {
            // Only a convenience.
        }
    }
}
