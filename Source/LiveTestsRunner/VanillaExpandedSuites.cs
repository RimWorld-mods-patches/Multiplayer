using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Multiplayer.LiveTestsRunner;

// Vanilla Expanded content mods, which run on Vanilla Expanded Framework. The framework's own suite is in
// VanillaExpandedFrameworkSuite.cs.

/// <summary>VFE Security: the deploy and submerge buttons of its concealed barrier, which compat syncs per building.</summary>
internal sealed class VfeSecuritySuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vfe-security", "Vanilla Furniture Expanded - Security concealed barrier",
        [VanillaExpandedFramework,
            new("vanillaexpanded.vfesecurity", "Vanilla Furniture Expanded - Security",
                "https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Security"), Compat],
        (h, c, t) => new VfeSecuritySuite(h, c, t));

    // The barrier's cooldown between transitions, from its def.
    private const int CooldownTicks = 10 * 60;

    protected override string Prefix => "VFES";
    protected override string[] CompatFor => ["vanillaexpanded.vfesecurity"];

    // Saved only when false.
    private static bool Powered(XElement barrier) => Value(barrier, "powerOn") == null;
    private static bool Submerged(XElement barrier) => Value(barrier, "submerged") == "True";

    // Ready for the next transition: powered and past the cooldown.
    private Task<JsonObject[]> UntilReady() =>
        RunUntil(i => Powered(Thing(i)) && (int)i["tick"]! - int.Parse(Value(Thing(i), "lastUsedTick") ?? "0") >= CooldownTicks);

    private static XElement Thing(JsonObject inspected) => XElement.Parse((string)inspected["things"]!["barrier"]!["saved"]!);

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Concealed barrier with a charged battery", async () =>
            new JsonObject { ["spawned"] = await SpawnPowered(("barrier", "VFES_ConcealedBarrier")), ["ready"] = Arr(await UntilReady()) }),
        // The mod's own action transitions every selected barrier, and compat makes the synced call act on the one
        // pressed: without the sync, only the presser's barrier goes down.
        new("Client submerges it", async () =>
        {
            await PressLabel(client, "barrier", "VFES_Submerge");
            var running = await RunUntilThings(t => Submerged(t["barrier"]));
            var paused = await WaitThings(t => Submerged(t["barrier"]));
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
        new("Host deploys it after the cooldown", async () =>
        {
            await UntilReady();
            await PressLabel(host, "barrier", "VFES_Deploy");
            var running = await RunUntilThings(t => !Submerged(t["barrier"]));
            var paused = await WaitThings(t => !Submerged(t["barrier"]));
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
        new("Save/reload keeps a submerged barrier", async () =>
        {
            await UntilReady();
            await PressLabel(client, "barrier", "VFES_Submerge");
            await RunUntilThings(t => Submerged(t["barrier"]));
            return await SaveReloadKeeps(("barrier", "submerged"), ("barrier", "lastUsedTick"));
        }),
    ];
}
