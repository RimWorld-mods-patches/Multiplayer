using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Common;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Three commands on one tick: for the first map, the world and the second map. Each changes the fixture's stack so that
// another order gives another count.
public static partial class Actions
{
    /// <summary>
    /// {"on": true}: the server makes a join point for a joining player, unless the last one is less than 30 work ticks
    /// old. It is Multiplayer's default, but the harness hosts without it.
    /// </summary>
    [DebugAction(Category, "Live: join point on join", allowedGameStates = AllowedGameStates.Playing)]
    public static void JoinPointOnJoin()
    {
        Require(MP.LocalServer != null, "The server's settings are the host's");
        var on = Flag(Request(), "on");
        if (on) MP.LocalServer.settings.autoJoinPoint |= AutoJoinPointFlags.Join;
        else MP.LocalServer.settings.autoJoinPoint &= ~AutoJoinPointFlags.Join;
        Emit("join_point_on_join", new { on });
    }

    /// <summary>The work ticks since the last join point, as the server counts them.</summary>
    [DebugAction(Category, "Live: join point age", allowedGameStates = AllowedGameStates.Playing)]
    public static void JoinPointAge()
    {
        Require(MP.LocalServer != null, "The host has the server");
        Emit("join_point_age", new { work_ticks = MP.LocalServer.workTicks - MP.LocalServer.worldData.lastJoinPointAtTick });
    }

    [DebugAction(Category, "Live: same tick commands", allowedGameStates = AllowedGameStates.Playing)]
    public static void SameTickCommands()
    {
        Require(MP.LocalServer != null, "The host sends the commands: it can hold its server");
        Require(Fixture.commandOrder.Count == 0, "The commands already ran");
        var second = Find.Maps.First(m => m.uniqueID == Named.maps["second"]);
        var home = Map;
        // The server gives a command its tick when it takes it from its queue, and its clock stands still while it empties
        // the queue. So it is held until all three wait there, and they get the same tick.
        var holding = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        MP.LocalServer.Enqueue(() =>
        {
            holding.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        });
        try
        {
            Require(holding.Wait(TimeSpan.FromSeconds(10)), "The server did not stop for the commands");
            AddFromMap(home, 1);
            DoubleFromWorld();
            AddFromMap(second, 3);
        }
        finally
        {
            release.Set();
        }
        Emit("same_tick_commands_sent", new { home = home.uniqueID, second = second.uniqueID });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AddFromMap(Map map, int count)
    {
        Require(MP.ExecutingCmds, "Stack change must execute through Multiplayer synchronization");
        Stack.stackCount += count;
        Fixture.commandOrder.Add($"map {map.uniqueID}@{TickPatch.Timer}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DoubleFromWorld()
    {
        Require(MP.ExecutingCmds, "Stack change must execute through Multiplayer synchronization");
        Stack.stackCount *= 2;
        Fixture.commandOrder.Add($"world@{TickPatch.Timer}");
    }
}
