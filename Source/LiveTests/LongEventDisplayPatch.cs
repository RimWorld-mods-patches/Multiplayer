using HarmonyLib;
using Verse;

namespace Multiplayer.LiveTests;

/// <summary>
/// Vanilla holds a synchronous long event with a label until its loading window has been drawn once. On RimWorld
/// 1.7's Waylith engine a game window that is not being shown gets no repaint, so connecting, hosting and join
/// points stall whenever a test window is covered. The test profiles let those events run without the wait; the
/// Multiplayer code they run is unchanged.
/// </summary>
internal static class LongEventDisplayPatch
{
    public static void Apply()
    {
        var getter = AccessTools.PropertyGetter(
            AccessTools.Inner(typeof(LongEventHandler), "QueuedLongEvent"), "ShouldWaitUntilDisplayed");
        new Harmony("rwmt.live-tests.long-event-display")
            .Patch(getter, postfix: new HarmonyMethod(typeof(LongEventDisplayPatch), nameof(NoDisplayWait)));
    }

    private static void NoDisplayWait(ref bool __result) => __result = false;
}
