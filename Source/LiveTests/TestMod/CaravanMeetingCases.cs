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
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Caravan meetings, demands and splits: a caravan with goods and a name of its own, the window of a meeting, and that of a
// split. Only uses what integration has, so that the suite also builds on the branch of a fix.
public static partial class Actions
{
    private static void RegisterCaravanMeetings()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(StockCaravan));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ClearMeetings));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GiveUpHome));
        StateGroups["meetings"] = _ => MeetingState();
    }

    /// <summary>
    /// Gives the named caravan "caravan" that much "silver" in place of its weapons and goods, and shows its name in the game,
    /// on every peer, so that a dialog's text tells whose it is. A demand can then only ask for the silver: when it asks for
    /// another thing first, the stack of silver can be too much for the rest, and the game makes no demand.
    /// For example {"caravan": "travellers", "silver": 400}.
    /// </summary>
    [DebugAction(Category, "Live: stock caravan", allowedGameStates = AllowedGameStates.Playing)]
    public static void StockCaravanRequest()
    {
        var request = Request();
        Require(NamedWorldObject(Str(request, "caravan")) is Caravan, $"{Str(request, "caravan")} is not a caravan");
        StockCaravan(Str(request, "caravan"), Int(request, "silver", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void StockCaravan(string name, int silver)
    {
        RequireSynchronized("Stocking a caravan must be synchronized");
        var caravan = (Caravan)NamedWorldObject(name);
        caravan.Name = name;
        var left = new List<string>();
        foreach (var pawn in caravan.PawnsListForReading)
            foreach (var thing in pawn.equipment?.AllEquipmentListForReading.Concat<Thing>(pawn.inventory.innerContainer).ToList() ?? [])
            {
                left.Add($"{thing.LabelCap} ({thing.MarketValue * thing.stackCount:F0})");
                thing.Destroy();
            }
        if (silver > 0)
        {
            var stack = ThingMaker.MakeThing(ThingDefOf.Silver);
            stack.stackCount = silver;
            CaravanInventoryUtility.GiveThing(caravan, stack);
        }
        Emit("caravan_stocked", new { name, silver = Silver(caravan), left });
    }

    /// <summary>
    /// Gives up this player's settlement with the named "map" on every peer, as its button does after the question whether to,
    /// for example {"map": "B"}. Everyone on the map is gone first: the game would keep who is in an ancient casket there, and
    /// fail to put them into the next caravan that it makes of such people.
    /// </summary>
    [DebugAction(Category, "Live: give up home", allowedGameStates = AllowedGameStates.Playing)]
    public static void GiveUpHomeRequest()
    {
        var map = MapByName(Str(Request(), "map"));
        Require(map.Parent is Settlement && map.ParentFaction == Faction.OfPlayer, "A player can only give up a settlement of their own");
        GiveUpHome((Settlement)map.Parent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GiveUpHome(Settlement home)
    {
        RequireSynchronized("Giving up a home must be synchronized");
        foreach (var pawn in home.Map.mapPawns.AllPawns.ToList().Where(p => !p.Destroyed)) pawn.Destroy();
        AccessTools.Method(typeof(SettlementAbandonUtility), "Abandon").Invoke(null, [home]);
        Emit("home_given_up", new { tile = home.Tile.tileId });
    }

    private static int Silver(Caravan caravan) =>
        CaravanInventoryUtility.AllInventoryItems(caravan).Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);

    /// <summary>
    /// Ends what an earlier case left on every peer: the world's sessions, such as a trade or a split, their windows and every
    /// open dialog, and what <see cref="ClearBattles"/> removes, the caravans among it.
    /// </summary>
    [DebugAction(Category, "Live: clear meetings", allowedGameStates = AllowedGameStates.Playing)]
    public static void ClearMeetingsRequest() => ClearMeetings();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearMeetings()
    {
        RequireSynchronized("Clearing must be synchronized");
        // Whatever kinds of sessions this build has.
        foreach (var session in MP.WorldComp.sessionManager.AllSessions.ToList()) MP.WorldComp.sessionManager.RemoveSession(session);
        foreach (var window in Find.WindowStack.Windows.Where(w => w is Dialog_NodeTree or TradingWindow or CaravanSplittingProxy).ToList())
            window.Close(doCloseSound: false);
        // The game can make a later colonist from a pawn whose caravan is gone. They must not be reported by the old name.
        var gone = Find.WorldObjects.Caravans.Where(c => c.Faction?.IsPlayer == true)
            .SelectMany(c => c.PawnsListForReading).Select(p => p.thingIDNumber).ToHashSet();
        foreach (var name in Named.ids.Where(n => gone.Contains(n.Value)).Select(n => n.Key).ToList()) Named.ids.Remove(name);
        ClearBattles();
        Emit("meetings_cleared", new { });
    }

    // What both games must agree on: every player's caravan with its silver, the world's sessions and the open trades.
    private static object MeetingState() => new
    {
        caravans = Find.WorldObjects.Caravans.Where(c => c.Faction?.IsPlayer == true).OrderBy(c => c.ID).Select(c => new
        {
            name = WorldObjectName(c), colony = c.Faction.loadID, tile = c.Tile.tileId, silver = Silver(c),
            pawns = c.PawnsListForReading.Select(ThingName).ToArray(),
        }).ToArray(),
        sessions = MP.WorldComp.sessionManager.AllSessions.Select(s => $"{s.GetType().Name} {s.SessionId}").ToArray(),
        trades = TradesReport(),
    };

    // The options that belong to other sessions than a meeting. A fix gives its option for a meeting a text of its own, which
    // may have no translation yet, so a meeting's is told by not being one of these.
    private static readonly string[] OtherSessions = ["MpTradingSession", "MpCaravanSplittingSession", "MpCaravanFormingSession"];

    /// <summary>
    /// Sets this player's window of a caravan meeting or demand aside, or brings it back. "do" is "close", which closes it as
    /// Escape does and is refused when a player could not close it, or "reopen", which chooses the meeting of the named
    /// "caravan" on its Dialogs button. For example {"do": "reopen", "caravan": "travellers"}.
    /// </summary>
    [DebugAction(Category, "Live: meeting window", allowedGameStates = AllowedGameStates.Playing)]
    public static void MeetingWindow()
    {
        RequireInterface("Use the window from the interface, like a player");
        var request = Request();
        var action = Str(request, "do");
        switch (action)
        {
            case "close":
                var dialog = Find.WindowStack.WindowOfType<Dialog_NodeTree>();
                Require(dialog != null, "This player has no dialog open");
                Require(dialog.closeOnCancel || dialog.doCloseX, "A player cannot close this dialog without an answer");
                dialog.Close(doCloseSound: false);
                break;
            case "reopen":
                var name = Str(request, "caravan");
                var caravan = NamedWorldObject(name);
                var options = BarGroups().FirstOrDefault(g => g.Caravan == caravan)?.Options
                    .Where(o => !OptionKeys(o.Label).Intersect(OtherSessions).Any()).ToList();
                Require(options is { Count: 1 }, $"The Dialogs button of {name} should offer one meeting, and offers: "
                    + LabelledOptions.Names(options?.Select(o => o.Label) ?? []));
                options[0].Chosen(colonistOrdering: false, null);
                break;
            default:
                Require(false, $"\"do\" is close or reopen, not {action}");
                break;
        }
        Emit("meeting_window", new { done = action });
    }

    /// <summary>
    /// Uses this player's window for splitting a caravan. "do" is "move", which puts the named "pawn" into the new caravan, as
    /// the arrow in its row does, or "accept", the button. For example {"do": "move", "pawn": "walker"}.
    /// </summary>
    [DebugAction(Category, "Live: split window", allowedGameStates = AllowedGameStates.Playing)]
    public static void SplitWindow()
    {
        RequireInterface("Use the window from the interface, like a player");
        var request = Request();
        var action = Str(request, "do");
        var session = Find.WindowStack.WindowOfType<CaravanSplittingProxy>()?.session;
        Require(session != null, "This player has no window for splitting a caravan open");
        switch (action)
        {
            case "move":
                var row = session.GetTransferableByThingId(NamedThing(Str(request, "pawn")).thingIDNumber);
                Require(row != null, $"The caravan has no {Str(request, "pawn")}");
                // Under Multiplayer's watch, as the arrows do. It is sent a moment later, not at once.
                SyncFieldUtil.FieldWatchPrefix();
                SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, row));
                row.AdjustTo(1);
                SyncFieldUtil.FieldWatchPostfix();
                break;
            case "accept":
                session.AcceptSplitSession();
                break;
            default:
                Require(false, $"\"do\" is move or accept, not {action}");
                break;
        }
        Emit("split_window", new { done = action });
    }
}
