using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Multiplayer.LiveTestsRunner;

/// <param name="Source">Where a tester gets it, shown when it is missing.</param>
internal sealed record ModRequirement(string PackageId, string Name, string Source);

/// <summary>A named suite and the mods it needs, in load order after Multiplayer.</summary>
internal sealed record SuiteDefinition(string Name, string Description, ModRequirement[] Mods,
    Func<Peer, Peer, CancellationToken, SuiteBase> Create);

/// <summary>
/// A case of a compatibility suite: its name, what it does, and the DLC it needs. Without one of them active the case is
/// BLOCKED rather than run, and the run can still pass. A later case that uses what a DLC case set up must name that
/// DLC too.
/// </summary>
internal sealed record ModCase(string Name, Func<Task<JsonNode>> Run, params Dlc[] Needs);

/// <summary>
/// Multiplayer Compatibility against one mod. Every suite starts by joining and checking that compat initialized for
/// the mod on both peers; its own cases then press the mod's buttons on one peer and compare the named things on both.
/// Any error compat logs while patching fails the run through the log check.
/// </summary>
internal abstract class CompatSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : SuiteBase(hostPeer, clientPeer, token)
{
    public static readonly ModRequirement Compat = new("rwmt.multiplayercompatibility", "Multiplayer Compatibility",
        "https://github.com/rwmt/Multiplayer-Compatibility");

    public static readonly ModRequirement HugsLib = new("unlimitedhugs.hugslib", "HugsLib",
        "1.7 port: https://github.com/UnlimitedHugs/RimworldHugsLib/pull/118");

    public static readonly ModRequirement VanillaExpandedFramework = new("oskarpotocki.vanillafactionsexpanded.core",
        "Vanilla Expanded Framework", "https://github.com/Vanilla-Expanded/VanillaExpandedFramework");

    /// <summary>A Vanilla Expanded mod, from the Vanilla-Expanded GitHub organization.</summary>
    public static ModRequirement VanillaExpanded(string packageId, string name, string repository) =>
        new(packageId, name, "https://github.com/Vanilla-Expanded/" + repository);

    private List<CaseResult>? cases;
    private List<ModCase>? modCases;

    /// <summary>Case ID prefix, such as VEF.</summary>
    protected abstract string Prefix { get; }

    /// <summary>Package IDs compat must report "Initialized compatibility for".</summary>
    protected abstract string[] CompatFor { get; }

    protected abstract IEnumerable<ModCase> ModCases();

    /// <summary>Window types whose open count each peer reports, and the peers must agree on.</summary>
    protected virtual string[] Windows => [];

    private List<ModCase> AllCases => modCases ??=
    [
        new("Host and direct join", Connect),
        new("Multiplayer Compatibility initializes on both peers", CompatInitialized),
        .. ModCases(),
    ];

    public override List<CaseResult> Cases => cases ??=
        AllCases.Select((c, i) => new CaseResult($"{Prefix}{i + 1:00}", c.Name)).ToList();

    public override async Task RunAsync()
    {
        for (var i = 0; i < AllCases.Count; i++)
            await Step(Cases[i].Id, AllCases[i].Run, AllCases[i].Needs);
    }

    private Task<JsonNode> CompatInitialized()
    {
        var lines = CompatFor.Select(id => "MPCompat :: Initialized compatibility for " + id.ToLowerInvariant()).ToList();
        foreach (var peer in Peers)
            foreach (var line in lines)
                if (!peer.LogContains(line))
                    throw new CaseFailure($"No \"{line}\" on {peer.Role}");
        return Task.FromResult<JsonNode>(new JsonArray(lines.Select(l => (JsonNode)l).ToArray()));
    }

    /// <summary>Spawns player-owned buildings on the host through a synchronized command.</summary>
    protected Task<JsonNode> Spawn(params (string Name, string Def)[] things) => Spawn(false, things);

    /// <summary>Spawns construction frames with all materials delivered.</summary>
    protected Task<JsonNode> SpawnFrames(params (string Name, string Def)[] things) => Spawn(true, things);

    /// <summary>Spawns forbidden items.</summary>
    protected Task<JsonNode> SpawnForbidden(params (string Name, string Def)[] things) => Spawn(false, things, forbidden: true);

