using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

// One suite per mod Multiplayer Compatibility patches, most popular first (COMPAT-COVERAGE.md). A suite without its
// own cases still checks that compat initializes for the mod on both peers and logs no error while patching it.

/// <summary>Common Sense: the "clean before cooking" toggle every bill workbench gets.</summary>
internal sealed class CommonSenseSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("common-sense", "Common Sense workbench cleaning toggle",
        [new("avilmask.commonsense", "Common Sense", "https://steamcommunity.com/sharedfiles/filedetails/?id=1561769193"), Compat],
        (h, c, t) => new CommonSenseSuite(h, c, t));

    protected override string Prefix => "CS";
    protected override string[] CompatFor => ["avilmask.commonsense"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Synchronized stove", () => Spawn(("stove", "FueledStove"))),
        // Saved only when off: the default is on.
        new("Client turns cleaning off", async () =>
        {
            await PressLabel(client, "stove", "DoCleanCompToggleLabel");
            return Arr(await WaitThings(t => Value(t["stove"], "active") == "False"));
        }),
        new("Host turns cleaning back on", async () =>
        {
            await PressLabel(host, "stove", "DoCleanCompToggleLabel");
            return Arr(await WaitThings(t => Value(t["stove"], "active") == null));
        }),
        new("Save/reload keeps the toggle", async () =>
        {
            await PressLabel(client, "stove", "DoCleanCompToggleLabel");
            await WaitThings(t => Value(t["stove"], "active") == "False");
            return await SaveReloadKeeps(("stove", "active"));
        }),
    ];
}

/// <summary>Smarter Construction: its random construction order and caches, while colonists build.</summary>
internal sealed class SmarterConstructionSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("smarter-construction", "Smarter Construction while colonists build",
        [new("dhultgren.smarterconstruction", "Smarter Construction", "https://github.com/dhultgren/rimworld-smarter-construction/releases"), Compat],
        (h, c, t) => new SmarterConstructionSuite(h, c, t));

    private static readonly string[] Walls = ["wall1", "wall2", "wall3", "wall4"];

    protected override string Prefix => "SC";
    protected override string[] CompatFor => ["dhultgren.smarterconstruction"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Wall frames with their materials delivered", () => SpawnFrames(Walls.Select(w => (w, "Wall")).ToArray())),
        // Smarter Construction picks the next frame with its own random number generator, which compat redirects.
        new("Colonists finish the walls in the same order on both peers", async () =>
        {
            // The quicktest map has walls of its own.
            var before = Count((await WaitInspect(count: ["Wall"]))[0], "counts", "Wall");
            var running = await RunUntil(i => Count(i, "counts", "Wall") == before + Walls.Length, ["Wall"], 180);
            var paused = await WaitInspect(i => Count(i, "counts", "Wall") == before + Walls.Length, ["Wall"]);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

/// <summary>Dubs Bad Hygiene: the two designators whose settings compat sends with the designation.</summary>
internal sealed class DubsBadHygieneSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("dubs-bad-hygiene", "Dubs Bad Hygiene fertilizer and plumbing designators",
        [new("dubwise.dubsbadhygiene", "Dubs Bad Hygiene", "https://github.com/Dubwise56/Dubs-Bad-Hygiene"), Compat],
        (h, c, t) => new DubsBadHygieneSuite(h, c, t));

    private const string Fertilizer = "DubsBadHygiene.Designator_AreaPlaceFertilizer";
    private const string RemovePlumbing = "DubsBadHygiene.Designator_RemovePlumbing";

    protected override string Prefix => "DBH";
    protected override string[] CompatFor => ["dubwise.dubsbadhygiene"];

    private static int FertilizerCells(JsonObject i) => Count(i, "areas", "Area_Fertilizer");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Client adds a fertilizer area cell", async () =>
        {
            await Designate(client, Fertilizer, new JsonObject { ["Adding"] = true });
            return Arr(await WaitInspect(i => FertilizerCells(i) == 1));
        }),
        // A designator built on the other peer starts with Adding = true; only the sync worker carries false.
        new("Client removes it again", async () =>
        {
            await Designate(client, Fertilizer, new JsonObject { ["Adding"] = false });
            return Arr(await WaitInspect(i => FertilizerCells(i) == 0));
        }),
        new("Synchronized sewage pipe", () => Spawn(("pipe", "sewagePipeStuff"))),
        new("Client marks the pipe for removal", async () =>
        {
            await Designate(client, RemovePlumbing, new JsonObject { ["RemovalMode"] = "sewagePipeStuff" }, at: "pipe");
            return Arr(await WaitInspect(i => Count(i, "designations", "Deconstruct") == 1));
        }),
    ];
}

