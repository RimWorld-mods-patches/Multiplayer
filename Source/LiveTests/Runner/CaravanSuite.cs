using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// The steps of the suites in which caravans have meetings, demands, trades and splits, with two colonies in one game: colony
/// A, the host's, and colony B, which the client founds. The cases check what each player is shown and what both games hold,
/// and use nothing that only a fix has, so they also run on a build with one.
/// </summary>
internal abstract class CaravanSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : MultiplayerSuite(hostPeer, clientPeer, token)
{
    private const string ColonyB = "Live colony B", MapB = "B";

    /// <summary>Logged by the fix when a player answers for another colony, or too late.</summary>
    private const string RefusedLog = "refused caravan encounter choice";

    /// <summary>
    /// A colony with the player who runs it. The home map is null for colony A, whose map the actions use by default; its ID
    /// is <paramref name="Map"/>.
    /// </summary>
    protected sealed record Colony(Peer Player, int Id, string Name, string? Home, int Map);

    /// <summary>A caravan, which bears its name in the game too, and its colonists.</summary>
    protected sealed record Party(Colony Owner, string Name, string[] Pawns);

    /// <summary>A meeting or demand that waits for its owner's answer. They may have closed the window.</summary>
    protected sealed record Encounter(Party Party, bool Demand, bool Closed = false)
    {
        public string Kind => Demand ? "demand" : "meeting";
        /// <summary>The answer that ends it without a battle.</summary>
        public string Leave => Demand ? "CaravanDemand_Give" : "CaravanMeeting_MoveOn";
    }

    // Null until the game is set up.
    protected Colony? a, b;
    private int parties;
    private List<LogTail> logs = [];

    /// <summary>Whether each map has its own speed.</summary>
    protected abstract bool AsyncTime { get; }

    /// <summary>What each case does, in order. It adds what it saw to the evidence.</summary>
    protected abstract (string Id, Func<JsonObject, Task> Run)[] Steps { get; }

    public override async Task RunAsync()
    {
        var cases = Steps;
        foreach (var (id, run) in cases)
        {
            try
            {
                await Step(id, async () =>
                {
                    await StartCaseAsync();
                    var evidence = new JsonObject();
                    await run(evidence);
                    await EndCaseAsync(evidence);
                    return evidence;
                });
            }
            catch (CaseBlocked) when (Case(id).NeedsWindow && Peers.Any(p => p.Headless))
            {
            }
            // Most cases fail until their fix is merged, and the others still have to run. Without two colonies none can.
            catch (CaseFailure) when (b != null && id != cases[^1].Id)
            {
                Console.WriteLine("Warm-joining the client, so the next case starts from the host's game...");
                await ResyncClientAsync();
            }
        }
    }

    private async Task SetUpAsync()
    {
        await Connect(multifaction: true, asyncTime: AsyncTime);
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        await FoundColonyAsync(ColonyB, MapB);
        // Founding gives the games different ideoligions until the client loads the host's game (RIMW-233).
        await WarmJoinAsync();
        // Nobody dies of a heart attack on the way to a meeting.
        await host.EventAsync("battle rules", "battle_rules", ct);
        var report = await ColoniesAsync(host);
        int MapOf(int colony) => (int)report["shared"]!["maps"]!.AsArray().First(m => (int?)m!["colony"] == colony)!["id"]!;
        var idA = (int)report["own"]!["colony"]!;
        var idB = ColonyId(report, ColonyB) ?? throw new CaseFailure("setup: there is no colony B");
        a = new Colony(host, idA, "colony A", null, MapOf(idA));
        b = new Colony(client, idB, "colony B", MapB, MapOf(idB));
    }

    // Pauses, puts the client into colony B, and removes what the last case left.
    private async Task StartCaseAsync()
    {
        if (b == null) await SetUpAsync();
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        if ((int?)(await ColoniesAsync(client))["own"]!["colony"] != b!.Id) await TakeColonyAsync(client, ColonyB);
        await host.EventAsync("clear meetings", "meetings_cleared", ct);
        await MeetingsAsync(s => s["caravans"]!.AsArray().Count + s["sessions"]!.AsArray().Count == 0);
        logs = LoggingPeers.Select(p => new LogTail(p.LogPath)).ToList();
    }

