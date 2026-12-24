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
    /// A command has popped its faction by the time a long event it queued actually runs, so the
    /// body would execute as whatever faction each client happens to hold — divergent goodwill,
    /// map generation context and colonist selection. The acting faction is recorded against the
    /// queued event here and pushed around the body by <see cref="ApplyLongEventFaction"/>.
    ///
    /// The queued action is deliberately left alone rather than wrapped: wrapping replaces the
    /// multicast delegate, which hides <see cref="MarkLongEvents"/>'s marker from
    /// <see cref="MarkLongEvents.IsTickMarked"/> and silently stops the freeze packets that
    /// bracket the event.
    /// </summary>
    static class LongEventFactionScope
    {
        // Keyed on the delegate LongEventHandler stores, so an event that is never queued or
        // never runs simply falls out with it.
        internal static readonly ConditionalWeakTable<Action, Faction> Owners = new();
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent),
        typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
    static class RecordLongEventFaction
    {
        // Postfix, so every other prefix has finished rewrapping and this is the delegate
        // LongEventHandler kept.
        static void Postfix(Action action)
        {
            if (Multiplayer.Client == null || !Multiplayer.ExecutingCmds || action == null) return;

            var owner = Faction.OfPlayer;
            if (owner == null || owner == Multiplayer.WorldComp?.spectatorFaction)
                return;

            LongEventFactionScope.Owners.Remove(action);
            LongEventFactionScope.Owners.Add(action, owner);
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.UpdateCurrentSynchronousEvent))]
    static class ApplyLongEventFaction
    {
        static void Prefix(out bool __state)
        {
            __state = false;

            var ev = LongEventHandler.currentEvent;
            // Vanilla returns without running anything while it waits to be displayed.
            if (ev == null || ev.ShouldWaitUntilDisplayed || ev.eventAction == null) return;

            if (!LongEventFactionScope.Owners.TryGetValue(ev.eventAction, out var owner)) return;

            ((Map)null).PushFaction(owner, force: true);
            __state = true;
        }

        static void Finalizer(bool __state)
        {
            if (__state)
                FactionExtensions.PopFaction();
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
