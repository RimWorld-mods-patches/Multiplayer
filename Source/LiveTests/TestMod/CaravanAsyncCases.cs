using System.Linq;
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

    // Read in one go with the maps' ticks and Multiplayer's timer, so that a case can tell each clock's speed.
    private static object TravelSnapshot() => new
    {
        ticks = MP.AsyncWorldTime.worldTicks,
        caravans = Find.WorldObjects.Caravans.Where(c => c.Faction?.IsPlayer == true).OrderBy(c => c.ID).ToDictionary(WorldObjectName, c => new
        {
            colony = c.Faction.loadID,
            // What is left of the way to the next tile, too: a tile can take thousands of ticks.
            way = new { tile = c.Tile.tileId, moving = c.pather.Moving, cost_left = c.pather.nextTileCostLeft },
            needs = c.PawnsListForReading.Where(p => p.needs != null).ToDictionary(ThingName,
                p => p.needs.AllNeeds.ToDictionary(n => n.def.defName, n => n.CurLevel)),
        }),
    };
}
