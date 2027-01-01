using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Persistent;

/// <summary>
/// Holds the camera of every player whose caravan an encounter isn't, while its incident and its outcome run.
///
/// Both run in every game and jump to the caravan, or to the pawns on the new battle map. That is right for the player who
/// met somebody, and wrong for everyone else. With multifaction off every player owns the caravan, and nothing is held.
///
/// Attack only queues a long event, which runs after the command. The event gets its faction from
/// <c>LongEventFactions</c>, and whether to hold the camera from <see cref="CaravanEncounterLongEventCamera"/>.
/// </summary>
public static class CaravanEncounterOutcomeScope
{
    /// <summary>Set only while an encounter this client does not own is running its incident or outcome.</summary>
    internal static bool holdingCamera;

    /// <summary>Whether the caravan in <paramref name="parms"/> belongs to the faction this client plays.</summary>
    public static bool OwnedLocally(IncidentParms parms)
    {
        if (parms?.target is not Caravan caravan)
            return true;

        return caravan.Faction != null && caravan.Faction == Multiplayer.RealPlayerFaction;
    }

    /// <summary>Holds this client's camera still for the span of an incident it does not own.</summary>
    public static void BeginIncident() => holdingCamera = true;

    public static void EndIncident() => holdingCamera = false;

    /// <summary>Runs an encounter's outcome, and holds the camera unless the encounter is this player's.</summary>
    public static void RunOutcome(bool ownedLocally, Action body)
    {
        bool previous = holdingCamera;
        holdingCamera = !ownedLocally;

        try
        {
            body();
        }
        finally
        {
            holdingCamera = previous;
        }
    }
}

[HarmonyPatch]
static class CaravanEncounterCameraLock
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(CameraJumper), nameof(CameraJumper.TrySelect));
        yield return AccessTools.Method(typeof(CameraJumper), nameof(CameraJumper.TryJumpAndSelect));
        yield return AccessTools.Method(
            typeof(CameraJumper),
            nameof(CameraJumper.TryJump),
            new[] { typeof(GlobalTargetInfo), typeof(CameraJumper.MovementMode) });
    }

    static bool Prefix() => !CaravanEncounterOutcomeScope.holdingCamera;
}

/// <summary>The long events that were queued while the camera was held, and hold it again when they run.</summary>
static class CaravanEncounterLongEventCamera
{
    // By the action, which isn't wrapped for the same reason as in LongEventFactions
    private static readonly ConditionalWeakTable<Action, object> holding = new();

    public static void Record(Action action)
    {
        holding.Remove(action);
        holding.Add(action, true);
    }

    public static bool Holds(Action action) => action != null && holding.TryGetValue(action, out _);
}

[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent),
    typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
static class RecordLongEventCamera
{
    // A postfix gets the action as all prefixes left it
    static void Postfix(Action action)
    {
        if (CaravanEncounterOutcomeScope.holdingCamera && action != null)
            CaravanEncounterLongEventCamera.Record(action);
    }
}

// LongEventAlwaysSync makes all long events of commands synchronous
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.UpdateCurrentSynchronousEvent))]
static class ApplyLongEventCamera
{
    static void Prefix(out bool __state)
    {
        __state = CaravanEncounterLongEventCamera.Holds(LongEventHandler.currentEvent?.eventAction);
        if (__state)
            CaravanEncounterOutcomeScope.holdingCamera = true;
    }

    static void Finalizer(bool __state)
    {
        if (__state)
            CaravanEncounterOutcomeScope.holdingCamera = false;
    }
}
