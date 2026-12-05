using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

/// <summary>
/// Pipe system buttons from Vanilla Expanded Framework, through Multiplayer Compatibility. Each button is pressed on
/// one peer from the interface; both peers must then save identical buildings.
/// </summary>
internal sealed class VanillaExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : SuiteBase(hostPeer, clientPeer, token)
{
    public static readonly (string PackageId, string Name)[] RequiredMods =
    [
        ("oskarpotocki.vanillafactionsexpanded.core", "Vanilla Expanded Framework"),
        ("vanillaexpanded.vchemfuele", "Vanilla Chemfuel Expanded"),
        ("rwmt.multiplayercompatibility", "Multiplayer Compatibility"),
    ];

    public override List<CaseResult> Cases { get; } =
    [
        new("VE01", "Host and direct join"),
        new("VE02", "Multiplayer Compatibility patches Vanilla Expanded Framework on both peers"),
        new("VE03", "Synchronized chemfuel tank and tap"),
        new("VE04", "Client toggles tank extraction"),
        new("VE05", "Tap output stack buttons from both peers"),
        new("VE06", "Save/reload keeps the pipe buildings' state"),
    ];

    public override async Task RunAsync()
    {
        await Step("VE01", Connect);
        await Step("VE02", () =>
        {
            const string line = "MPCompat :: Initialized compatibility for oskarpotocki.vanillafactionsexpanded.core";
            foreach (var peer in Peers)
                if (!peer.LogContains(line))
                    throw new CaseFailure($"Multiplayer Compatibility did not initialize for the framework on {peer.Role}");
            return Task.FromResult<JsonNode>(new JsonObject { ["log_line"] = line });
        });
        await Step("VE03", async () =>
        {
            await host.InvokeAsync("VE spawn pipe buildings", ct);
            return Arr(await WaitVe(v => (bool?)v["tank_spawned"] == true && (bool?)v["tap_spawned"] == true
                && (bool?)v["marked_for_extract"] == false));
        });
        await Step("VE04", async () =>
        {
            await client.InvokeAsync("VE toggle tank extraction", ct);
            return Arr(await WaitVe(v => (bool?)v["marked_for_extract"] == true));
        });
        await Step("VE05", async () =>
        {
            var start = I((await WaitVe())[0], "max_output_stack");
            await host.InvokeAsync("VE tap plus 10", ct);
            var plus = await WaitVe(v => I(v, "max_output_stack") == start + 10);
            await client.InvokeAsync("VE tap minus 1", ct);
            var minus = await WaitVe(v => I(v, "max_output_stack") == start + 9);
            return new JsonObject { ["plus_10"] = Arr(plus), ["minus_1"] = Arr(minus) };
        });
        await Step("VE06", async () =>
        {
            var before = await WaitVe();
            await host.InvokeAsync("pause", ct);
            await Both(p => p.EventAsync("arm reload", "reload_armed", ct));
            await host.InvokeAsync("save reload", ct);
            await WaitPair(p => p.All(v => (bool?)v["reload_reconstructed"] == true), 90);
            var after = await WaitVe();
            foreach (var key in new[] { "tank_id", "tap_id", "marked_for_extract", "max_output_stack" })
                if (!JsonNode.DeepEquals(before[0][key], after[0][key]))
                    throw new CaseFailure($"Save/reload changed {key}: {before[0][key]} -> {after[0][key]}");
            return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
        });
    }

    // The saved XML is long; name it rather than print it.
    private static string Differences(JsonObject host, JsonObject client) => string.Join(", ", host
        .Where(p => !JsonNode.DeepEquals(p.Value, client[p.Key]))
        .Select(p => p.Key.EndsWith("_saved") ? p.Key : $"{p.Key} host {p.Value?.ToJsonString()} client {client[p.Key]?.ToJsonString()}"));

    /// <summary>Waits until both peers are healthy and report identical pipe buildings that meet the condition.</summary>
    private async Task<JsonObject[]> WaitVe(Func<JsonObject, bool>? condition = null, int timeoutSeconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            await WaitPair(timeoutSeconds: timeoutSeconds);
            var pair = new[] { await host.EventAsync("VE snapshot", "ve_snapshot", ct), await client.EventAsync("VE snapshot", "ve_snapshot", ct) };
            string last;
            if (!JsonNode.DeepEquals(pair[0], pair[1]))
                last = "pipe buildings differ: " + Differences(pair[0], pair[1]);
            else if (condition == null || condition(pair[0]))
                return pair;
            else
                last = "condition not met: " + Acceptance.Show(pair);
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Peers did not converge: " + last);
            await Task.Delay(500, ct);
        }
    }
}
