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

/// <summary>
/// VFE Pirates: the warcasket customization window, which a colonist's entombing job opens on every peer. Compat sends
/// colour changes made while it draws, and the accept.
/// </summary>
internal sealed class VfePiratesSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vfe-pirates", "Vanilla Factions Expanded - Pirates warcasket window",
        [VanillaExpandedFramework, VanillaExpanded("oskarpotocki.vfe.pirates", "Vanilla Factions Expanded - Pirates",
            "VanillaFactionsExpanded-Pirates"), Compat],
        (h, c, t) => new VfePiratesSuite(h, c, t));

    private const string Dialog = "VFEPirates.Buildings.Dialog_WarcasketCustomization";

    protected override string Prefix => "VFEP";
    protected override string[] CompatFor => ["oskarpotocki.vfe.pirates"];
    protected override string[] Windows => [Dialog];

    private static bool Open(JsonObject inspected) => Count(inspected, "windows", Dialog) == 1;
    private static XElement Foundry(JsonObject inspected) => XElement.Parse((string)inspected["things"]!["foundry"]!["saved"]!);
    private static string? Helmet(JsonObject inspected) => Value(Foundry(inspected), "colorHelmet");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Warcasket research, a powered foundry and a colonist who can fight", async () =>
        {
            var research = await Research("VFEP_Warcaskets");
            var foundry = await SpawnPowered(("foundry", "VFEP_WarcasketFoundry"));
            var colonist = await Name("colonist", "fighter");
            await RunUntil(i => Value(Foundry(i), "powerOn") == null);
            return new JsonObject { ["research"] = research, ["foundry"] = foundry, ["colonist"] = colonist };
        }),
        // The order is a job, which Multiplayer syncs; the colonist walks to the foundry, and the entombing job opens
        // the window inside the simulation, so on both peers.
        new("Client orders the colonist entombed; the window opens on both peers", async () =>
        {
            await Invoke(client, "VFEPirates.Building_WarcasketFoundry", "GetFloatMenuOptions", args: ["colonist"],
                on: "foundry", chooseOption: true, optionKey: "VFEPirates.EntombInWarcasket");
            var running = await RunUntil(Open, timeoutSeconds: 180);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(await WaitInspect(Open)) };
        }),
        new("Client paints the helmet red while the window draws", async () =>
            (JsonNode)(await GuiWindow(client, Dialog, "project.colorHelmet", new JsonArray(1f, 0f, 0f, 1f))).DeepClone()),
        // Accept closes the window and hands the project to the foundry, which saves it.
        new("Client accepts; both foundries keep the red helmet", async () =>
        {
            await Invoke(client, Dialog, "OnAcceptKeyPressed", on: "window");
            var both = await WaitInspect(i => !Open(i) && Helmet(i) == "RGBA(1.000, 0.000, 0.000, 1.000)");
            return Arr(both);
        }),
    ];
}

/// <summary>VQE The Generator: the steam tuning window, opened by a genetron's button, whose slider compat watches.</summary>
internal sealed class TheGeneratorSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vqe-the-generator", "Vanilla Quests Expanded - The Generator tuning window",
        [VanillaExpandedFramework, VanillaExpanded("vanillaquestsexpanded.generator", "Vanilla Quests Expanded - The Generator",
            "VanillaQuestsExpanded-TheGenerator"), Compat],
        (h, c, t) => new TheGeneratorSuite(h, c, t));

    private const string Tuning = "VanillaQuestsExpandedTheGenerator.Window_SteamTuning";

    protected override string Prefix => "VQEG";
    protected override string[] CompatFor => ["vanillaquestsexpanded.generator"];

    private static string? Maintenance(XElement genetron) => Value(genetron, "maintenanceMultiplier");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Synchronized steam genetron", () => Spawn(("genetron", "VQE_Genetron_SteamPowered"))),
        // The button opens the window on the clicker's game only, as in play; compat syncs the slider's field.
        new("Client opens steam tuning and moves the maintenance slider", async () =>
        {
            await PressLabel(client, "genetron", "VQE_GenetronSteamTuning");
            var set = await GuiWindow(client, Tuning, "building.maintenanceMultiplier", 1.5f);
            return new JsonObject { ["set"] = set.DeepClone(), ["both"] = Arr(await WaitThings(t => Maintenance(t["genetron"]) == "1.5")) };
        }),
        new("Save/reload keeps the setting", () => SaveReloadKeeps(("genetron", "maintenanceMultiplier"))),
    ];
}

/// <summary>VFE Insectoids 2: choosing which insect an artificial hive breeds.</summary>
internal sealed class Insectoids2Suite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vfe-insectoids-2", "Vanilla Factions Expanded - Insectoids 2 hive insect choice",
        [VanillaExpandedFramework, VanillaExpanded("oskarpotocki.vfe.insectoid2", "Vanilla Factions Expanded - Insectoids 2",
            "VanillaFactionsExpanded-Insectoids2"), Compat],
        (h, c, t) => new Insectoids2Suite(h, c, t));

    protected override string Prefix => "VFEI";
    protected override string[] CompatFor => ["oskarpotocki.vfe.insectoid2"];

    private static string? Kind(XElement hive) => Value(hive, "chosenKind");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Synchronized sorne hive", () => Spawn(("hive", "VFEI2_ArtificialSorneHive"))),
        // The hive gizmo's menu calls ChangePawnKind; the harness calls it from the interface, as that menu does.
        new("Client switches the hive to megapedes", async () =>
        {
            var target = Kind((await Things())["hive"]) == "VFEI2_Megapede" ? "Megaspider" : "VFEI2_Megapede";
            await Invoke(client, "VFEInsectoids.CompHive", "ChangePawnKind", args: [target], on: "hive");
            return Arr(await WaitThings(t => Kind(t["hive"]) == target));
        }),
        new("Save/reload keeps the choice", () => SaveReloadKeeps(("hive", "chosenKind"))),
    ];
}

/// <summary>
/// Vanilla Expanded Framework's production buildings, through VFE Factory: the overclock window, whose slider compat
/// watches while it draws.
/// </summary>
internal sealed class VfeFactorySuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("vfe-factory", "Vanilla Expanded Framework production overclock, through VFE Factory",
        [VanillaExpandedFramework, VanillaExpanded("vanillaexpanded.vfefactory", "Vanilla Furniture Expanded - Factory",
            "VanillaFurnitureExpanded-Factory"), Compat],
        (h, c, t) => new VfeFactorySuite(h, c, t));

    private const string Overclock = "PipeSystem.Window_Overclock";

    protected override string Prefix => "VEFP";
    // The overclock patch is the framework's; Factory itself has no compat patch.
    protected override string[] CompatFor => [VanillaExpandedFramework.PackageId];

    private static string? Multiplier(XElement smelter) => Value(smelter, "overclockMultiplier");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Synchronized automated smelter on factory floor", () => SpawnOnFloor("VFEF_FactoryFloor", false, ("smelter", "VFEFactory_AutomatedSmelter"))),
        new("Client opens overclock and moves the slider to 150%", async () =>
        {
            await PressLabel(client, "smelter", "VFEFactory_Overclock");
            var set = await GuiWindow(client, Overclock, "building.overclockMultiplier", 1.5f);
            return new JsonObject { ["set"] = set.DeepClone(), ["both"] = Arr(await WaitThings(t => Multiplier(t["smelter"]) == "1.5")) };
        }),
        new("Save/reload keeps the overclock", () => SaveReloadKeeps(("smelter", "overclockMultiplier"))),
    ];
}
