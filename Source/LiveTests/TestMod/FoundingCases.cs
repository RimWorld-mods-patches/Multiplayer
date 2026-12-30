using System;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.API;
using Multiplayer.Client;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// What each game gives a colony that a player founds. Only uses what integration has, so that the suite also builds
// without the fix.
public static partial class Actions
{
    private static void RegisterFounding()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SetCropYield));
        ColonyFields.Add((request, _, shared) =>
        {
            if (Flag(request, "founding")) shared["founding"] = Founding();
        });
    }

    /// <summary>
    /// Halves the crop yield of the asking player's colony in every game, as its own difficulty. The spectators keep theirs,
    /// so a new colony shows whose storyteller it got.
    /// </summary>
    [DebugAction(Category, "Live: own difficulty", allowedGameStates = AllowedGameStates.Playing)]
    public static void OwnDifficultyRequest()
    {
        RequireMultifaction();
        SetCropYield(MP.RealPlayerFaction.loadID, 0.5f);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetCropYield(int colony, float factor)
    {
        RequireSynchronized("The difficulty must be synchronized");
        MP.WorldComp.factionData[colony].storyteller.difficulty.cropYieldFactor = factor;
        Emit("own_difficulty", new { colony, crop_yield = factor });
    }

    // The colonists can still be in their drop pods.
    private static object Founding() => new
    {
        ideoligions = Find.IdeoManager.IdeosListForReading.Select(i => i.id).ToArray(),
        spectators = new
        {
            ideoligion = MP.WorldComp.spectatorFaction.ideos.PrimaryIdeo?.id,
            crop_yield = CropYield(MP.WorldComp.spectatorFaction),
        },
        colonies = PlayerColonies().Select(FoundedColony).ToArray(),
    };

    private static float CropYield(Faction f) => MP.WorldComp.factionData[f.loadID].storyteller.difficulty.cropYieldFactor;

    private static object FoundedColony(Faction f) => new
    {
        id = f.loadID,
        ideoligion = f.ideos.PrimaryIdeo?.id,
        crop_yield = CropYield(f),
        colonists = Find.Maps.SelectMany(m => m.mapPawns.AllPawns)
            .Where(p => p.Faction == f && p.RaceProps.Humanlike)
            .OrderBy(p => p.thingIDNumber)
            .Select(p => new
            {
                id = p.thingIDNumber, ideoligion = p.Ideo?.id, certainty = p.ideo == null ? 0 : Math.Round(p.ideo.Certainty, 4),
                earlier_ideoligions = p.ideo?.PreviousIdeos.Select(i => i.id).ToArray(),
                needs = p.needs.AllNeeds.OrderBy(n => n.def.defName)
                    .Select(n => $"{n.def.defName} {Math.Round(n.CurLevel, 4)}").ToArray(),
            }).ToArray(),
    };
}
