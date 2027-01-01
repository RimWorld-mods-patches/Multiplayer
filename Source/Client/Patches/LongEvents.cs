using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Patches
{
    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent),
        typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
    static class MarkLongEvents
    {
        private static MethodInfo MarkerMethod = AccessTools.Method(typeof(MarkLongEvents), nameof(Marker));

        static void Prefix(ref Action action, string textKey)
        {
            if (Multiplayer.Client is { State: ConnectionStateEnum.ClientPlaying } && (Multiplayer.Ticking || Multiplayer.ExecutingCmds || textKey == "MpSaving"))
            {
                action += Marker;
            }
        }

        private static void Marker()
        {
        }

        public static bool IsTickMarked(Action action)
        {
            return action?.GetInvocationList()?.Any(d => d.Method == MarkerMethod) ?? false;
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.LongEventsUpdate))]
    static class NewLongEvent
    {
        static void Prefix(out bool __state)
        {
            __state = MarkLongEvents.IsTickMarked(LongEventHandler.currentEvent?.eventAction);
        }

        static void Postfix(bool __state)
        {
            if (Multiplayer.Client == null) return;

            // Observe the event's lifetime at the update boundary. Completion can
            // also clear the event after an exception, without running finish callbacks.
            var marked = MarkLongEvents.IsTickMarked(LongEventHandler.currentEvent?.eventAction);
            if (__state != marked)
                Multiplayer.Client.Send(new ClientFreezePacket(marked));
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), [typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action)])]
    static class LongEventAlwaysSync
    {
        static void Prefix(ref bool doAsynchronously, ref Action action, Action callback)
        {
            if (Multiplayer.ExecutingCmds)
            {
                doAsynchronously = false;

                // Callback is only called in asynchronous long events and will be skipped in
                // a synchronous ones. Make sure they are called after the actual action.
                if (callback != null)
                    action += callback;
            }
        }
    }

    /// <summary>
    /// The factions of the commands that queued long events. A long event runs after its command, when each player's own
    /// faction is active again, so it would change goodwill or generate a map for another faction in each game.
    /// An event queued by another event gets no faction, because no command is running then. No command of the game is
    /// known to do this. If one does, record the faction of the outer event for the inner one.
    /// </summary>
    static class LongEventFactions
    {
        // By the action that LongEventHandler keeps. The action isn't wrapped to set the faction, as that would hide the
        // marker of MarkLongEvents. Weak, as an event can be dropped without running.
        private static readonly ConditionalWeakTable<Action, Faction> factions = new();

        public static void Record(Action action, Faction faction)
        {
            factions.Remove(action);
            factions.Add(action, faction);
        }

        public static bool TryGet(Action action, out Faction faction)
        {
            faction = null;
            return action != null && factions.TryGetValue(action, out faction);
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent),
        typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
    static class RecordLongEventFaction
    {
        // A postfix gets the action as all prefixes left it
        static void Postfix(Action action)
        {
            if (Multiplayer.Client == null || !Multiplayer.ExecutingCmds || !Multiplayer.GameComp.multifaction) return;

            // Commands without a faction, such as join points, run as the spectators
            if (action != null && Faction.OfPlayer.CanOwnThings())
                LongEventFactions.Record(action, Faction.OfPlayer);
        }
    }

    // LongEventAlwaysSync makes all long events of commands synchronous
    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.UpdateCurrentSynchronousEvent))]
    static class ApplyLongEventFaction
    {
        static void Prefix(out bool __state)
        {
            __state = false;

            var ev = LongEventHandler.currentEvent;
            if (Multiplayer.Client == null || ev.ShouldWaitUntilDisplayed) return;
            if (!LongEventFactions.TryGet(ev.eventAction, out var faction)) return;

            Multiplayer.game.SetActiveFaction(faction);
            __state = true;
        }

        // Not the faction from before the event: the event can change the player's faction or load another game
        static void Finalizer(bool __state)
        {
            if (__state && Multiplayer.game?.RealPlayerFaction is { } realFaction)
                Multiplayer.game.SetActiveFaction(realFaction);
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.UpdateCurrentAsynchronousEvent))]
    public static class PatchUpdateCurrentAsynchronousEventCleanUpOrder
    {
        readonly static MethodInfo OrginalMethod = AccessTools.Method(typeof(LongEventHandler), nameof(LongEventHandler.ExecuteToExecuteWhenFinished));
        readonly static MethodInfo ReplacementMethod = AccessTools.Method(typeof(PatchUpdateCurrentAsynchronousEventCleanUpOrder), nameof(ReorderCleanupCode));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(OrginalMethod))
                {
                    yield return new CodeInstruction(OpCodes.Call, ReplacementMethod);
                    yield return new CodeInstruction(OpCodes.Ret);
                }
                else
                    yield return instruction;
            }
        }

        public static void ReorderCleanupCode()
        {
            Action callback = LongEventHandler.currentEvent.callback;

            LongEventHandler.currentEvent = null;
            LongEventHandler.eventThread = null;
            LongEventHandler.levelLoadOp = null;

            LongEventHandler.ExecuteToExecuteWhenFinished();

            if (callback != null)
                callback();
        }
    }
}
