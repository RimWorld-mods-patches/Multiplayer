using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using LudeonTK;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace Multiplayer.LiveTests;

// The vanilla-expanded suite: pipe system buttons from Vanilla Expanded Framework, as Vanilla Chemfuel Expanded uses
// them, patched by Multiplayer Compatibility. The test mod has no reference to either mod, so it reaches their types
// by name; the actions fail on their own when those mods are not loaded.
public sealed class VanillaExpandedState : GameComponent
{
    public int tankId = -1, tapId = -1;
    public VanillaExpandedState(Game game) { }
    public override void ExposeData()
    {
        Scribe_Values.Look(ref tankId, "mpLiveVeTank", -1);
        Scribe_Values.Look(ref tapId, "mpLiveVeTap", -1);
    }
}

public static partial class Actions
{
    private const string TankDef = "PS_ChemfuelTank", TapDef = "VCHE_ChemfuelTap";
    private static VanillaExpandedState VeState => Current.Game.GetComponent<VanillaExpandedState>();

    [DebugAction(Category, "Live: VE spawn pipe buildings", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VeSpawnRequest() => SpawnPipeBuildings();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnPipeBuildings()
    {
        Require(MP.ExecutingCmds, "Spawning must be synchronized");
        Require(VeState.tankId == -1, "Pipe buildings already exist");
        var map = Find.Maps.First();
        VeState.tankId = SpawnPlayerBuilding(map, TankDef).thingIDNumber;
        VeState.tapId = SpawnPlayerBuilding(map, TapDef).thingIDNumber;
        Emit("ve_spawned", new { tank = VeState.tankId, tap = VeState.tapId });
    }

    private static Thing SpawnPlayerBuilding(Map map, string defName)
    {
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
        Require(def != null, defName + " is not loaded; the suite needs Vanilla Chemfuel Expanded");
        // Deterministic search from the centre: this runs inside a synchronized command on every peer.
        var cell = GenRadial.RadialCellsAround(map.Center, 40, true)
            .First(c => GenConstruct.CanPlaceBlueprintAt(def, c, Rot4.North, map, godMode: true).Accepted
                && GenAdj.OccupiedRect(c, Rot4.North, def.Size).ExpandedBy(1).All(o => o.InBounds(map) && o.Standable(map)));
        var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        thing.SetFaction(Faction.OfPlayer);
        return GenSpawn.Spawn(thing, cell, map, Rot4.North);
    }

    [DebugAction(Category, "Live: VE snapshot", allowedGameStates = AllowedGameStates.Invalid)]
    public static void VeSnapshot()
    {
        var state = Current.Game?.GetComponent<VanillaExpandedState>();
        Thing ById(int id) => id < 0 ? null : Find.Maps.SelectMany(m => m.listerThings.AllThings).FirstOrDefault(t => t.thingIDNumber == id);
        var tank = ById(state?.tankId ?? -1);
        var tap = ById(state?.tapId ?? -1);
        var storage = Comp(tank, "PipeSystem.CompResourceStorage");
        var converter = Comp(tap, "PipeSystem.CompConvertToThing");
        Emit("ve_snapshot", new
        {
            tank_id = state?.tankId ?? -1, tap_id = state?.tapId ?? -1,
            tank_spawned = tank?.Spawned ?? false, tap_spawned = tap?.Spawned ?? false,
            marked_for_extract = (bool?)Field(storage, "markedForExtract"),
            amount_stored = (float?)Field(storage, "amountStored"),
            max_output_stack = (int?)Field(converter, "maxHeldThingStackSize"),
            // Everything the two buildings save, so a button that only changed one peer cannot hide.
            tank_saved = Saved(tank), tap_saved = Saved(tap),
        });
    }

    [DebugAction(Category, "Live: VE toggle tank extraction", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VeToggleExtract() => Press(VeState.tankId, "PipeSystem.CompResourceStorage", "extractGizmo");

    [DebugAction(Category, "Live: VE tap plus 10", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VeTapPlus10() => Press(VeState.tapId, "PipeSystem.CompConvertToThing", "augment10");

    [DebugAction(Category, "Live: VE tap minus 1", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VeTapMinus1() => Press(VeState.tapId, "PipeSystem.CompConvertToThing", "decrease1");

    /// <summary>
    /// Runs a button's own delegate, as a click would. Outside a synchronized command Multiplayer must turn it into a
    /// command; if the patch is missing it changes only this peer and the pair check fails.
    /// </summary>
    private static void Press(int thingId, string compType, string gizmoField)
    {
        Require(!MP.ExecutingCmds, "Press from the interface, like a player");
        var thing = Find.Maps.SelectMany(m => m.listerThings.AllThings).FirstOrDefault(t => t.thingIDNumber == thingId);
        Require(thing != null, "The pipe building does not exist");
        var comp = Comp(thing, compType);
        Require(comp != null, $"{thing.def.defName} has no {compType}");
        switch (Field(comp, gizmoField))
        {
            case Command_Toggle toggle: toggle.toggleAction(); break;
            case Command_Action action: action.action(); break;
            default: throw new InvalidOperationException($"{compType}.{gizmoField} is not a button");
        }
        Emit("ve_pressed", new { thing = thingId, button = gizmoField });
    }

    private static ThingComp Comp(Thing thing, string typeName) =>
        (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().FullName == typeName);

    private static object Field(object target, string name) =>
        target?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(target);

    private static string Saved(Thing thing) => thing == null ? null : Scribe.saver.DebugOutputFor(thing);
}
