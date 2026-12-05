using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LudeonTK;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace Multiplayer.LiveTests;

// Actions for the compatibility suites. Debug actions take no arguments, so the runner writes each action's request
// to the file named by MPLIVETEST_REQUEST before invoking it. The test mod references no other mod: things, comps
// and buttons are found by name, and a missing one fails the action with a message naming it.
public sealed class NamedThings : GameComponent
{
    public Dictionary<string, int> ids = new();
    public NamedThings(Game game) { }
    public override void ExposeData()
    {
        Scribe_Collections.Look(ref ids, "mpLiveNamedThings", LookMode.Value, LookMode.Value);
        ids ??= new Dictionary<string, int>();
    }
}

public static partial class Actions
{
    private static NamedThings Named => Current.Game.GetComponent<NamedThings>();

    private static JsonElement Request()
    {
        var path = Environment.GetEnvironmentVariable("MPLIVETEST_REQUEST");
        Require(!string.IsNullOrEmpty(path) && File.Exists(path), "No request file; these actions are driven by the runner");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static bool Flag(JsonElement request, string name) =>
        request.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Str(JsonElement request, string name) =>
        request.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Thing NamedThing(string name)
    {
        Require(Named.ids.TryGetValue(name, out var id), $"No thing named {name}");
        return ById(id);
    }

    // Spawned things, and things a spawned pawn carries or wears.
    private static Thing ById(int id)
    {
        var maps = Find.Maps;
        return maps.SelectMany(m => m.listerThings.AllThings).FirstOrDefault(t => t.thingIDNumber == id)
            ?? maps.SelectMany(m => m.mapPawns.AllPawnsSpawned).SelectMany(p =>
                    (p.apparel?.WornApparel ?? Enumerable.Empty<Thing>()).Concat(p.inventory?.innerContainer ?? Enumerable.Empty<Thing>()))
                .FirstOrDefault(t => t.thingIDNumber == id);
    }

    [DebugAction(Category, "Live: spawn", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnRequest()
    {
        var request = Request();
        var name = Str(request, "name");
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(name != null && def != null, $"Unknown def {Str(request, "def")}; is its mod loaded?");
        Require(Str(request, "floor") is not { } floor || DefDatabase<TerrainDef>.GetNamedSilentFail(floor) != null, $"Unknown floor {Str(request, "floor")}");
        SpawnNamed(name, def.defName, Flag(request, "frame"), Flag(request, "forbidden"), Flag(request, "powered"), Str(request, "floor"));
    }

    /// <summary>Spawns a pawn of "kind" without a faction near the colony, unconscious from anesthetic when "downed".</summary>
    [DebugAction(Category, "Live: spawn pawn", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnPawnRequest()
    {
        var request = Request();
        var kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(Str(request, "kind") ?? "");
        Require(Str(request, "name") != null && kind != null, $"Unknown pawn kind {Str(request, "kind")}");
        SpawnNamedPawn(Str(request, "name"), kind.defName, Flag(request, "downed"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnNamedPawn(string name, string kindName, bool downed)
    {
        Require(MP.ExecutingCmds, "Spawning must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var map = Find.Maps.First();
        var cell = GenRadial.RadialCellsAround(map.Center, 40, true)
            .First(c => c.Standable(map) && !c.Fogged(map) && c.GetFirstPawn(map) == null && map.reachability.CanReachColony(c));
        var pawn = PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed(kindName));
        GenSpawn.Spawn(pawn, cell, map);
        if (downed) pawn.health.AddHediff(HediffDefOf.Anesthetic);
        Named.ids[name] = pawn.thingIDNumber;
        Emit("spawned", new { name, id = pawn.thingIDNumber, def = pawn.def.defName, downed = pawn.Downed });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnNamed(string name, string defName, bool frame, bool forbidden, bool powered, string floor)
    {
        Require(MP.ExecutingCmds, "Spawning must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var map = Find.Maps.First();
        // Deterministic search from the centre: this runs inside a synchronized command on every peer.
        var item = def.category == ThingCategory.Item;
        var flooring = floor == null ? null : DefDatabase<TerrainDef>.GetNamed(floor);
        var cell = GenRadial.RadialCellsAround(map.Center, 40, true)
            .First(c => item
                ? c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null && c.GetEdifice(map) == null
                // With a floor to lay, the ground itself may not take the building yet.
                : (flooring != null || GenConstruct.CanPlaceBlueprintAt(def, c, Rot4.North, map, godMode: true).Accepted)
                    && GenAdj.OccupiedRect(c, Rot4.North, def.Size).ExpandedBy(1).All(o => o.InBounds(map) && o.Standable(map) && !o.Fogged(map)
                        && (flooring == null || o.GetFirstItem(map) == null && o.GetEdifice(map) == null))
                    // Colonists must be able to walk there, for cases where they work on it.
                    && map.reachability.CanReachColony(c));
        if (flooring != null)
        {
            // The floor a player would build first, such as the factory floor some production buildings need.
            foreach (var c in GenAdj.OccupiedRect(cell, Rot4.North, def.Size).ExpandedBy(1))
                map.terrainGrid.SetTerrain(c, flooring);
            var placeable = GenConstruct.CanPlaceBlueprintAt(def, cell, Rot4.North, map, godMode: true);
            Require(placeable.Accepted, $"{def.defName} cannot stand on {floor} at {cell}: {placeable.Reason}");
        }
        var stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
        Thing thing;
        if (frame)
        {
            // A frame with every material delivered: colonists only have to finish construction.
            var built = (Frame)ThingMaker.MakeThing(def.frameDef, stuff);
            foreach (var cost in def.CostListAdjusted(stuff))
            {
                var material = ThingMaker.MakeThing(cost.thingDef);
                material.stackCount = cost.count;
                Require(built.resourceContainer.TryAdd(material), $"{def.defName} frame refused {cost.count} {cost.thingDef.defName}");
            }
            thing = built;
        }
        else thing = ThingMaker.MakeThing(def, stuff);
        if (thing.def.CanHaveFaction) thing.SetFaction(Faction.OfPlayer);
        thing = GenSpawn.Spawn(thing, cell, map, Rot4.North);
        if (forbidden) thing.SetForbidden(true, warnOnFail: false);
        if (powered) PowerFromBattery(thing, map);
        Named.ids[name] = thing.thingIDNumber;
        Emit("spawned", new { name, id = thing.thingIDNumber, def = defName });
    }

    // A charged battery in connection range: the building connects to it on its own, as when built next to one. Power
    // nets are rebuilt on the next tick, so the building is powered only once the game runs.
    private static void PowerFromBattery(Thing thing, Map map)
    {
        Require(thing.TryGetComp<CompPowerTrader>() != null, $"{thing.def.defName} takes no power");
        var def = ThingDefOf.Battery;
        var cell = GenRadial.RadialCellsAround(thing.Position, 5, false)
            .First(c => GenConstruct.CanPlaceBlueprintAt(def, c, Rot4.North, map, godMode: true).Accepted
                && GenAdj.OccupiedRect(c, Rot4.North, def.Size).All(o => o.Standable(map) && !o.Fogged(map)));
        var battery = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        battery.SetFaction(Faction.OfPlayer);
        battery = GenSpawn.Spawn(battery, cell, map, Rot4.North);
        battery.TryGetComp<CompPowerBattery>().SetStoredEnergyPct(1f);
    }

    /// <summary>Finishes the research projects in "research" on every peer, as the research screen's dev button does.</summary>
    [DebugAction(Category, "Live: research", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ResearchRequest()
    {
        foreach (var name in Request().GetProperty("research").EnumerateArray().Select(r => r.GetString()))
        {
            Require(DefDatabase<ResearchProjectDef>.GetNamedSilentFail(name) != null, $"Unknown research {name}; is its mod loaded?");
            FinishResearch(name);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FinishResearch(string name)
    {
        Require(MP.ExecutingCmds, "Research must be synchronized");
        Find.ResearchManager.FinishProject(DefDatabase<ResearchProjectDef>.GetNamed(name), doCompletionDialog: false);
        Emit("researched", new { research = name });
    }

    /// <summary>
    /// Names an existing thing on every peer: "pick" is colonist (one wearing apparel), fighter (one capable of
    /// violence) or apparel (worn by "of").
    /// </summary>
    [DebugAction(Category, "Live: name", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void NameRequest()
    {
        var request = Request();
        NameExisting(Str(request, "name"), Str(request, "pick"), Str(request, "of"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NameExisting(string name, string pick, string of)
    {
        Require(MP.ExecutingCmds, "Naming must be synchronized");
        Thing thing = pick switch
        {
            "colonist" => Find.Maps.First().mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber)
                .FirstOrDefault(p => p.apparel?.WornApparelCount > 0),
            "fighter" => Find.Maps.First().mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber)
                .FirstOrDefault(p => !p.WorkTagIsDisabled(WorkTags.Violent) && !p.Downed),
            "apparel" => (NamedThing(of) as Pawn)?.apparel?.WornApparel.OrderBy(a => a.thingIDNumber).FirstOrDefault(),
            _ => throw new InvalidOperationException("Unknown pick " + pick),
        };
        Require(thing != null, $"Found no {pick} to name {name}");
        Named.ids[name] = thing.thingIDNumber;
        Emit("named", new { name, id = thing.thingIDNumber, def = thing.def.defName });
    }

    /// <summary>
    /// Runs a button's own delegate, as a click would. Outside a synchronized command Multiplayer must turn it into a
    /// command; if the sync patch is missing the click changes only this peer and the pair comparison fails.
    /// The button is a command held in a comp field ("comp" and "field"), or a gizmo whose label is the translation
    /// of "label_key".
    /// </summary>
    [DebugAction(Category, "Live: press", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Press()
    {
        Require(!MP.ExecutingCmds, "Press from the interface, like a player");
        var request = Request();
        var name = Str(request, "thing");
        var thing = NamedThing(name);
        Require(thing is { Spawned: true }, $"{name} is not spawned");
        Command command;
        if (Str(request, "field") is { } field)
        {
            var compType = Str(request, "comp");
            var comp = (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().FullName == compType);
            Require(comp != null, $"{thing.def.defName} has no {compType}");
            command = comp.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(comp) as Command;
            Require(command != null, $"{compType}.{field} is not a button");
        }
        else command = (Command)FindGizmo(thing, null, Str(request, "label_key"));
        Require(!command.Disabled, $"{command.Label} is disabled: {command.disabledReason}");
        switch (command)
        {
            case Command_Toggle toggle: toggle.toggleAction(); break;
            case Command_Action action: action.action(); break;
            default: throw new InvalidOperationException($"{command.GetType().Name} buttons are not supported");
        }
        Emit("pressed", new { thing = name, button = command.Label });
    }

    /// <summary>
    /// Calls a mod method from the interface, as its UI would: "type" and "method", on a new instance when "new" is
    /// true, otherwise static; "args" are names of things; "select" selects a named thing first; "choose_option"
    /// runs the action of the float menu option the method returns. Multiplayer must turn a synced method or
    /// delegate into a command.
    /// </summary>
    [DebugAction(Category, "Live: invoke", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Invoke()
    {
        Require(!MP.ExecutingCmds, "Invoke from the interface, like a player");
        var request = Request();
        var type = GenTypes.GetTypeInAnyAssembly(Str(request, "type"));
        Require(type != null, $"No type {Str(request, "type")}; is its mod loaded?");
        // Arguments are names of things, or of defs where the parameter takes a def.
        var names = request.TryGetProperty("args", out var a) ? a.EnumerateArray().Select(x => x.GetString()).ToArray() : Array.Empty<string>();
        var method = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => m.Name == Str(request, "method") && m.GetParameters().Length == names.Length)
            .OrderBy(m => m.DeclaringType == type ? 0 : 1).FirstOrDefault();
        Require(method != null, $"No {type.Name}.{Str(request, "method")} taking {names.Length} arguments");
        var args = method.GetParameters().Select((p, i) => typeof(Def).IsAssignableFrom(p.ParameterType)
            ? GenDefDatabase.GetDef(p.ParameterType, names[i]) : (object)NamedThing(names[i])).ToArray();
        if (Str(request, "select") is { } selected)
        {
            Find.Selector.ClearSelection();
            Find.Selector.Select(NamedThing(selected), playSound: false, forceDesignatorDeselect: false);
        }
        var on = Str(request, "on");
        var instance = method.IsStatic ? null
            : on == "window" ? Find.WindowStack.Windows.FirstOrDefault(w => w.GetType() == type)
                ?? throw new InvalidOperationException($"No {type.Name} window is open")
            // A comp's method is called on the named thing's comp of that type.
            : on != null && typeof(ThingComp).IsAssignableFrom(type) ? (NamedThing(on) as ThingWithComps)?.AllComps.FirstOrDefault(c => type.IsInstanceOfType(c))
                ?? throw new InvalidOperationException($"{on} has no {type.Name}")
            : on != null ? NamedThing(on)
            : request.TryGetProperty("new", out var n) && n.GetBoolean() ? Activator.CreateInstance(type, nonPublic: true)
            : throw new InvalidOperationException($"{type.Name}.{method.Name} needs an instance; pass \"new\": true or \"on\"");
        var result = method.Invoke(instance, args);
        // A method that builds float menu options: choose one, as a click in the menu would. With several, the one
        // labelled with the translation of "option_key".
        FloatMenuOption option = null;
        if (Flag(request, "choose_option"))
        {
            var options = result as IEnumerable<FloatMenuOption> ?? (result is FloatMenuOption single ? new[] { single } : []);
            var list = options.ToList();
            option = Str(request, "option_key") is { } key ? list.FirstOrDefault(o => o.Label == key.Translate().ToString())
                : list.Count == 1 ? list[0] : null;
            Require(option?.action != null && !option.Disabled,
                $"{type.Name}.{method.Name} offered no option to choose: {string.Join(", ", list.Select(o => o.Label))}");
            option.action();
        }
        // A window's confirm button calls its method, then closes the window.
        if (Flag(request, "close_window"))
        {
            Require(instance is Window, "Only a window can be closed");
            Find.WindowStack.TryRemove((Window)instance);
        }
        Emit("invoked", new { type = type.FullName, method = method.Name, option = option?.Label });
    }

    /// <summary>
    /// Uses a designator on the cell of a named thing: "type", optional "fields" (name to a bool, number or def name).
    /// Multiplayer syncs designations, with the designator's state written by its sync worker.
    /// </summary>
    [DebugAction(Category, "Live: designate", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Designate()
    {
        Require(!MP.ExecutingCmds, "Designate from the interface, like a player");
        var request = Request();
        var type = GenTypes.GetTypeInAnyAssembly(Str(request, "type"));
        Require(type != null && typeof(Designator).IsAssignableFrom(type), $"No designator {Str(request, "type")}");
        var designator = (Designator)Activator.CreateInstance(type, nonPublic: true);
        if (request.TryGetProperty("fields", out var fields))
            foreach (var field in fields.EnumerateObject())
            {
                var info = type.GetField(field.Name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                Require(info != null, $"{type.Name} has no field {field.Name}");
                info.SetValue(info.IsStatic ? null : designator, ConvertValue(field.Value, info.FieldType));
            }
        IntVec3 cell;
        if (Str(request, "at") is { } at)
        {
            cell = NamedThing(at).Position;
            var accepted = designator.CanDesignateCell(cell);
            Require(accepted.Accepted, $"{type.Name} refuses {cell}: {accepted.Reason}");
        }
        else
        {
            // The cell a player could pick; Multiplayer sends it to the other peer with the designation.
            var map = Find.CurrentMap;
            cell = GenRadial.RadialCellsAround(map.Center, 40, true).FirstOrDefault(c => designator.CanDesignateCell(c).Accepted);
            Require(cell.IsValid && cell != default, $"{type.Name} accepts no cell near the map centre");
        }
        designator.DesignateSingleCell(cell);
        Emit("designated", new { type = type.FullName, cell = cell.ToString() });
    }

    /// <summary>Everything the named things save. Equal output on both peers means equal state.</summary>
    [DebugAction(Category, "Live: inspect", allowedGameStates = AllowedGameStates.Invalid)]
    public static void Inspect()
    {
        var things = new Dictionary<string, object>();
        var counts = new Dictionary<string, int>();
        var areas = new Dictionary<string, int>();
        var designations = new Dictionary<string, int>();
        var windows = new Dictionary<string, int>();
        var request = File.Exists(Environment.GetEnvironmentVariable("MPLIVETEST_REQUEST") ?? "") ? Request() : default;
        if (Current.Game != null && Find.Maps.Count > 0)
        {
            var map = Find.Maps.First();
            if (request.ValueKind == JsonValueKind.Object && request.TryGetProperty("windows", out var types))
                foreach (var type in types.EnumerateArray().Select(t => t.GetString()))
                    windows[type] = Find.WindowStack.Windows.Count(w => w.GetType().FullName == type);
            if (request.ValueKind == JsonValueKind.Object && request.TryGetProperty("count", out var defs))
                foreach (var def in defs.EnumerateArray().Select(d => d.GetString()))
                    counts[def] = map.listerThings.AllThings.Count(t => t.def.defName == def);
            // Keyed by type: mods' area labels are translations. Allowed areas share a type, so they keep their label.
            foreach (var area in map.areaManager.AllAreas)
                areas[area is Area_Allowed ? "Area_Allowed/" + area.Label : area.GetType().Name] = area.TrueCount;
            foreach (var group in map.designationManager.AllDesignations.GroupBy(d => d.def.defName))
                designations[group.Key] = group.Count();
        }
        if (Current.Game != null)
            foreach (var (name, id) in Named.ids.OrderBy(p => p.Key))
            {
                var thing = ById(id);
                // A pawn saves too much that legitimately differs between peers (UI, caches); report what matters.
                things[name] = new
                {
                    id, spawned = thing?.Spawned ?? false, holder = thing?.ParentHolder?.ToString(),
                    saved = thing == null || thing is Pawn ? null : Scribe.saver.DebugOutputFor(thing),
                    style = thing is Pawn { story: not null } pawn
                        ? $"{pawn.story.hairDef?.defName} {pawn.story.HairColor} {pawn.style?.beardDef?.defName}" : null,
                };
            }
        var tick = Current.Game == null ? -1 : Find.TickManager.TicksGame;
        var colonists = Current.Game == null || Find.Maps.Count == 0 ? null : Find.Maps.First().mapPawns.FreeColonistsSpawned
            .OrderBy(p => p.thingIDNumber)
            .Select(p => $"{p.LabelShort}: {p.CurJobDef?.defName ?? "none"}{(p.Drafted ? " drafted" : "")}{(p.WorkTypeIsDisabled(WorkTypeDefOf.Construction) ? " cannot-construct" : "")}")
            .ToArray();
        Emit("inspected", new { tick, things, counts, areas, designations, windows, colonists });
    }
}
