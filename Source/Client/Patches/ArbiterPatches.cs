using HarmonyLib;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Reflection;
using Verse;

namespace Multiplayer.Client
{
    [HarmonyPatch]
    static class CancelForArbiter
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Prefs), nameof(Prefs.Save));
            yield return AccessTools.Method(typeof(Section), nameof(Section.RegenerateAllLayers));
            yield return AccessTools.Method(typeof(Map), nameof(Map.MapUpdate));
        }

        static bool Prefix() => !Multiplayer.arbiterInstance;
    }

    // The arbiter never draws, so an event that waits until its loading window was drawn would never run
    [HarmonyPatch(typeof(LongEventHandler.QueuedLongEvent), nameof(LongEventHandler.QueuedLongEvent.ShouldWaitUntilDisplayed), MethodType.Getter)]
    static class NoLongEventDisplayWaitForArbiter
    {
        static void Postfix(ref bool __result) => __result &= !Multiplayer.arbiterInstance;
    }

    // TODO test if this works.
    [HarmonyPatch(typeof(WorldGrid), (nameof(WorldGrid.InitializeGlobalLayers)))]
    static class NoWorldRenderLayersForArbiter
    {
        static bool Prefix() => !Multiplayer.arbiterInstance;

        static void Postfix(WorldGrid __instance)
        {
            if (Multiplayer.arbiterInstance)
                __instance.globalLayers.Clear();
        }
    }

    // TODO: Test if it works in 1.6, we may need a way to fully prevent the layers from being initialized
    [HarmonyPatch(typeof(PlanetLayer), nameof(PlanetLayer.InitializeLayer))]
    static class NoPlanetRenderLayersForArbiter
    {
        static void Postfix(PlanetLayer __instance)
        {
            if (Multiplayer.arbiterInstance)
                __instance.WorldDrawLayers.Clear();
        }
    }
}