    // Both games ran the same, and no answer was refused on the way.
    private async Task EndCaseAsync(JsonObject evidence)
    {
        await host.InvokeAsync("pause", ct);
        evidence["end"] = await MeetingsAsync();
        await WaitSameGame();
        if (logs.SelectMany(l => l.ReadNewLines()).FirstOrDefault(l => l.Contains(RefusedLog)) is { } refused)
            throw new CaseFailure("A game refused an answer: " + refused, evidence);
    }

    /// <summary>What the paused games hold of caravans, sessions and trades, once it is equal in both and meets the condition.</summary>
    protected async Task<JsonObject> MeetingsAsync(Func<JsonObject, bool>? condition = null) =>
        (JsonObject)(await WaitState(new JsonObject { ["meetings"] = true }, s => condition?.Invoke((JsonObject)s["meetings"]!) != false, 30))
            [0]["meetings"]!.DeepClone();

    /// <summary>A new colonist who can fight and trade, on the colony's home map or that of <paramref name="at"/>.</summary>
    protected async Task ColonistAsync(Colony owner, string name, Colony? at = null)
    {
        // Colonists only spawn for a player who looks at a map.
        await owner.Player.RequestAsync("view", "view_requested", new JsonObject { ["map"] = owner.Home }, ct);
        await owner.Player.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = name, ["map"] = (at ?? owner).Home, ["violent"] = true, ["work"] = new JsonArray("Warden"),
        }, ct);
    }

    /// <summary>New colonists of the colony leave home as a caravan with 400 silver. They can trade, and a single one is never demanded.</summary>
    protected async Task<Party> CaravanAsync(Colony owner, int colonists = 1)
    {
        parties++;
        var party = new Party(owner, $"party {parties}x", Enumerable.Range(1, colonists).Select(i => $"traveller {parties}-{i}").ToArray());
        foreach (var pawn in party.Pawns) await ColonistAsync(owner, pawn);
        await owner.Player.RequestAsync("caravan", "caravan_formed",
            new JsonObject { ["name"] = party.Name, ["pawns"] = new JsonArray(party.Pawns.Select(p => (JsonNode)p).ToArray()) }, ct);
        await owner.Player.RequestAsync("stock caravan", "caravan_stocked", new JsonObject { ["caravan"] = party.Name, ["silver"] = 400 }, ct);
        return party;
    }

    /// <summary>
    /// The caravan's owner fires the meeting or demand, so that it runs for their colony. With <paramref name="check"/> it only
    /// happens when the game says that it may, as when the storyteller asks.
    /// </summary>
    protected async Task<Encounter> MeetAsync(Party party, bool demand = false, bool check = false)
    {
        var fired = await FireAsync(party, demand, check);
        if ((bool?)fired["fired"] != true) throw new CaseFailure("setup: the incident did not happen: " + fired.ToJsonString());
        return new Encounter(party, demand);
    }

    /// <summary>The same, whether or not it happens; the answer says so.</summary>
    protected async Task<JsonObject> FireAsync(Party party, bool demand, bool check)
    {
        var fired = await FireIncident(party.Owner.Player, demand ? "CaravanDemand" : "CaravanMeeting", party.Name,
            points: demand ? 200 : null, check: check);
        await CaughtUpAsync();
        return fired;
    }

    // Both games are past the point where one of them is now, so both ran the commands that it ran.
    private async Task CaughtUpAsync()
    {
        var now = (await WaitPair()).Max(v => I(v, "timer"));
        await WaitPair(p => p.All(v => I(v, "timer") > now));
    }

    private static int SyncCommands(JsonObject snapshot) => (int?)snapshot["received_command_types"]?["Sync"] ?? 0;

    /// <summary>Does something in one player's interface that sends a command, and waits until both games ran it.</summary>
    protected async Task CommandAsync(Peer player, string what, Func<Task> work)
    {
        var before = await WaitPair();
        await work();
        try
        {
            await WaitPair(p => p.Zip(before).All(v => SyncCommands(v.First) > SyncCommands(v.Second)), 20);
        }
        catch (TimeoutException)
        {
            throw new CaseFailure($"{what} by the {player.Role} sent no command to both games");
        }
        // A command is counted when it arrives, and runs a few ticks of the timer later, which runs on while the game is paused.
        var arrived = await WaitPair();
        await WaitPair(p => p.Zip(arrived).All(v => I(v.First, "timer") >= I(v.Second, "timer") + 60));
    }

    protected Task AnswerAsync(Encounter encounter, string option)
    {
        var player = encounter.Party.Owner.Player;
        return CommandAsync(player, $"The answer {option}", () => PickInDialog(player, option));
    }

    /// <summary>
    /// Accepts a deal that moves nothing. The harness knows the other caravan, which is on no tile, by its ID.
    /// </summary>
    protected async Task CloseTradeAsync(Party party)
    {
        var trade = (await WaitPair())[0]["trades"]!.AsArray().FirstOrDefault(t => party.Pawns.Contains((string?)t!["negotiator"]))
            ?? throw new CaseFailure($"{party.Name} has no trade to close");
        await AcceptTradeAsync(party.Owner.Player, (string)trade["trader"]!);
    }

    /// <summary>The caravan's owner presses its Split button.</summary>
    protected Task StartSplitAsync(Party party) => CommandAsync(party.Owner.Player, "The split", () => party.Owner.Player.RequestAsync(
        "press", "pressed", new JsonObject { ["world_object"] = party.Name, ["label_key"] = "CommandSplitCaravan" }, ct));

    /// <summary>The caravan's owner uses the split window: see the test mod's "split window".</summary>
    protected Task UseSplitAsync(Party party, string action, JsonObject? request = null)
    {
        request ??= new JsonObject();
        request["do"] = action;
        return CommandAsync(party.Owner.Player, $"\"{action}\" in the split window",
            () => party.Owner.Player.RequestAsync("split window", "split_window", request, ct));
    }

    /// <summary>Checks that a player has the dialogs of their own caravans' open meetings and demands, and no other.</summary>
    protected async Task CheckDialogsAsync(Peer player, Encounter[] open, JsonObject report, List<string> problems)
    {
        var colony = player == host ? a! : b!;
        var who = $"the {player.Role} ({colony.Name})";
        var own = open.Where(e => e.Party.Owner == colony && !e.Closed).ToList();
        var dialogs = await OpenDialogs(player);
        report["dialogs_" + player.Role] = dialogs;
        foreach (var missing in own.Where(e => !dialogs.Any(d => IsOf(d!, e))))
            problems.Add($"{who} has no dialog for the {missing.Kind} of {missing.Party.Name}");
        foreach (var extra in dialogs.Where(d => !own.Any(e => IsOf(d!, e))))
            problems.Add($"{who} has a dialog that is not theirs to answer: {About(extra!, open)}");
    }

    /// <summary>Whether an option's text is made from this translation key.</summary>
    protected static bool Offers(JsonNode option, string key) => option["keys"]!.AsArray().Any(k => (string?)k == key);

    // The game capitalizes the start of the text, which can be the name.
    protected static bool IsOf(JsonNode dialog, Encounter encounter) => ((string?)dialog["text"])?.Contains(encounter.Party.Name, StringComparison.OrdinalIgnoreCase) == true
        && dialog["options"]!.AsArray().Any(o => Offers(o!, encounter.Leave));

    private static string About(JsonNode dialog, Encounter[] open) => open.FirstOrDefault(e => IsOf(dialog, e)) is { } found
        ? $"the {found.Kind} of {found.Party.Name}, {found.Party.Owner.Name}'s caravan" : $"\"{(string?)dialog["title"]}\"";
}
