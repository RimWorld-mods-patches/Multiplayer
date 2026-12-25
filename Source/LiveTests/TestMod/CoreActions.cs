using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.API;
using Multiplayer.Client;
using Multiplayer.Common;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Scribed state survives Multiplayer's host conversion and transfer to a joining peer.
public sealed class FixtureState : GameComponent
{
    public int mapId = -1, thingId = -1, zoneId = -1, sequence;
    public int generatedPawnId = -1;
    // Where each same-tick command ran and at which of Multiplayer's timer ticks, in the order they ran.
    public List<string> commandOrder = new();
    public FixtureState(Game game) { }
    public override void FinalizeInit() => Actions.EmitFixtureLoaded();
    public override void ExposeData()
    {
        Scribe_Values.Look(ref mapId, "mpLiveMap", -1);
        Scribe_Values.Look(ref thingId, "mpLiveThing", -1);
        Scribe_Values.Look(ref zoneId, "mpLiveZone", -1);
        Scribe_Values.Look(ref sequence, "mpLiveSequence");
        Scribe_Values.Look(ref generatedPawnId, "mpLivePawn", -1);
        Scribe_Collections.Look(ref commandOrder, "mpLiveCommandOrder", LookMode.Value);
        commandOrder ??= new List<string>();
    }
}

// Multiplayer's own cases: a forbidden steel stack in a stockpile, and a generated pawn, changed through synced
// methods and compared in every snapshot, with the second map that the harness's "new map" makes.
public static partial class Actions
{
    private static FixtureState Fixture => Current.Game.GetComponent<FixtureState>();
    private static Map Map => Find.Maps.First(m => m.uniqueID == Fixture.mapId);
    private static Thing Stack => Map.listerThings.AllThings.First(t => t.thingIDNumber == Fixture.thingId);
    private static Zone_Stockpile Stockpile => (Zone_Stockpile)Map.zoneManager.AllZones.First(z => z.ID == Fixture.zoneId);

    internal static void EmitFixtureLoaded() => Emit("fixture_loaded", new { timer = TickPatch.Timer });

    private static void EmitMainMenu() => Emit("main_menu", new { });

    static partial void RegisterCasePack()
    {
        new Harmony("rwmt.live-tests.main-menu").Patch(AccessTools.Method(typeof(Root_Entry), nameof(Root_Entry.Start)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(EmitMainMenu)));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(CreateFixture)).SetContext(SyncContext.CurrentMap);
        Sync.RegisterSyncMethod(typeof(Actions), nameof(AddToStack)).SetContext(SyncContext.CurrentMap);
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GeneratePawn)).SetContext(SyncContext.CurrentMap);
        Sync.RegisterSyncMethod(typeof(Actions), nameof(AddFromMap));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DoubleFromWorld));
        SnapshotFields.Add(FixtureSnapshot);
    }

    private static void FixtureSnapshot(Dictionary<string, object> snapshot)
    {
        var playing = MP.Client?.State == ConnectionStateEnum.ClientPlaying;
        var state = playing ? Current.Game?.GetComponent<FixtureState>() : null;
        var map = state == null ? null : Find.Maps.FirstOrDefault(m => m.uniqueID == state.mapId);
        var stack = map?.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == state.thingId);
        var zone = map?.zoneManager.AllZones.OfType<Zone_Stockpile>().FirstOrDefault(z => z.ID == state.zoneId);
        snapshot["map_id"] = state?.mapId ?? -1;
        snapshot["thing_id"] = state?.thingId ?? -1;
        snapshot["zone_id"] = state?.zoneId ?? -1;
        snapshot["sequence"] = state?.sequence ?? -1;
        snapshot["stack_count"] = stack?.stackCount ?? -1;
        snapshot["allows_steel"] = zone?.settings.filter.Allows(ThingDefOf.Steel);
        snapshot["command_order"] = state?.commandOrder.ToArray();
        snapshot["generated_pawn"] = GeneratedPawnSnapshot(map, state);
        snapshot["second_map_id"] = state != null && Named.maps.TryGetValue("second", out var second) ? second : -1;
        snapshot["pawns"] = map?.mapPawns.FreeColonists.OrderBy(p => p.thingIDNumber)
            .Select(p => new { id = p.thingIDNumber, name = p.Name.ToStringFull }).ToArray();
    }

    [DebugAction(Category, "Live: setup stockpile", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Setup() => CreateFixture();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void CreateFixture()
    {
        Require(MP.ExecutingCmds, "Fixture must execute through Multiplayer synchronization");
        Require(Fixture.thingId == -1, "Fixture exists; start a fresh run before setup");
        var map = Find.CurrentMap;
        var cell = GenRadial.RadialCellsAround(map.Center, 15, true).First(c =>
            c.InBounds(map) && c.Standable(map) && map.zoneManager.ZoneAt(c) == null && c.GetThingList(map).Count == 0);
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        zone.AddCell(cell);
        zone.label = "MP live test stockpile";
        var thing = ThingMaker.MakeThing(ThingDefOf.Steel);
        thing.stackCount = 17;
        GenSpawn.Spawn(thing, cell, map);
        thing.SetForbidden(true, false);
        Fixture.mapId = map.uniqueID;
        Fixture.thingId = thing.thingIDNumber;
        Fixture.zoneId = zone.ID;
        Fixture.sequence = 1;
        Emit("fixture_applied", new { Fixture.mapId, Fixture.thingId, Fixture.zoneId });
    }

    [DebugAction(Category, "Live: add stack", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AddStack() => AddToStack();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AddToStack()
    {
        Require(MP.ExecutingCmds, "Stack change must execute through Multiplayer synchronization");
        Require(Stack.stackCount < Stack.def.stackLimit, "Fixture stack full");
        Stack.stackCount++;
        Fixture.sequence++;
        Emit("stack_applied", new { Fixture.sequence, count = Stack.stackCount });
    }

    [DebugAction(Category, "Live: disallow steel", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DisallowSteel() => ChangeFilter(false);

    [DebugAction(Category, "Live: allow steel", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AllowSteel() => ChangeFilter(true);

    private static void ChangeFilter(bool allow)
    {
        Require(MP.ShouldSync, "Filter request must originate in a connected interface");
        // Invoke the production synchronized handler, including its real wrapper serializer.
        var method = typeof(SyncThingFilters).GetMethod("AllowThing_Helper", BindingFlags.NonPublic | BindingFlags.Static);
        Require(method != null, "Production stockpile filter handler missing");
        method.Invoke(null, new object[] { new TabStorageWrapper(Stockpile), ThingDefOf.Steel, allow });
        Emit("filter_requested", new { allow });
    }

    [DebugAction(Category, "Live: stockpile cache", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CheckCache()
    {
        var method = typeof(Listing_TreeThingFilter).GetMethod("GetCachedHiddenSpecialFilters", BindingFlags.NonPublic | BindingFlags.Static);
        Require(method != null, "Hidden-filter cache entry point missing");
        var args = new object[] { ThingCategoryNodeDatabase.RootNode, Stockpile.settings.filter };
        var expected = method.Invoke(null, args);
        for (var i = 0; i < 100; i++)
            Require(ReferenceEquals(expected, method.Invoke(null, args)), "Repeated lookup did not reuse cached value");
        Emit("cache_checked", new { lookups = 101, Fixture.zoneId });
    }
}
