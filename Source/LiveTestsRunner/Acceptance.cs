using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Multiplayer.LiveTestsRunner;

internal static partial class Acceptance
{
    private static readonly string[] FixtureKeys =
        ["map_id", "thing_id", "zone_id", "sequence", "stack_count", "allows_steel", "pawns", "generated_pawn", "second_map_id"];

    public static bool FixturesEqual(JsonObject a, JsonObject b) =>
        FixtureKeys.All(k => JsonNode.DeepEquals(a[k], b[k]));

    public static JsonObject Fixture(JsonObject snapshot) =>
        new(FixtureKeys.Select(k => KeyValuePair.Create(k, snapshot[k]?.DeepClone())));

    /// <summary>Both peers playing, caught up, not desynced, and holding identical fixture state.</summary>
    public static void AssertPair(IReadOnlyList<JsonObject> pair)
    {
        foreach (var value in pair)
            if ((bool?)value["connected"] != true || (bool?)value["desynced"] != false || (bool?)value["simulating"] != false
                || (value["players"] as JsonArray)?.Count != 2)
                throw new CaseFailure("Peers must both be playing, caught up and not desynced: " + Show(pair));
        if (!JsonNode.DeepEquals(pair[0]["players"], pair[1]["players"]))
            throw new CaseFailure("Player lists differ: " + Show(pair));
        if (!FixturesEqual(pair[0], pair[1]))
            throw new CaseFailure("Peer fixtures differ: " + Show(pair));
    }

    public static string Show(IEnumerable<JsonObject> pair) => string.Join(" | ", pair.Select(p => p.ToJsonString()));

    /// <summary>
    /// ERROR/FATAL lines, plus Multiplayer network errors, which its logger writes inside INFO lines. An exception's
    /// first stack frame is appended after " | ", so a known issue can tell apart errors whose message is generic.
    /// </summary>
    public static IEnumerable<string> LoggedErrors(string text)
    {
        var lines = Peer.Ansi().Replace(text, "").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (!ErrorLine().IsMatch(lines[i]) && !lines[i].Contains("INFO MpServerLog Error:")) continue;
            // RimWorld puts a [Ref ...] line between the message and the trace.
            var frame = lines.Skip(i + 1).Take(2).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("at "));
            yield return frame == null ? lines[i] : lines[i] + " | " + frame;
        }
    }

    [GeneratedRegex(@"^\d\d:\d\d:\d\d\s+(ERROR|FATAL)\b")]
    private static partial Regex ErrorLine();
}

internal sealed class CaseFailure(string message) : Exception(message);

/// <summary>A case this machine cannot run, such as one that needs a game window shown. Stops the batch without failing it.</summary>
internal sealed class CaseBlocked(string message) : Exception(message);

internal sealed record KnownIssue(string Id, Regex Pattern, string Description)
{
    public static IReadOnlyList<KnownIssue> LoadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("known-issues.json")!;
        return Parse(new StreamReader(stream).ReadToEnd());
    }

    public static IReadOnlyList<KnownIssue> Parse(string json) =>
        JsonNode.Parse(json)!.AsArray().Select(n => new KnownIssue((string)n!["id"]!,
            new Regex((string)n["pattern"]!), (string)n["description"]!)).ToList();

    public static KnownIssue? Match(IEnumerable<KnownIssue> issues, string line) =>
        issues.FirstOrDefault(i => i.Pattern.IsMatch(line));
}
