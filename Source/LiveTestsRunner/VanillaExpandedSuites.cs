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

/// <summary>Vanilla Furniture Expanded: the cleanup slider of its bins, a field compat watches while the gizmo draws.</summary>
internal sealed class VanillaFurnitureExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vanilla-furniture-expanded", "Vanilla Furniture Expanded bin cleanup slider",
        [VanillaExpandedFramework, VanillaExpanded("vanillaexpanded.vfecore", "Vanilla Furniture Expanded", "VanillaFurnitureExpanded"), Compat],
        (h, c, t) => new VanillaFurnitureExpandedSuite(h, c, t));

    private const string Slider = "VanillaFurnitureEC.Command_CleanupTarget", Comp = "comp:VanillaFurnitureEC.CompBinClean";

    protected override string Prefix => "VFE";
    protected override string[] CompatFor => ["vanillaexpanded.vfecore"];

    private static string? Target(XElement bin) => Value(bin, "cleanupTarget");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Synchronized small bin", () => Spawn(("bin", "Bin_Small"))),
        new("Client drags the cleanup slider to 50%", async () =>
        {
            var set = await GuiGizmo(client, "bin", Slider, Comp, "cleanupTarget", 0.5f);
            return new JsonObject { ["set"] = set.DeepClone(), ["both"] = Arr(await WaitThings(t => Target(t["bin"]) == "0.5")) };
        }),
        new("Host drags it to 25%", async () =>
        {
            await GuiGizmo(host, "bin", Slider, Comp, "cleanupTarget", 0.25f);
            return Arr(await WaitThings(t => Target(t["bin"]) == "0.25"));
        }),
        new("Save/reload keeps the threshold", () => SaveReloadKeeps(("bin", "cleanupTarget"))),
    ];
}

/// <summary>
/// Vanilla Hair Expanded: the hairstyle window a colonist's job opens at a barber table on every peer. Compat syncs
/// the choice, watched while the window draws, and the confirm and close.
/// </summary>
internal sealed class VanillaHairExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vanilla-hair-expanded", "Vanilla Hair Expanded hairstyle window",
        [VanillaExpandedFramework, VanillaExpanded("vanillaexpanded.vhe", "Vanilla Hair Expanded", "VanillaHairExpanded"), Compat],
        (h, c, t) => new VanillaHairExpandedSuite(h, c, t));

    private const string Dialog = "VanillaHairExpanded.Dialog_ChangeHairstyle";

    private string? newHair;

    protected override string Prefix => "VHE";
    protected override string[] CompatFor => ["vanillaexpanded.vhe"];
    protected override string[] Windows => [Dialog];

    private static bool Open(JsonObject inspected) => Count(inspected, "windows", Dialog) == 1;
    private static string? Hair(JsonObject inspected) => Style(inspected, "colonist")?.Split(' ')[0];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("A barber table and a colonist", async () =>
            new JsonObject { ["table"] = await Spawn(("table", "VHE_TableBarber")), ["colonist"] = await Name("colonist", "colonist") }),
        // The order is a job, which Multiplayer syncs; the job opens the window inside the simulation, so on both peers.
        new("Client sends the colonist to change hairstyle; the window opens on both peers", async () =>
        {
            await Invoke(client, "VanillaHairExpanded.Building_HairdressingTable", "GetFloatMenuOptions", args: ["colonist"],
                on: "table", chooseOption: true, optionKey: "VanillaHairExpanded.ChangeHairstyle");
            var running = await RunUntil(Open, timeoutSeconds: 180);
            var paused = await WaitInspect(Open);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
        new("Client picks another hairstyle in the window", async () =>
        {
            var current = Hair((await WaitInspect(Open))[0]);
            newHair = current == "Scatman" ? "Revolt" : "Scatman";
            var set = await GuiWindow(client, Dialog, "newHairBeardCombo.hairDef", newHair);
            return new JsonObject { ["from"] = current, ["set"] = set.DeepClone() };
        }),
        // Confirm sets the job's new hairstyle and closes the window; the colonist then restyles at the table.
        new("Client confirms; the colonist gets the new hair on both peers", async () =>
        {
            await Invoke(client, Dialog, "SetHairstyle", on: "window", closeWindow: true);
            var running = await RunUntil(i => !Open(i) && Hair(i) == newHair, timeoutSeconds: 180);
            var paused = await WaitInspect(i => !Open(i) && Hair(i) == newHair);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}
