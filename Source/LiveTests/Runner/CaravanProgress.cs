using System.Text.Json.Nodes;

namespace LiveTests.Runner;

internal static class CaravanProgress
{
    // CY01 checks the world's speed separately. B's caravan must use every tick of that world.
    public static string? Problem(JsonNode first, JsonNode second, string colony, string name)
    {
        var label = $"{colony}'s caravan {name}";
        if (first["caravans"]![name] is not { } before || second["caravans"]![name] is not { } after)
            return $"setup: {label} is missing";
        var start = before["way"]!;
        var end = after["way"]!;
        if ((bool)before["rests"]! || (bool)after["rests"]! || !(bool)start["moving"]! || !(bool)end["moving"]!)
            return $"setup: {label} rests or has nowhere to go";

        // RimWorld caps a leg at 30000 ticks. WorldObject updates batch up to 15 ticks (VTRSync.MaximumVtr).
        static double TravelTicks(JsonNode way, string cost) =>
            (double)way[cost]! / Math.Max(1, (double)way["cost_total"]! / 30000);
        const int batch = 15;
        var elapsed = (int)second["ticks"]! - (int)first["ticks"]!;
        var progress = TravelTicks(start, "cost_left") - TravelTicks(end, "cost_left");
        var allowance = batch;
        if ((int)start["tile"]! != (int)end["tile"]!)
        {
            if ((int)start["next"]! != (int)end["tile"]!)
                return $"setup: {label} went beyond the next tile between samples";
            // The last payment can overshoot zero. The following update enters the tile without paying.
            progress += TravelTicks(end, "cost_total");
            allowance += 2 * batch;
        }
        return progress > 0 && progress >= elapsed - allowance && progress <= elapsed + batch
            ? null : $"{label} travelled {progress:0.#} ticks in {elapsed} world ticks";
    }
}
