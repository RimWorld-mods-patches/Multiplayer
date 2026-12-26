using System.Text.Json.Nodes;

namespace LiveTests.Runner;

internal static partial class Suites
{
    static partial void RegisterCasePack(List<SuiteDefinition> suites) => suites.Add(CoreSuite.Definition);
}

/// <summary>Multiplayer's own cases.</summary>
internal sealed class CoreSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : MultiplayerSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = Define("core", "Multiplayer's own cases", [],
        (h, c, t) => new CoreSuite(h, c, t));

    // The stockpile, pawn and map fixture of TestMod/CoreActions.cs.
    protected override string[] FixtureKeys =>
        ["map_id", "thing_id", "zone_id", "sequence", "stack_count", "allows_steel", "pawns", "generated_pawn", "second_map_id"];

    public override List<CaseResult> Cases { get; } =
    [
        new("MP01", "Host and direct join"),
        new("MP02", "Synchronized stockpile fixture"),
        new("MP03", "Host command reaches both peers"),
        new("MP04", "Client command reaches both peers"),
        new("MP05", "Stockpile hidden-filter cache reuse on both peers"),
        new("MP06", "Production stockpile filter synchronization in both directions"),
        new("MP07", "Resume, advance, pause and compare peers"),
        new("MP08", "Pawn generation and deterministic name hashes"),
        new("MP09", "Normal ritual setup and assignments"),
        new("MP10", "Psychic ritual setup and assignments"),
        new("MP11", "Save/reload preserves Multiplayer fixture and session state"),
        new("MP12", "Rejoin reconstructs the client and preserves fixtures"),
        new("MP13", "Independent map speeds and viewer counts"),
        new("MP14", "UI marker cleanup after an injected exception"),
        new("MP15", "Desync detector catches an intentional mismatch"),
        new("MP16", "Harmony 3 ritual hooks are installed for both widget types"),
        new("MP17", "Fresh connection replays commands since the join point"),
    ];

    public override async Task RunAsync()
    {
        await Step("MP01", () => Connect());
        await Step("MP02", async () =>
        {
            await host.InvokeAsync("setup stockpile", ct);
            return Arr(await WaitPair(p => I(p[0], "sequence") == 1 && I(p[0], "stack_count") == 17));
        });
        await Step("MP03", () => Increment(host, 2, 18));
        await Step("MP04", () => Increment(client, 3, 19));
        await Step("MP05", CheckCache);
        await Step("MP06", Filters);
        await Step("MP07", TimeControl);
        await Step("MP08", GeneratePawn);

        foreach (var (id, dlc) in new[] { ("MP09", Dlc.Ideology), ("MP10", Dlc.Anomaly) })
        {
            var result = Case(id);
            if (await Blocked(result, [dlc])) continue;
            result.Status = "NOT IMPLEMENTED";
            result.Detail = "the full ritual fixture is not written yet";
        }
        await Step("MP16", async () => Arr(await Both(p => p.EventAsync("ritual hooks", "ritual_hooks_checked", ct))));
        await Step("MP11", SaveReload);
        await Step("MP12", Rejoin);
        await Step("MP13", Maps);
        await Step("MP14", async () => Arr(await Both(p => p.EventAsync("marker cleanup", "markers_checked", ct))));
        await Step("MP17", Reconnect);
        // Intentional divergence must be the final case: later pair checks would be meaningless.
        await Step("MP15", Desync);
    }

    private async Task<JsonNode> Increment(Peer peer, int sequence, int count)
    {
        await peer.InvokeAsync("add stack", ct);
        return Arr(await WaitPair(p => I(p[0], "sequence") == sequence && I(p[0], "stack_count") == count));
    }

    private async Task<JsonNode> CheckCache() => Arr(await Both(p => p.EventAsync("stockpile cache", "cache_checked", ct)));

    private async Task<JsonNode> Filters()
    {
        await host.InvokeAsync("disallow steel", ct);
        var disallowed = await WaitPair(p => (bool?)p[0]["allows_steel"] == false);
        await CheckCache();
        await client.InvokeAsync("allow steel", ct);
        var allowed = await WaitPair(p => (bool?)p[0]["allows_steel"] == true);
        await CheckCache();
        return new JsonObject { ["disallowed"] = Arr(disallowed), ["allowed"] = Arr(allowed) };
    }

    private async Task<JsonNode> TimeControl()
    {
        var before = await WaitPair();
        await host.InvokeAsync("resume", ct);
        var advanced = await WaitPair(p => p.Select((v, i) => I(v, "game_tick") >= I(before[i], "game_tick") + 180).All(x => x));
        await host.InvokeAsync("pause", ct);
        // Equal ticks alone are no pause: two running games are at the same tick now and then.
        var paused = await WaitPair(p => p.All(MultiplayerAcceptance.Paused) && I(p[0], "game_tick") == I(p[1], "game_tick"));
        await Task.Delay(1000, ct);
        var stable = await WaitPair();
        if (paused.Select(v => I(v, "game_tick")).SequenceEqual(stable.Select(v => I(v, "game_tick"))) == false)
            throw new CaseFailure("Pause did not stop game ticks");
        // Requires an actual successful sync comparison, not only the absence of a desync flag.
        if (I(stable[1], "last_valid_tick") <= I(before[1], "last_valid_tick"))
            throw new CaseFailure("Client sync opinions did not advance");
        return new JsonObject { ["before"] = Arr(before), ["advanced"] = Arr(advanced), ["paused"] = Arr(stable) };
    }

    private async Task<JsonNode> GeneratePawn()
    {
        var before = await WaitPair();
        await host.InvokeAsync("generate pawn", ct);
        var pawns = before[0]["pawns"]!.AsArray().Count;
        return Arr(await WaitPair(p => p[0]["generated_pawn"] != null && p[0]["pawns"]!.AsArray().Count == pawns + 1));
    }

    private async Task<JsonNode> SaveReload()
    {
        var before = await WaitPair();
        await Both(p => p.EventAsync("arm reload", "reload_armed", ct));
        await host.InvokeAsync("save reload", ct);
        var after = await WaitPair(p => p.Select((v, i) => (bool?)v["reload_reconstructed"] == true
            && I(v, "snapshot_tick") > I(before[i], "snapshot_tick")).All(x => x), 90);
        var archives = await Both(p => p.EventAsync("save archive", "archive_saved", ct));
        foreach (var archive in archives)
        {
            var path = (string)archive["path"]!;
            if (!File.Exists(path) || new FileInfo(path).Length != (long)archive["bytes"]!)
                throw new CaseFailure("Multiplayer archive was not written: " + path);
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            if (zip.Entries.Count == 0)
                throw new CaseFailure("Empty Multiplayer save archive: " + path);
            foreach (var entry in zip.Entries)
            {
                // Reading every entry to the end verifies its CRC.
                using var stream = entry.Open();
                stream.CopyTo(Stream.Null);
            }
        }
        if (!FixturesEqual(before[0], after[0]))
            throw new CaseFailure("Save/reload changed the fixture");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after), ["reloads"] = Arr(archives) };
    }

    private async Task<JsonNode> Rejoin()
    {
        var before = await WaitPair();
        await client.InvokeAsync("rejoin", ct);
        var after = await WaitPair(p => (bool?)p[1]["rejoin_reconstructed"] == true
            && I(p[1], "last_valid_tick") >= I(before[1], "last_valid_tick"), 120);
        if (!FixturesEqual(before[0], after[0]))
            throw new CaseFailure("Rejoin changed the fixture");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    private async Task<JsonNode> Maps()
    {
        await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = "second", ["size"] = 75 }, ct, 120);
        var both = await WaitPair(p => I(p[0], "second_map_id") >= 0 && p.All(v => v["maps"]?.AsArray().Count == 2), 120);
        int first = I(both[0], "map_id"), second = I(both[0], "second_map_id");
        static JsonObject ById(JsonObject value, int id) =>
            value["maps"]!.AsArray().Select(m => m!.AsObject()).First(m => I(m, "id") == id);

        await client.RequestAsync("view", "view_requested", new JsonObject { ["map"] = "second" }, ct);
        var split = await WaitPair(p => p.All(v => I(ById(v, first), "viewers") == 1 && I(ById(v, second), "viewers") == 1));
        await host.InvokeAsync("resume first map", ct);
        var advancing = await WaitPair(p => p.Select((v, i) =>
            I(ById(v, first), "ticks") > I(ById(split[i], first), "ticks") + 120).All(x => x));
        await host.InvokeAsync("pause", ct);
        var paused = await WaitPair(p => p.All(v => v["maps"]!.AsArray().All(m => (string?)m!["speed"] == "Paused")));
        if (paused.Select((v, i) => I(ById(v, second), "ticks") != I(ById(split[i], second), "ticks")).Any(x => x))
            throw new CaseFailure("Paused second map advanced with the first map");
        await client.RequestAsync("view", "view_requested", new JsonObject { ["map_id"] = first }, ct);
        var together = await WaitPair(p => p.All(v => I(ById(v, first), "viewers") == 2 && I(ById(v, second), "viewers") == 0));
        return new JsonObject
        {
            ["split"] = Arr(split), ["advancing"] = Arr(advancing), ["paused"] = Arr(paused), ["together"] = Arr(together)
        };
    }

    private async Task<JsonNode> Reconnect()
    {
        var before = await WaitPair();
        await client.EventAsync("disconnect", "disconnected", ct);
        await Until(async () => (await host.SnapshotAsync(ct))["players"]!.AsArray().Count == 1, 30,
            "Server did not observe the client disconnect");
        await Until(async () => (bool?)(await client.SnapshotAsync(ct))["entry_scene"] == true, 30,
            "Client did not return to the main menu");
        await client.InvokeAsync("join", ct);
        var after = await WaitPair(p => I(p[1], "player_id") != I(before[1], "player_id")
            && p[1]["maps"]?.AsArray().Count == 2
            && p.All(v => v["maps"]!.AsArray().All(m => I(m!.AsObject(), "viewers") == (I(m.AsObject(), "id") == I(v, "map_id") ? 2 : 0))),
            120);
        if (!FixturesEqual(before[0], after[0]))
            throw new CaseFailure("Fresh connection lost fixture state");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    private async Task<JsonNode> Desync()
    {
        var before = await WaitPair();
        await client.EventAsync("inject desync", "desync_injected", ct);
        await host.InvokeAsync("resume", ct);
        JsonObject? detected = null;
        await Until(async () => (bool?)(detected = await client.SnapshotAsync(ct))["desynced"] == true, 45,
            "Intentional RNG mismatch was not detected");
        return new JsonObject { ["before"] = Arr(before), ["detected"] = detected!.DeepClone() };
    }
}