    /// <summary>Spawns buildings, each with a charged battery next to it; they are powered once the game runs.</summary>
    protected Task<JsonNode> SpawnPowered(params (string Name, string Def)[] things) => Spawn(false, things, powered: true);

    /// <summary>Spawns a building on a floor laid first, for buildings that need one, such as factory floor.</summary>
    protected Task<JsonNode> SpawnOnFloor(string floor, bool powered, params (string Name, string Def)[] things) =>
        Spawn(false, things, powered: powered, floor: floor);

    private async Task<JsonNode> Spawn(bool frame, (string Name, string Def)[] things, bool forbidden = false, bool powered = false,
        string? floor = null)
    {
        foreach (var (name, def) in things)
            await host.RequestAsync("spawn", "spawned", new JsonObject
            {
                ["name"] = name, ["def"] = def, ["frame"] = frame, ["forbidden"] = forbidden, ["powered"] = powered, ["floor"] = floor,
            }, ct);
        return Arr(await WaitInspect(i => things.All(x => Spawned(i, x.Name))));
    }

    /// <summary>Presses the command a comp keeps in a field.</summary>
    protected Task PressField(Peer peer, string thing, string comp, string field) =>
        peer.RequestAsync("press", "pressed", new JsonObject { ["thing"] = thing, ["comp"] = comp, ["field"] = field }, ct);

    /// <summary>Presses the gizmo labelled with the translation of a key.</summary>
    protected Task PressLabel(Peer peer, string thing, string labelKey) =>
        peer.RequestAsync("press", "pressed", new JsonObject { ["thing"] = thing, ["label_key"] = labelKey }, ct);

    /// <summary>Finishes research projects on both peers.</summary>
    protected async Task<JsonNode> Research(params string[] projects)
    {
        foreach (var project in projects)
            await host.RequestAsync("research", "researched", new JsonObject { ["research"] = new JsonArray(project) }, ct);
        return Arr(await WaitInspect());
    }

    /// <summary>Gives a name to an existing thing on both peers: "colonist", or "apparel" worn by another named thing.</summary>
    protected async Task<JsonNode> Name(string name, string pick, string? of = null)
    {
        await host.RequestAsync("name", "named", new JsonObject { ["name"] = name, ["pick"] = pick, ["of"] = of }, ct);
        return Arr(await WaitInspect(i => i["things"]?[name] is not null));
    }

    /// <summary>Spawns a factionless pawn near the colony on the host, unconscious when downed.</summary>
    protected async Task<JsonNode> SpawnPawn(string name, string kind, bool downed = false)
    {
        await host.RequestAsync("spawn pawn", "spawned", new JsonObject { ["name"] = name, ["kind"] = kind, ["downed"] = downed }, ct);
        return Arr(await WaitInspect(i => Spawned(i, name)));
    }

    /// <summary>
    /// Calls a mod method from the interface of one peer, as its UI would; with chooseOption, also chooses the float
    /// menu option the method returns.
    /// </summary>
    /// <param name="on">A named thing, or "window" for the open window of the type, to call the method on.</param>
    /// <param name="optionKey">With several options, the label key of the one to choose.</param>
    /// <param name="closeWindow">Closes the window afterwards, as its confirm button does.</param>
    protected Task Invoke(Peer peer, string type, string method, string[]? args = null, string? select = null,
        bool newInstance = false, bool chooseOption = false, string? on = null, string? optionKey = null, bool closeWindow = false) =>
        peer.RequestAsync("invoke", "invoked", new JsonObject
        {
            ["type"] = type, ["method"] = method, ["new"] = newInstance, ["select"] = select, ["choose_option"] = chooseOption,
            ["on"] = on, ["option_key"] = optionKey, ["close_window"] = closeWindow,
            ["args"] = new JsonArray((args ?? []).Select(a => (JsonNode)a).ToArray()),
        }, ct);

    /// <summary>
    /// Draws a named thing's gizmo of this type on one peer, in a real OnGUI event, and changes a field of "on"
    /// ("thing" or "comp:Type") while it draws, as its slider or list would.
    /// </summary>
    protected Task<JsonObject> GuiGizmo(Peer peer, string thing, string gizmo, string on, string field, JsonNode value) =>
        Gui(peer, new JsonObject
        {
            ["target"] = "gizmo", ["thing"] = thing, ["gizmo"] = gizmo, ["on"] = on, ["field"] = field, ["value"] = value,
        });

