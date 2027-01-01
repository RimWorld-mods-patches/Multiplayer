using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.API;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

/// <summary>
/// The rule of a game that tests battles, saved with it so that a joining game follows it too: on a battle map nobody is
/// hurt, so a battle ends when the case ends it, and not before. Nobody falls ill by chance anywhere, as a colonist who has a
/// heart attack can die on the way, and the caravan then never arrives.
/// </summary>
public sealed class BattleRules : GameComponent
{
    public bool nobodyHurt;

    public BattleRules(Game game) { }

    public override void ExposeData() => Scribe_Values.Look(ref nobodyHurt, "mpLiveNobodyHurt");
}

// Battles of caravans: the attack on a caravan that was met, and an ambush. Both take place on the map of a
// CaravansBattlefield, which is won once no enemy is left. Also the escape ship, whose map is made when the first caravan
// reaches it. Only uses what integration has, so that the suites also build on the branch of a fix.
public static partial class Actions
{
    private static void RegisterCaravanAttack()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(StartBattleRules));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DestroyEnemies));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeEscapeShip));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ClearBattles));
        StateGroups["battles"] = _ => BattleState();
        SnapshotFields.Add(snapshot => snapshot["battles"] = GameReady ? BattleSnapshot() : null);
        var harmony = new Harmony("rwmt.live-tests.caravan-attack");
        harmony.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.PreApplyDamage)),
            prefix: new HarmonyMethod(typeof(Actions), nameof(NobodyHurt)));
        foreach (var giver in new[] { typeof(HediffGiver_Random), typeof(HediffGiver_RandomAgeCurved) })
            harmony.Patch(AccessTools.Method(giver, nameof(HediffGiver.OnIntervalPassed)),
                prefix: new HarmonyMethod(typeof(Actions), nameof(NobodyIll)));
        harmony.Patch(AccessTools.Method(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
                [typeof(Letter), typeof(string), typeof(int), typeof(bool)]),
            // After Multiplayer took the letters of another colony off this player's stack.
            postfix: new HarmonyMethod(typeof(Actions), nameof(CountVictoryLetter)) { priority = Priority.Last });
    }

    /// <summary>From now on nobody is hurt on a battle map or falls ill by chance, in every game: see <see cref="BattleRules"/>.</summary>
    [DebugAction(Category, "Live: battle rules", allowedGameStates = AllowedGameStates.Playing)]
    public static void BattleRulesRequest() => StartBattleRules();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void StartBattleRules()
    {
        RequireSynchronized("The battle rules must be synchronized");
        Current.Game.GetComponent<BattleRules>().nobodyHurt = true;
        Emit("battle_rules", new { nobody_hurt = true });
    }

    private static bool NobodyHurt(Pawn __instance, ref bool absorbed)
    {
        if (__instance.MapHeld?.Parent is not CaravansBattlefield || Current.Game.GetComponent<BattleRules>() is not { nobodyHurt: true })
            return true;
        absorbed = true;
        return false;
    }

    private static bool NobodyIll() => Current.Game.GetComponent<BattleRules>() is not { nobodyHurt: true };

    // The victory letters of each battle, by its world object's ID: how many this game made, and how many of them its own
    // player was shown. They are this process's own, so a game that joins again starts from none.
    private static readonly Dictionary<int, (int Made, int Shown)> VictoryLetters = new();

    private static void CountVictoryLetter(LetterStack __instance, Letter let)
    {
        if (let.lookTargets?.PrimaryTarget.WorldObject is not CaravansBattlefield battle
            || let.Label.Resolve() != "LetterLabelCaravansBattlefieldVictory".Translate().Resolve()) return;
        var (made, shown) = VictoryLetters.TryGetValue(battle.ID, out var counted) ? counted : default;
        VictoryLetters[battle.ID] = (made + 1, __instance.LettersListForReading.Contains(let) ? shown + 1 : shown);
    }

    private static IEnumerable<CaravansBattlefield> Battles() =>
        Find.WorldObjects.AllWorldObjects.OfType<CaravansBattlefield>().Where(b => b.HasMap).OrderBy(b => b.ID);

    // By the battle's world object ID.
    private static Dictionary<string, object> BattleSnapshot() => Battles().ToDictionary(b => b.ID.ToString(), b =>
    {
        var (made, shown) = VictoryLetters.TryGetValue(b.ID, out var counted) ? counted : default;
        return (object)new
        {
            map = b.Map.uniqueID, won = b.WonBattle, letters_made = made, letters_shown = shown,
            reforming = b.Map.MpComp().sessionManager.GetFirstOfType<CaravanFormingSession>() != null,
        };
    });

    // What every game must agree on: the battle maps with what stands on them and for which colony there are still
    // enemies, the battles that were won, the escape ships, the players' caravans, and what every faction thinks of every
    // colony. It names each colony itself, and never asks for the active one, which is another in each game.
    private static object BattleState()
    {
        var colonies = PlayerColonies();
        return new
        {
            maps = Battles().Select(b => new
            {
                id = b.Map.uniqueID, world_object = b.ID, def = b.def.defName, tile = b.Tile.tileId, faction = b.Faction?.loadID,
                size = b.Map.Size.ToString(), terrain = StartingGameSetup.TerrainHash(b.Map), things = ThingsHash(b.Map, ids: false),
                thing_ids = ThingsHash(b.Map, ids: true),
                pawns = b.Map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber).Select(p =>
                    $"{ThingName(p)} ({p.Name?.ToStringFull ?? "no name"}), {p.kindDef.defName} of {FactionName(p.Faction)} "
                    + $"at {p.Position}").ToArray(),
                enemies_of = colonies.Where(c => GenHostility.AnyHostileActiveThreatTo(b.Map, c)).Select(FactionName).ToArray(),
                won = b.WonBattle,
            }).ToArray(),
            victories = Find.TaleManager.AllTalesListForReading.Where(t => t.def == TaleDefOf.CaravanAmbushDefeated)
                .OfType<Tale_SinglePawn>().OrderBy(t => t.id).Select(t => new
                {
                    t.id, pawn = t.pawnData?.pawn == null ? null : ThingName(t.pawnData.pawn), colony = t.pawnData?.faction?.loadID,
                }).ToArray(),
            ships = Find.WorldObjects.AllWorldObjects.OfType<MapParent>().Where(o => o.def == WorldObjectDefOf.EscapeShip)
                .OrderBy(o => o.ID).Select(o => new
                {
                    id = o.ID, tile = o.Tile.tileId, colony = o.Faction?.loadID, map = o.HasMap ? o.Map.uniqueID : -1,
                    terrain = o.HasMap ? StartingGameSetup.TerrainHash(o.Map) : 0, things = o.HasMap ? ThingsHash(o.Map, ids: false) : 0,
                }).ToArray(),
            caravans = Find.WorldObjects.Caravans.Where(c => c.Faction?.IsPlayer == true).OrderBy(c => c.ID).Select(c => new
            {
                id = c.ID, colony = c.Faction.loadID, tile = c.Tile.tileId, pawns = c.PawnsListForReading.Select(ThingName).ToArray(),
            }).ToArray(),
            goodwill = Others().ToDictionary(FactionName, f => colonies.ToDictionary(FactionName,
                c => f.RelationWith(c, allowNull: true) is { } relation ? $"{relation.kind} {relation.baseGoodwill}" : "none")),
        };
    }

    private static IEnumerable<Faction> Others() =>
        Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && !f.Hidden && !f.temporary).OrderBy(f => f.loadID);

    private static string FactionName(Faction faction) => faction == null ? "no faction" : $"{faction.Name}#{faction.loadID}";

    // Everything that stands or lies on the map but its pawns, and what comes and goes by itself.
    private static int ThingsHash(Map map, bool ids)
    {
        var hash = 0;
        foreach (var thing in map.listerThings.AllThings
                     .Where(t => t is not (Pawn or Projectile or Mote) && t.def.category != ThingCategory.Ethereal)
                     .Select(t => $"{t.def.defName} {t.Position} {t.stackCount} {t.HitPoints}{(ids ? $" {t.thingIDNumber}" : "")}")
                     .OrderBy(t => t, System.StringComparer.Ordinal))
            hash = Gen.HashCombineInt(hash, GenText.StableStringHash(thing));
        return hash;
    }

    /// <summary>
    /// Removes the last enemies from the battle map of the named world object "battle", on every peer: every pawn there
    /// that belongs to no colony but to another faction. The game then finds the battle won by itself.
    /// For example {"battle": "battle 1"}.
    /// </summary>
    [DebugAction(Category, "Live: remove enemies", allowedGameStates = AllowedGameStates.Playing)]
    public static void RemoveEnemiesRequest() => DestroyEnemies(BattleMap(Str(Request(), "battle")));

    private static Map BattleMap(string name)
    {
        var battle = NamedWorldObject(name) as CaravansBattlefield;
        Require(battle is { HasMap: true }, $"{name} is not a battle with a map");
        return battle.Map;
    }

    // The map is an argument, so that Multiplayer runs the command in that map's time.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DestroyEnemies(Map map)
    {
        RequireSynchronized("Removing the enemies must be synchronized");
        var enemies = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction is { IsPlayer: false }).ToList();
        foreach (var enemy in enemies.Where(e => !e.Destroyed)) enemy.Destroy();
        Emit("enemies_removed", new
        {
            map = map.uniqueID, removed = enemies.Count,
            enemies_of = PlayerColonies().Where(c => GenHostility.AnyHostileActiveThreatTo(map, c)).Select(FactionName).ToArray(),
        });
    }

    /// <summary>
    /// Places "name", the ship of the journey offer, on a free tile next to the named caravan "caravan", on every peer. It
    /// belongs to nobody and has no map yet, as in the game's quest: both come with the first caravan that visits it.
    /// For example {"name": "ship", "caravan": "travellers"}.
    /// </summary>
    [DebugAction(Category, "Live: place escape ship", allowedGameStates = AllowedGameStates.Playing)]
    public static void PlaceEscapeShipRequest()
    {
        var request = Request();
        // Refused here, where the runner sees the failure, rather than inside the command.
        RequireNewWorldObjectName(Str(request, "name"));
        ShipTile(Str(request, "caravan"));
        MakeEscapeShip(Str(request, "name"), Str(request, "caravan"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeEscapeShip(string name, string caravan)
    {
        RequireSynchronized("Placing the escape ship must be synchronized");
        RequireNewWorldObjectName(name);
        var ship = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.EscapeShip);
        ship.Tile = ShipTile(caravan);
        Find.WorldObjects.Add(ship);
        Named.worldObjects[name] = ship.ID;
        Emit("escape_ship_placed", new { name, id = ship.ID, tile = ship.Tile.tileId });
    }

    private static PlanetTile ShipTile(string name)
    {
        var caravan = NamedWorldObject(name) as Caravan;
        Require(caravan != null, $"{name} is not a caravan");
        var neighbours = new List<PlanetTile>();
        Find.WorldGrid.GetTileNeighbors(caravan.Tile, neighbours);
        var tile = FreeTile.Pick(neighbours.Select(t => (t.tileId, NotFree(t) ?? (caravan.CanReach(t) ? null : "no path"))),
            $"the caravan's tile {caravan.Tile.tileId}", out var refusal);
        Require(tile >= 0, refusal);
        return neighbours.First(t => t.tileId == tile);
    }

    /// <summary>
    /// Reforms the caravan on the map of the named world object "battle" with everyone it has selected, as the button of
    /// the window does: press the battle's Reform caravan button first. For example {"battle": "battle 1"}.
    /// </summary>
    [DebugAction(Category, "Live: reform after battle", allowedGameStates = AllowedGameStates.Playing)]
    public static void ReformAfterBattle()
    {
        RequireInterface("Reform the caravan from the interface, like a player");
        var map = BattleMap(Str(Request(), "battle"));
        var session = map.MpComp().sessionManager.GetFirstOfType<CaravanFormingSession>();
        Require(session is { reform: true }, "No caravan is being reformed there");
        session.TryReformCaravan();
        Emit("battle_reformed", new { map = map.uniqueID });
    }

    /// <summary>
    /// Removes what earlier cases left on every peer: battles and escape ships with their maps and everyone there, and
    /// every colony's caravans. Factions that aren't enemies forever are neutral to every colony again, so that a later
    /// caravan can meet one of theirs.
    /// </summary>
    [DebugAction(Category, "Live: clear battles", allowedGameStates = AllowedGameStates.Playing)]
    public static void ClearBattlesRequest() => ClearBattles();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearBattles()
    {
        RequireSynchronized("Clearing must be synchronized");
        foreach (var left in Find.WorldObjects.AllWorldObjects.Where(o => o is CaravansBattlefield || o.def == WorldObjectDefOf.EscapeShip
                     || o is Caravan && o.Faction?.IsPlayer == true).ToList())
        {
            // Gone before their map is, or the game would tell the colony that it lost them.
            if (left is MapParent { HasMap: true } place)
                foreach (var pawn in place.Map.mapPawns.AllPawns.ToList().Where(p => !p.Destroyed))
                    pawn.Destroy();
            left.Destroy();
        }
        foreach (var faction in Others().Where(f => !f.def.permanentEnemy))
            foreach (var colony in PlayerColonies())
                foreach (var relation in new[] { faction.RelationWith(colony, allowNull: true), colony.RelationWith(faction, allowNull: true) })
                    if (relation != null) (relation.kind, relation.baseGoodwill) = (FactionRelationKind.Neutral, 0);
        Emit("battles_cleared", new { maps = Find.Maps.Count });
    }
}
