using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// A second colony is founded, and then nobody touches the game for most of a day. What differs from the start, such as how
/// much a colonist wants to relax, shows only once somebody acts on it. It runs with and without Multiplayer's arbiter: with
/// one, a player who joins gets the arbiter's game, and so nothing makes the host's equal to it again.
/// </summary>
internal sealed class LongGameSuite : MultiplayerSuite
{
    private const string ColonyB = "Live colony B", MapB = "B";
    private const int Ticks = 20000;

    /// <summary>How long a slow PC may take for them.</summary>
    private const int RunSeconds = 600;

    private static SuiteDefinition Define(string name, string description, bool arbiter) => Define(name, description, [],
        (h, c, t) => new LongGameSuite(h, c, t, arbiter), startingGame: StartingGame.For("caravan-attack"), arbiter: arbiter);

    public static readonly SuiteDefinition[] Definitions =
    [
        Define("long-game", "Two colonies: founding the second, and a day without orders", arbiter: false),
        Define("long-game-arbiter", "Two colonies with an arbiter: founding the second, and a day without orders", arbiter: true),
    ];

    private readonly string founding, running;

    private LongGameSuite(Peer hostPeer, Peer clientPeer, CancellationToken token, bool arbiter) : base(hostPeer, clientPeer, token)
    {
        (founding, running) = arbiter ? ("LG03", "LG04") : ("LG01", "LG02");
        var with = arbiter ? ", with the arbiter" : "";
        Cases =
        [
            new(founding, $"A player founds a colony: every game gives it the spectators' ideoligion and difficulty, and the same colonists{with}"),
            new(running, $"Two colonies run for {Ticks} ticks without a desync{with}"),
        ];
    }

    public override List<CaseResult> Cases { get; }

    protected override bool DesyncTraces => true;

    protected override JsonObject ColoniesRequest => new() { ["founding"] = true };

    public override async Task RunAsync()
    {
        await Step(founding, FoundAsync);
        await Step(running, RunOnAsync);
    }

    private async Task<JsonNode> FoundAsync()
    {
        await Connect(multifaction: true, asyncTime: false);
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        await host.EventAsync("own difficulty", "own_difficulty", ct);
        await FoundColonyAsync(ColonyB, MapB);
        var report = await WaitColoniesAsync();
        RequireSpectatorsStart(report);
        return report;
    }

    /// <summary>
    /// A new colony starts with the spectators' ideoligion and difficulty. Equal games don't show that: headless, every game
    /// can copy colony A's.
    /// </summary>
    private static void RequireSpectatorsStart(JsonObject report)
    {
        var founded = ColonyId(report, ColonyB) ?? throw new CaseFailure("setup: there is no colony B", report);
        var founding = report["shared"]!["founding"]!;
        var spectators = founding["spectators"]!;
        var colonies = founding["colonies"]!.AsArray();
        var b = colonies.Single(c => (int)c!["id"]! == founded)!;
        var others = colonies.Where(c => c != b).ToArray();

        List<string> problems = [];
        foreach (var value in new[] { "ideoligion", "crop_yield" })
        {
            string Of(JsonNode node) => node[value]?.ToJsonString() ?? "none";
            if (others.Any(c => Of(c!) == Of(spectators)))
                throw new CaseFailure($"setup: colony A has the spectators' {value}, so the case can't tell them apart", report);
            if (Of(b) != Of(spectators)) problems.Add($"{value} {Of(b)}, the spectators have {Of(spectators)}");
        }
        if (problems.Count > 0) throw new CaseFailure("The new colony did not start as the spectators: " + string.Join("; ", problems), report);
    }

    private async Task<JsonNode> RunOnAsync()
    {
        await WarmJoinAsync();
        await NoThreatsAsync();
        await TakeColonyAsync(client, ColonyB);
        var start = await WaitPair();
        await RunPairUntil(p => p.Zip(start).All(v => (int)v.First["game_tick"]! >= (int)v.Second["game_tick"]! + Ticks), RunSeconds,
            "Ultrafast");
        return await WaitSameGame();
    }
}