    /// <summary>Changes a field of the open window of this type on one peer while it draws.</summary>
    protected Task<JsonObject> GuiWindow(Peer peer, string window, string field, JsonNode value) =>
        Gui(peer, new JsonObject
        {
            ["target"] = "window", ["window"] = window, ["on"] = "window", ["field"] = field, ["value"] = value,
        });

    private async Task<JsonObject> Gui(Peer peer, JsonObject request)
    {
        try
        {
            return await peer.RequestAsync("gui", "gui_set", request, ct);
        }
        catch (TimeoutException)
        {
            var status = await peer.EventAsync("gui status", "gui_status", ct);
            // RimWorld 1.7's engine runs no OnGUI for a covered or hidden game window.
            if ((int?)status["events"] == 0)
                throw new CaseBlocked($"the {peer.Role} game ran no OnGUI: its window was covered or minimized, "
                    + "and RimWorld 1.7 draws no UI for a window that is not shown. Keep both game windows visible");
            throw new CaseFailure($"{peer.Role} did not make the change: {status.ToJsonString()}");
        }
    }

    /// <summary>Uses a designator from one peer, on a named thing's cell or on the first cell it accepts.</summary>
    protected Task Designate(Peer peer, string type, JsonObject? fields = null, string? at = null) =>
        peer.RequestAsync("designate", "designated", new JsonObject { ["type"] = type, ["fields"] = fields ?? [], ["at"] = at }, ct);

    /// <summary>Runs the game at normal speed until the condition holds on both peers, then pauses.</summary>
    protected async Task<JsonObject[]> RunUntil(Func<JsonObject, bool> condition, string[]? count = null, int timeoutSeconds = 120)
    {
        await host.InvokeAsync("resume", ct);
        try
        {
            return await WaitInspect(condition, count, timeoutSeconds, allowRunning: true);
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }
    }

    /// <summary>As RunUntil, with the condition on the named things' saved XML.</summary>
    protected Task<JsonObject[]> RunUntilThings(Func<Dictionary<string, XElement>, bool> condition, int timeoutSeconds = 120) =>
        RunUntil(i => condition(Saved(i)), timeoutSeconds: timeoutSeconds);

