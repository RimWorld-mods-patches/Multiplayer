using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.API;
using Multiplayer.Client;
using Multiplayer.Client.Persistent;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Forming and reforming caravans: a camp to reform at, Multiplayer's session for the window, and its synced commands,
// sent from the window or by a player who has none open. Only uses what integration has, so that the suite also builds on
// the branch of a fix.
public static partial class Actions
{
    private static void RegisterCaravanForming()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeCamp));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ClearForming));
        StateGroups["forming"] = _ => FormingState();
        // The messages at the top left of this player's screen, which stay there for 13 seconds.
        StateGroups["messages"] = _ => ((List<Message>)AccessTools.Field(typeof(Messages), "liveMessages").GetValue(null))
            .Select(m => m.text).ToArray();
    }

    /// <summary>
    /// Has the caravan "caravan" camp on a free tile next to its own, on every peer: a map named "name", as is its world
    /// object, with the caravan's pawns on it. Ask from the game whose colony owns the caravan.
    /// For example {"caravan": "travellers", "name": "camp"}.
    /// </summary>
    [DebugAction(Category, "Live: camp", allowedGameStates = AllowedGameStates.Playing)]
    public static void CampRequest()
    {
        var request = Request();
        var name = Str(request, "name");
        Require(!Named.maps.ContainsKey(name), $"A map named {name} already exists");
        Require(NamedWorldObject(Str(request, "caravan")) is Caravan caravan && caravan.Faction == Faction.OfPlayer,
            "Only the caravan's owner can camp with it");
        MakeCamp(Str(request, "caravan"), name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeCamp(string caravanName, string name)
    {
        RequireSynchronized("Camping must be synchronized");
        var caravan = (Caravan)NamedWorldObject(caravanName);
        caravan.Tile = FreeTileNextTo(caravan.Tile);
        // As the caravan's camp button does, but inside the command rather than in a long event of its own (RIMW-266).
        var map = StartingGameSetup.GenerateNewMap(() =>
            GetOrGenerateMapUtility.GetOrGenerateMap(caravan.Tile, new IntVec3(75, 1, 75), WorldObjectDefOf.Camp));
        map.Parent.SetFaction(caravan.Faction);
        StartingGameSetup.ClearThreatsOnNewMap(map);
        StartingGameSetup.SterilizeNewMap(map);
        CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop);
        Named.maps[name] = map.uniqueID;
        Named.worldObjects[name] = map.Parent.ID;
        Emit("camped", new { name, id = map.uniqueID, tile = map.Tile.tileId, faction = map.ParentFaction.loadID });
    }

    /// <summary>Removes what an earlier case left on every peer: forming sessions, forming caravans, camps and caravans.</summary>
    [DebugAction(Category, "Live: clear forming", allowedGameStates = AllowedGameStates.Playing)]
    public static void ClearFormingRequest() => ClearForming();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearForming()
    {
        RequireSynchronized("Clearing must be synchronized");
        foreach (var map in Find.Maps)
        {
            if (FormingSession(map) is { } session) map.MpComp().sessionManager.RemoveSession(session);
            foreach (var lord in FormingLords(map).ToList()) CaravanFormingUtility.StopFormingCaravan(lord);
        }
        // Of either colony, whichever player asks.
        foreach (var left in Find.WorldObjects.AllWorldObjects.Where(o => o is Caravan && o.Faction?.IsPlayer == true
                     || o.def == WorldObjectDefOf.Camp || o.def == WorldObjectDefOf.AbandonedCamp).ToList())
            left.Destroy();
        Emit("forming_cleared", new { maps = Find.Maps.Count });
    }

    private static CaravanFormingSession FormingSession(Map map) => map.MpComp().sessionManager.GetFirstOfType<CaravanFormingSession>();

    private static IEnumerable<Lord> FormingLords(Map map) => map.lordManager.lords.Where(l => l.LordJob is LordJob_FormAndSendCaravan);

    // What both games must agree on: each map with its forming session and the caravans that gather on it, and every
    // player's caravan in the world.
    private static object FormingState() => new
    {
        maps = Find.Maps.OrderBy(m => m.uniqueID).ToDictionary(m => MapName(m) ?? "map " + m.uniqueID, m => new
        {
            faction = m.ParentFaction?.loadID,
            session = SessionState(FormingSession(m)),
            gathering = FormingLords(m).Select(l => new { faction = l.faction?.loadID, pawns = l.ownedPawns.Select(ThingName).ToArray() }).ToArray(),
            pawns = m.mapPawns.AllPawnsSpawned.Where(p => p.Faction?.IsPlayer == true).OrderBy(p => p.thingIDNumber)
                .Select(p => $"{ThingName(p)} of {p.Faction.loadID}").ToArray(),
        }),
        caravans = Find.WorldObjects.Caravans.Where(c => c.Faction?.IsPlayer == true).OrderBy(c => c.ID).Select(c => new
        {
            id = c.ID, faction = c.Faction.loadID, tile = c.Tile.tileId, pawns = c.PawnsListForReading.Select(ThingName).ToArray(),
        }).ToArray(),
    };

    private static object SessionState(CaravanFormingSession session) => session == null ? null : new
    {
        id = session.SessionId, faction = session.faction?.loadID, session.reform,
        selects_supplies = session.autoSelectTravelSupplies,
        starting_tile = session.startingTile.tileId, destination_tile = session.destinationTile.tileId,
        counts = session.transferables.Where(t => t.HasAnyThing).Select(t => $"{ThingName(t.AnyThing)}: {t.CountToTransfer}").ToArray(),
    };

    // A neighbour of the map's tile that a caravan can walk to, and that isn't the session's destination already.
    private static PlanetTile RouteTile(Map map)
    {
        var neighbours = new List<PlanetTile>();
        Find.WorldGrid.GetTileNeighbors(map.Tile, neighbours);
        var tile = neighbours.OrderBy(t => t.tileId).FirstOrDefault(t =>
            t != FormingSession(map).destinationTile && Find.WorldReachability.CanReach(map.Tile, t));
        Require(tile != default && tile.Valid, $"No caravan can leave {map.Tile} for a new destination");
        return tile;
    }

    private static TransferableOneWay PawnRow(CaravanFormingSession session, string name)
    {
        var pawn = NamedThing(name);
        var row = session.transferables.FirstOrDefault(t => t.things.Contains(pawn));
        Require(row != null, $"The session doesn't list {name}");
        return row;
    }

    // Under Multiplayer's watch, as the arrows in the window's rows do. It is sent a moment later, not at once.
    private static void SetCount(CaravanFormingSession session, TransferableOneWay row, int count)
    {
        SyncFieldUtil.FieldWatchPrefix();
        SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, row));
        row.AdjustTo(count);
        SyncFieldUtil.FieldWatchPostfix();
    }

    /// <summary>
    /// Sends one synced command of the forming session on the map "map" (by default the home map), from a player who has
    /// no forming window open: "command" is "supplies" (the other setting of the supplies checkbox), "route" (another
    /// destination), "count" (takes the named "pawn" out of the caravan, or into it), "reset", "cancel", "send" or
    /// "reform". For example {"map": "camp", "command": "cancel"}.
    /// </summary>
    [DebugAction(Category, "Live: forming command", allowedGameStates = AllowedGameStates.Playing)]
    public static void FormingCommand()
    {
        RequireInterface("Send a command from the interface, like a player");
        Require(Find.WindowStack.WindowOfType<CaravanFormingProxy>() == null, "This player has a forming window open");
        var request = Request();
        var map = MapByName(Str(request, "map"));
        var session = FormingSession(map);
        Require(session != null, $"No caravan is being formed on {Str(request, "map") ?? "the home map"}");
        var command = Str(request, "command");
        switch (command)
        {
            case "supplies": session.SetAutoSelectTravelSupplies(!session.autoSelectTravelSupplies); break;
            case "route": session.ChooseRoute(RouteTile(map)); break;
            case "count":
                var row = PawnRow(session, Str(request, "pawn"));
                SetCount(session, row, row.CountToTransfer == 0 ? 1 : 0);
                break;
            case "reset": session.Reset(); break;
            case "cancel": session.Cancel(); break;
            case "send": session.TryFormAndSendCaravan(); break;
            case "reform": session.TryReformCaravan(); break;
            default: Require(false, $"\"command\" is supplies, route, count, reset, cancel, send or reform, not {command}"); break;
        }
        Emit("forming_command", new { command, map = map.uniqueID, sender = MP.RealPlayerFaction.loadID, owner = session.faction?.loadID });
    }

    /// <summary>
    /// Uses this player's forming window. "do" is "open" (forms a caravan on the map "map", by default the home map, as the
    /// buttons for it do), "count" (sets the count of the named "pawn" to "count", as the arrows in its row do), "supplies"
    /// (the checkbox), "route" (another destination, as the route planner hands it to the window), "send" (the button, and
    /// yes to its warnings) or "close" (closes the window and leaves the session).
    /// For example {"do": "count", "pawn": "walker", "count": 1}.
    /// </summary>
    [DebugAction(Category, "Live: forming window", allowedGameStates = AllowedGameStates.Playing)]
    public static void FormingWindow()
    {
        RequireInterface("Use the window from the interface, like a player");
        var request = Request();
        var action = Str(request, "do");
        string warning = null;
        if (action == "open")
            // Multiplayer turns it into a session, whose window opens once the command has run.
            Find.WindowStack.Add(new Dialog_FormCaravan(MapByName(Str(request, "map"))));
        else
        {
            var window = Find.WindowStack.WindowOfType<CaravanFormingProxy>();
            // Closing is also how a case makes sure that there is none.
            Require(window != null || action == "close", "This player has no forming window open");
            switch (action)
            {
                case "count":
                    SetCount(window.Session, PawnRow(window.Session, Str(request, "pawn")), Int(request, "count", 1));
                    break;
                case "supplies":
                    window.Session.SetAutoSelectTravelSupplies(!window.Session.autoSelectTravelSupplies);
                    break;
                case "route":
                    window.Notify_ChoseRoute(RouteTile(window.Session.map));
                    break;
                case "send":
                    // The window takes the route over from the session only when it is drawn, and refuses to send without one.
                    Require((PlanetTile)AccessTools.Field(typeof(Dialog_FormCaravan), "destinationTile").GetValue(window) == window.Session.destinationTile,
                        "The window was not drawn since the route was chosen: keep both game windows visible");
                    // Private to vanilla: what the Send button calls.
                    AccessTools.Method(typeof(Dialog_FormCaravan), "TrySend").Invoke(window, null);
                    if (Find.WindowStack.WindowOfType<Dialog_MessageBox>() is { } box)
                    {
                        warning = box.text;
                        Find.WindowStack.TryRemove(box, doCloseSound: false);
                        box.buttonAAction();
                    }
                    break;
                case "close":
                    window?.Close(doCloseSound: false);
                    break;
                default:
                    Require(false, $"\"do\" is open, count, supplies, route, send or close, not {action}");
                    break;
            }
        }
        Emit("forming_window", new { done = action, warning });
    }
}