/// <summary>RPG Style Inventory: dropping worn apparel from its gear tab.</summary>
internal sealed class RpgStyleInventorySuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("rpg-style-inventory", "RPG Style Inventory gear tab",
        [new("sandy.rpgstyleinventory.avilmask.revamped", "RPG Style Inventory Revamped",
            "https://steamcommunity.com/sharedfiles/filedetails/?id=2478833213"), Compat],
        (h, c, t) => new RpgStyleInventorySuite(h, c, t));

    protected override string Prefix => "RPG";
    protected override string[] CompatFor => ["sandy.rpgstyleinventory.avilmask.revamped"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("A colonist and the apparel they wear", async () =>
            new JsonArray(await Name("colonist", "colonist"), await Name("apparel", "apparel", of: "colonist"))),
        new("Client drops the apparel from the gear tab", async () =>
        {
            await Invoke(client, "Sandy_Detailed_RPG_Inventory.Sandy_Detailed_RPG_GearTab", "InterfaceDrop",
                args: ["apparel"], select: "colonist", newInstance: true);
            var running = await RunUntil(i => Spawned(i, "apparel"));
            var paused = await WaitInspect(i => Spawned(i, "apparel"));
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

/// <summary>Allow Tool: its allow-all designator, whose work compat syncs as one call.</summary>
internal sealed class AllowToolSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new("allow-tool", "Allow Tool allow-all designator",
        [HugsLib, new("unlimitedhugs.allowtool", "Allow Tool", "1.7 port: https://github.com/UnlimitedHugs/RimworldAllowTool/pull/66"), Compat],
        (h, c, t) => new AllowToolSuite(h, c, t));

    protected override string Prefix => "AT";
    protected override string[] CompatFor => ["unlimitedhugs.allowtool"];

    // Saved only while forbidden.
    private static bool Forbidden(System.Xml.Linq.XElement saved) => Value(saved, "forbidden") == "True";

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Forbidden steel and wood", () => SpawnForbidden(("steel", "Steel"), ("wood", "WoodLog"))),
        new("Client allows everything on the map", async () =>
        {
            await Invoke(client, "AllowTool.Designator_AllowAll", "AllowAllTheThings", newInstance: true);
            return Arr(await WaitThings(t => !Forbidden(t["steel"]) && !Forbidden(t["wood"])));
        }),
        new("A colonist who can fight and a downed hare", async () =>
            new JsonArray(await Name("hunter", "fighter"), await SpawnPawn("hare", "Hare", downed: true))),
        // The option's delegate is synced through compat's worker for its closure, the code its 1.7 fix changed.
        // Without it Multiplayer syncs the ordered job instead, which loses the job's melee verb: the hare still dies
        // by another attack, so only the warning about the unresolved verb tells the two apart.
        new("Client orders the hare finished off from the right-click menu", async () =>
        {
            await Invoke(client, "AllowTool.WorkGiver_FinishOff", "InjectThingFloatOptionIfNeeded",
                args: ["hare", "hunter"], chooseOption: true);
            var running = await RunUntil(i => !Spawned(i, "hare"));
            var paused = await WaitInspect(i => !Spawned(i, "hare"));
            foreach (var peer in Peers)
                if (peer.LogContains("Could not resolve reference to object with loadID Verb"))
                    throw new CaseFailure($"The finish-off job reached {peer.Role} without its melee verb: it went through Multiplayer's job sync, not compat's");
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

/// <summary>Mods whose compat has no button a test can press here; the suite checks that compat patches them cleanly.</summary>
internal sealed class LoadOnlySuite(Peer hostPeer, Peer clientPeer, CancellationToken token, string prefix, string packageId)
    : CompatSuite(hostPeer, clientPeer, token)
{
    /// <param name="dependencies">Mods it needs loaded before it.</param>
    public static SuiteDefinition Define(string name, string description, string prefix, ModRequirement mod, params ModRequirement[] dependencies) =>
        new(name, description + " (loads and patches only)", [.. dependencies, mod, Compat],
            (h, c, t) => new LoadOnlySuite(h, c, t, prefix, mod.PackageId));

    protected override string Prefix => prefix;
    protected override string[] CompatFor => [packageId];
    protected override IEnumerable<ModCase> ModCases() => [];
}
