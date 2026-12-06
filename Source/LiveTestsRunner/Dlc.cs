using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

/// <summary>A RimWorld expansion, named as the test mod reports it in the snapshot's "dlc" list.</summary>
internal enum Dlc { Royalty, Ideology, Biotech, Anomaly, Odyssey }

internal static class DlcGate
{
    public static IEnumerable<Dlc> Active(JsonObject snapshot) =>
        (snapshot["dlc"] as JsonArray ?? []).Select(n => Enum.TryParse<Dlc>((string?)n, out var d) ? (Dlc?)d : null)
            .OfType<Dlc>();

    // Not loaded covers both causes: the DLC is not installed, or --dlc left it out.
    public static string Detail(IReadOnlyCollection<Dlc> missing) =>
        $"needs {string.Join(" and ", missing)}, which {(missing.Count == 1 ? "is" : "are")} not loaded";
}
