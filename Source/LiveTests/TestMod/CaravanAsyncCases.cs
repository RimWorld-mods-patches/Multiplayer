using System.Linq;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// What goes on in the world while a map stands still: the world's own clock, and how far each player's caravan got and what
// its pawns need. Only uses what integration has, so that the suite also builds on the branch of a fix.
public static partial class Actions
{
    private static void RegisterCaravanAsync() =>
        SnapshotFields.Add(snapshot => snapshot["travel"] = GameReady && MP.Client != null && MP.game != null && MP.AsyncWorldTime != null
            ? TravelSnapshot() : null);

    // Whether a caravan rests depends on the hour, and a caravan lives by the world's clock.
    private static object TravelSnapshot()
    {
        var now = TimeSnapshot.Current();
        (now with { ticks = MP.AsyncWorldTime.worldTicks }).Set();
        try
        {
            return ReadTravel();
        }
        finally
        {
            now.Set();
        }
    }

    // Read in one go with the maps' ticks and Multiplayer's timer, so that a case can tell each clock's speed.
    private static object ReadTravel() => new
    {
        ticks = MP.AsyncWorldTime.worldTicks,
        caravans = Find.WorldObjects.Caravans.Where(c => c.Faction?.IsPlayer == true).OrderBy(c => c.ID).ToDictionary(WorldObjectName, c => new
        {
            colony = c.Faction.loadID,
            // What is left of the way to the next tile, too: a tile can take thousands of ticks.
            way = new
            {
                tile = c.Tile.tileId, next = c.pather.nextTile.tileId, moving = c.pather.Moving,
                cost_left = c.pather.nextTileCostLeft, cost_total = c.pather.nextTileCostTotal,
            },
            rests = c.NightResting,
            needs = c.PawnsListForReading.Where(p => p.needs != null).ToDictionary(ThingName,
                p => p.needs.AllNeeds.ToDictionary(n => n.def.defName, n => n.CurLevel)),
        }),
    };
}
