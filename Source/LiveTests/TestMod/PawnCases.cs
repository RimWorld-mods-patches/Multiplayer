using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Common;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

public static partial class Actions
{
    private static object GeneratedPawnSnapshot(Map map, FixtureState state)
    {
        var pawn = map?.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == state.generatedPawnId);
        return pawn == null ? null : new { id = pawn.thingIDNumber, name = pawn.Name.ToStringFull,
            name_hash = pawn.Name.GetHashCode(), kind = pawn.kindDef.defName, faction = pawn.Faction.loadID };
    }

    [DebugAction(Category, "Live: generate pawn", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GeneratePawnRequest() => GeneratePawn();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GeneratePawn()
    {
        Require(MP.ExecutingCmds, "Pawn generation must be synchronized");
        Require(Fixture.generatedPawnId == -1, "Pawn fixture already exists");
        var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
        var cell = GenRadial.RadialCellsAround(Map.Center, 20, true).First(c => c.InBounds(Map) && c.Standable(Map));
        GenSpawn.Spawn(pawn, cell, Map);
        Fixture.generatedPawnId = pawn.thingIDNumber;
        Fixture.sequence++;
        Emit("pawn_generated", GeneratedPawnSnapshot(Map, Fixture));
    }

    [DebugAction(Category, "Live: save archive", allowedGameStates = AllowedGameStates.Playing)]
    public static void SaveArchive()
    {
        Require(Autosaving.SaveGameToFile_Overwrite("MP-LiveTests", false), "Multiplayer save failed");
        var path = Path.Combine(MP.ReplaysDir, "MP-LiveTests.zip");
        Emit("archive_saved", new { sequence = Fixture.sequence, path, bytes = new FileInfo(path).Length });
    }
}