    /// <summary>
    /// Waits until both peers are healthy and report identical named things, thing counts, areas and designations,
    /// and the condition holds on the host's report. While the game runs, the two reports are taken at different
    /// ticks, so only the condition is checked; the paused state is compared afterwards.
    /// </summary>
    protected async Task<JsonObject[]> WaitInspect(Func<JsonObject, bool>? condition = null, string[]? count = null,
        int timeoutSeconds = 60, bool allowRunning = false)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var request = new JsonObject
        {
            ["count"] = new JsonArray((count ?? []).Select(c => (JsonNode)c).ToArray()),
            ["windows"] = new JsonArray(Windows.Select(w => (JsonNode)w).ToArray()),
        };
        while (true)
        {
            if (!allowRunning) await WaitPair(timeoutSeconds: timeoutSeconds);
            var pair = new[]
            {
                await host.RequestAsync("inspect", "inspected", request, ct), await client.RequestAsync("inspect", "inspected", request, ct),
            };
            string last;
            if (!allowRunning && !JsonNode.DeepEquals(pair[0], pair[1]))
                last = "peers differ: " + Differences(pair[0], pair[1]);
            else if (condition == null || condition(pair[0]) && (!allowRunning || condition(pair[1])))
                return pair;
            else
                last = "condition not met: " + Summary(pair[0]);
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Peers did not converge: " + last);
            await Task.Delay(500, ct);
        }
    }

    /// <summary>As WaitInspect, with the condition on the named things' saved XML.</summary>
    protected Task<JsonObject[]> WaitThings(Func<Dictionary<string, XElement>, bool>? condition = null, int timeoutSeconds = 60) =>
        WaitInspect(condition == null ? null : i => condition(Saved(i)), timeoutSeconds: timeoutSeconds);

    protected static bool Spawned(JsonObject inspected, string name) => (bool?)inspected["things"]?[name]?["spawned"] == true;

    protected static int Count(JsonObject inspected, string group, string key) => (int?)inspected[group]?[key] ?? 0;

    /// <summary>A named pawn's hair, hair colour and beard.</summary>
    protected static string? Style(JsonObject inspected, string name) => (string?)inspected["things"]?[name]?["style"];

    /// <summary>The named things' saved XML, once both peers agree on it.</summary>
    protected async Task<Dictionary<string, XElement>> Things() => Saved((await WaitThings())[0]);

    /// <summary>Saves and reloads through Multiplayer's join point; the given saved values must survive.</summary>
    protected async Task<JsonNode> SaveReloadKeeps(params (string Thing, string Element)[] values)
    {
        var before = await WaitThings();
        await host.InvokeAsync("pause", ct);
        await Both(p => p.EventAsync("arm reload", "reload_armed", ct));
        await host.InvokeAsync("save reload", ct);
        await WaitPair(p => p.All(v => (bool?)v["reload_reconstructed"] == true), 90);
        var after = await WaitThings();
        var (b, a) = (Saved(before[0]), Saved(after[0]));
        foreach (var (thing, element) in values)
            if (Value(b[thing], element) != Value(a[thing], element))
                throw new CaseFailure($"Save/reload changed {thing} {element}: {Value(b[thing], element)} -> {Value(a[thing], element)}");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    /// <summary>The first saved element with this name, anywhere in the thing; null when absent.</summary>
    protected static string? Value(XElement saved, string element) =>
        saved.Descendants().FirstOrDefault(e => e.Name.LocalName == element)?.Value;

    private static Dictionary<string, XElement> Saved(JsonObject inspected) =>
        inspected["things"]!.AsObject()
            .Where(p => (bool?)p.Value!["spawned"] == true && p.Value["saved"] is not null)
            .ToDictionary(p => p.Key, p => XElement.Parse((string)p.Value!["saved"]!));

    // The saved XML is long; name what differs rather than print it.
    private static string Differences(JsonObject host, JsonObject client)
    {
        var parts = new List<string>();
        foreach (var group in new[] { "counts", "areas", "designations", "windows" })
            if (!JsonNode.DeepEquals(host[group], client[group]))
                parts.Add($"{group} host {host[group]?.ToJsonString()} client {client[group]?.ToJsonString()}");
        var (h, c) = (Saved(host), Saved(client));
        foreach (var n in h.Keys.Union(c.Keys).Order())
        {
            if (!h.TryGetValue(n, out var hx) || !c.TryGetValue(n, out var cx)) { parts.Add($"{n} exists on one peer only"); continue; }
            var diffs = hx.Descendants().Where(e => !e.HasElements)
                .Select(e => (e.Name.LocalName, Host: e.Value, Client: Value(cx, e.Name.LocalName)))
                .Where(d => d.Host != d.Client).Take(5).Select(d => $"{d.LocalName} host {d.Host} client {d.Client}").ToList();
            if (diffs.Count > 0 || !XNode.DeepEquals(hx, cx)) parts.Add($"{n}: " + string.Join(", ", diffs.DefaultIfEmpty("saved XML differs")));
        }
        foreach (var n in host["things"]!.AsObject().Select(p => p.Key))
        {
            if (!JsonNode.DeepEquals(host["things"]![n]!["spawned"], client["things"]?[n]?["spawned"]))
                parts.Add($"{n} spawned on one peer only");
            if (Style(host, n) != Style(client, n))
                parts.Add($"{n} style host {Style(host, n)} client {Style(client, n)}");
        }
        return parts.Count == 0 ? "reports differ" : string.Join("; ", parts);
    }

    private static string Summary(JsonObject inspected)
    {
        var text = $"tick {inspected["tick"]}, colonists {inspected["colonists"]?.ToJsonString()}; "
            + string.Join("; ", Saved(inspected).Select(p => $"{p.Key}: {Shorten(p.Value)}"))
            + $" counts {inspected["counts"]?.ToJsonString()} areas {inspected["areas"]?.ToJsonString()} designations {inspected["designations"]?.ToJsonString()}"
            + $" windows {inspected["windows"]?.ToJsonString()} styles "
            + string.Join(", ", inspected["things"]!.AsObject().Where(p => p.Value?["style"] != null).Select(p => $"{p.Key}: {p.Value!["style"]}"));
        return text.Length > 1200 ? text[..1200] + "…" : text;
    }

    private static string Shorten(XElement saved)
    {
        var text = string.Join(" ", saved.Descendants().Where(e => !e.HasElements).Select(e => $"{e.Name.LocalName}={e.Value}"));
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
