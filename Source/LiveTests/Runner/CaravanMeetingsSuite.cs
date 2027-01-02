using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Caravan meetings and demands with two colonies in one game and one speed for every map: colony A, the host's, and colony
/// B, which the client founds. Only the player whose caravan it is may get the choice, and the game stands still for both
/// until every one is answered. The cases check what each player is shown and offered and what both games hold, so they also
/// run on a build with a fix.
/// </summary>
internal sealed class CaravanMeetingsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : MultiplayerSuite(hostPeer, clientPeer, token)
{
    private const string ColonyB = "Live colony B", MapB = "B";
    private const string TradeWindow = "Multiplayer.Client.TradingWindow";
    private const string SplitWindow = "Multiplayer.Client.Persistent.CaravanSplittingProxy";
    private const string TradeOption = "MpTradingSession", SplitOption = "MpCaravanSplittingSession";

    /// <summary>What the Dialogs button offers for other sessions. Every other option counts as a meeting's: its text is the fix's own.</summary>
    private static readonly string[] OtherOptions = [TradeOption, SplitOption, "MpCaravanFormingSession"];

    /// <summary>Logged by the fix when a player answers for another colony, or too late.</summary>
    private const string RefusedLog = "refused caravan encounter choice";

    /// <summary>Logged by the game when it loads a trade whose goods are in no save.</summary>
    private const string BrokenTradeLog = "lacks AnyThing";

    /// <summary>Between the two looks at a game that should stand still, or run.</summary>
    private const int LookMilliseconds = 2000;

    public static readonly SuiteDefinition Definition = Define("caravan-meetings",
        "Two colonies: who sees and answers a caravan meeting, and what it pauses", [],
        (h, c, t) => new CaravanMeetingsSuite(h, c, t));

    /// <summary>A colony with the player who runs it. The home map is null for colony A, whose map the actions use by default.</summary>
    private sealed record Colony(Peer Player, int Id, string Name, string? Home);

    /// <summary>A caravan, which bears its name in the game too, and its colonists.</summary>
    private sealed record Party(Colony Owner, string Name, string[] Pawns);

    /// <summary>A meeting or demand that waits for its owner's answer. They may have closed the window.</summary>
    private sealed record Encounter(Party Party, bool Demand, bool Closed = false)
    {
        public string Kind => Demand ? "demand" : "meeting";
        /// <summary>The answer that ends it without a battle.</summary>
        public string Leave => Demand ? "CaravanDemand_Give" : "CaravanMeeting_MoveOn";
    }

    // Null until the game is set up.
    private Colony? a, b;
    private int parties;
    private List<LogTail> logs = [];

    // The Dialogs button belongs to the colonist bar, which only a game with a window has.
    public override List<CaseResult> Cases { get; } =
    [
        new("CM01", "Colony A's caravan has a meeting: its player has the dialog, and both games are paused") { NeedsWindow = true },
        new("CM02", "Colony B's player is not offered colony A's meeting, and colony A's only for the caravan that has it") { NeedsWindow = true },
        new("CM03", "Colony A closes the dialog, opens it again from the Dialogs button and moves on: the game goes on") { NeedsWindow = true },
        new("CM04", "Colony B's caravan has a meeting: only its player can close it, open it again and move on") { NeedsWindow = true },
        new("CM05", "Colony A has a meeting and colony B a demand: colony A answers first, and the game waits for colony B") { NeedsWindow = true },
        new("CM06", "Both colonies have a meeting: colony B answers first, and the game waits for colony A") { NeedsWindow = true },
        new("CM07", "Colony A trades with the caravan it met: the game is paused until the trade is over") { NeedsWindow = true },
        new("CM08", "Colony A trades while colony B has a demand: the game is paused until both are over") { NeedsWindow = true },
        new("CM09", "Colony A attacks the caravan it met: the meeting ends, and the battle map opens paused, for colony A's player only") { NeedsWindow = true },
        new("CM10", "A join point is made during colony A's meeting: the meeting ends in both games, and they go on") { NeedsWindow = true },
        new("CM11", "Colony A splits a caravan: both games are paused until it is done") { NeedsWindow = true },
        new("CM12", "The client joins while colony A trades with the caravan it met: the trade ends in both games, and they go on") { NeedsWindow = true },
        new("CM13", "Colony B trades after it gave up its only map: both games are paused until the trade is over") { NeedsWindow = true },
        new("CM14", "Neither colony has a map, and colony A's caravan has a meeting: both games are paused until it is answered") { NeedsWindow = true },
    ];

    public override async Task RunAsync()
    {
        (string Id, Func<JsonObject, Task> Run)[] cases =
        [
            ("CM01", MeetingAsync), ("CM02", OtherGroupsAsync), ("CM03", e => CloseAndReopenAsync(a!, e)),
            ("CM04", async e =>
            {
                await CaravanAsync(b!);
                await CaravanAsync(a!);
                await CloseAndReopenAsync(b!, e);
            }),
            ("CM05", e => TwoAsync(a!, b!, secondDemands: true, e)), ("CM06", e => TwoAsync(b!, a!, secondDemands: false, e)),
            ("CM07", TradeAsync), ("CM08", TradeDuringDemandAsync), ("CM09", AttackAsync), ("CM10", JoinPointAsync), ("CM11", SplitAsync),
            ("CM12", JoinDuringTradeAsync), ("CM13", TradeWithoutHomeAsync),
            ("CM14", MeetingWithoutMapsAsync),
        ];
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
        await Connect(multifaction: true, asyncTime: false);
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        await FoundColonyAsync(ColonyB, MapB);
        // Founding gives the games different ideoligions until the client loads the host's game (RIMW-233).
        await WarmJoinAsync();
        // Nobody dies of a heart attack on the way to a meeting.
        await host.EventAsync("battle rules", "battle_rules", ct);
        var report = await ColoniesAsync(host);
        a = new Colony(host, (int)report["own"]!["colony"]!, "colony A", null);
        b = new Colony(client, ColonyId(report, ColonyB) ?? throw new CaseFailure("setup: there is no colony B"), "colony B", MapB);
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
    private async Task<JsonObject> MeetingsAsync(Func<JsonObject, bool>? condition = null) =>
        (JsonObject)(await WaitState(new JsonObject { ["meetings"] = true }, s => condition?.Invoke((JsonObject)s["meetings"]!) != false, 30))
            [0]["meetings"]!.DeepClone();

    /// <summary>New colonists of the colony leave home as a caravan with some silver. They can trade, and a single one is never demanded.</summary>
    private async Task<Party> CaravanAsync(Colony owner, int colonists = 1)
    {
        // Colonists only spawn for a player who looks at a map.
        await owner.Player.RequestAsync("view", "view_requested", new JsonObject { ["map"] = owner.Home }, ct);
        parties++;
        var party = new Party(owner, $"party {parties}x", Enumerable.Range(1, colonists).Select(i => $"traveller {parties}-{i}").ToArray());
        foreach (var pawn in party.Pawns)
            await owner.Player.RequestAsync("colonist", "spawned",
                new JsonObject { ["name"] = pawn, ["map"] = owner.Home, ["violent"] = true, ["work"] = new JsonArray("Warden") }, ct);
        await owner.Player.RequestAsync("caravan", "caravan_formed",
            new JsonObject { ["name"] = party.Name, ["pawns"] = new JsonArray(party.Pawns.Select(p => (JsonNode)p).ToArray()) }, ct);
        await owner.Player.RequestAsync("stock caravan", "caravan_stocked", new JsonObject { ["caravan"] = party.Name, ["silver"] = 400 }, ct);
        return party;
    }

    // The game runs before a caravan meets anyone, so that a pause can only come from the meeting.
    private async Task ResumeAsync()
    {
        await host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = "Normal" }, ct);
        var start = await WaitPair();
        await WaitPair(p => p.Zip(start).All(v => I(v.First, "game_tick") >= I(v.Second, "game_tick") + 10));
    }

    /// <summary>The caravan's owner fires the meeting or demand, so that it runs for their colony.</summary>
    private async Task<Encounter> MeetAsync(Party party, bool demand = false)
    {
        // With a few hundred points the game can pick a group of pirates who all cost more than it allows, and no demand comes.
        var fired = await FireIncident(party.Owner.Player, demand ? "CaravanDemand" : "CaravanMeeting", party.Name, points: demand ? 1000 : null);
        if ((bool?)fired["fired"] != true) throw new CaseFailure("setup: the incident did not happen: " + fired.ToJsonString());
        await CaughtUpAsync();
        return new Encounter(party, demand);
    }

    // Both games are past the point where one of them is now, so both ran the commands that it ran.
    private async Task CaughtUpAsync()
    {
        var now = (await WaitPair()).Max(v => I(v, "timer"));
        await WaitPair(p => p.All(v => I(v, "timer") > now));
    }

    private static int SyncCommands(JsonObject snapshot) => (int?)snapshot["received_command_types"]?["Sync"] ?? 0;

    /// <summary>Does something in one player's interface that sends a command, and waits until both games ran it.</summary>
    private async Task CommandAsync(Peer player, string what, Func<Task> work)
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

    private Task AnswerAsync(Encounter encounter, string option)
    {
        var player = encounter.Party.Owner.Player;
        return CommandAsync(player, $"The answer {option}", () => PickInDialog(player, option));
    }

    private Task WindowAsync(Encounter encounter, string action) => encounter.Party.Owner.Player.RequestAsync("meeting window",
        "meeting_window", new JsonObject { ["do"] = action, ["caravan"] = encounter.Party.Name }, ct);

    /// <summary>
    /// Checks both games against the meetings and demands that wait for an answer and the caravan that trades. Each player has
    /// the dialogs of their own caravans and no other, the Dialogs button offers them on the groups of those caravans and no
    /// other, and a game in which anything waits stands still, while any other runs. Fails with everything that differs.
    /// </summary>
    private async Task CheckAsync(string when, JsonObject evidence, Encounter[] open, Party? trading = null, bool? paused = null)
    {
        var problems = new List<string>();
        var first = await WaitPair();
        await Task.Delay(LookMilliseconds, ct);
        var second = await WaitPair();
        var report = new JsonObject { ["first"] = Arr(first), ["second"] = Arr(second) };
        evidence[when] = report;
        for (var i = 0; i < 2; i++)
        {
            var player = Peers[i];
            var colony = player == host ? a! : b!;
            var who = $"the {player.Role} ({colony.Name})";
            var own = open.Where(e => e.Party.Owner == colony).ToList();
            var dialogs = await OpenDialogs(player);
            report["dialogs_" + player.Role] = dialogs;
            foreach (var missing in own.Where(e => !e.Closed && !dialogs.Any(d => IsOf(d!, e))))
                problems.Add($"{who} has no dialog for the {missing.Kind} of {missing.Party.Name}");
            foreach (var extra in dialogs.Where(d => !own.Any(e => !e.Closed && IsOf(d!, e))))
                problems.Add($"{who} has a dialog that is not theirs to answer: {About(extra!, open)}");

            var groups = second[i]["dialogs_button"] as JsonArray
                ?? throw new CaseFailure($"setup: {who} can't tell what the Dialogs button offers", evidence);
            var offering = groups.Where(g => g!["options"]!.AsArray().Any(IsMeeting)).Select(g => (string)g!["group"]!).ToList();
            foreach (var missing in own.Where(e => !offering.Contains(e.Party.Name)))
                problems.Add($"{who} is not offered the {missing.Kind} on the Dialogs button of {missing.Party.Name}");
            foreach (var extra in offering.Where(g => !own.Any(e => e.Party.Name == g)))
                problems.Add($"{who} is offered a meeting on the Dialogs button of {extra}, which has none of theirs");

            var trades = Has(second[i], TradeWindow);
            if (trades != (trading?.Owner == colony))
                problems.Add($"{who} {(trades ? "has a trade window open that is not theirs" : $"has no trade window for {trading!.Name}")}");
        }
        CheckClock(first, second, paused ?? open.Length > 0 || trading != null, problems);
        if (problems.Count > 0) throw new CaseFailure($"{when}: {string.Join("; ", problems)}", evidence);
    }

    private static bool Has(JsonObject snapshot, string window) => snapshot["windows"]!.AsArray().Any(w => (string?)w == window);

    private static bool Offers(JsonNode option, string key) => option["keys"]!.AsArray().Any(k => (string?)k == key);

    private static bool IsMeeting(JsonNode? option) => !OtherOptions.Any(key => Offers(option!, key));

    // The game capitalizes the start of the text, which can be the name.
    private static bool IsOf(JsonNode dialog, Encounter encounter) => ((string?)dialog["text"])?.Contains(encounter.Party.Name, StringComparison.OrdinalIgnoreCase) == true
        && dialog["options"]!.AsArray().Any(o => Offers(o!, encounter.Leave));

    private static string About(JsonNode dialog, Encounter[] open) => open.FirstOrDefault(e => IsOf(dialog, e)) is { } found
        ? $"the {found.Kind} of {found.Party.Name}, {found.Party.Owner.Name}'s caravan" : $"\"{(string?)dialog["title"]}\"";

    // Two looks at the clocks, so that a map which only says that it is paused shows.
    private void CheckClock(JsonObject[] first, JsonObject[] second, bool paused, List<string> problems)
    {
        for (var i = 0; i < 2; i++)
        {
            var ran = I(second[i], "game_tick") - I(first[i], "game_tick");
            var maps = second[i]["maps"]!.AsArray().Select(m => (Id: (int)m!["id"]!, Paused: (bool)m["paused"]!,
                Ran: (int)m["ticks"]! - (int?)first[i]["maps"]!.AsArray().FirstOrDefault(f => (int)f!["id"]! == (int)m["id"]!)?["ticks"] ?? 0)).ToList();
            var clocks = $"the world ran {ran} ticks in {LookMilliseconds / 1000} s, " + string.Join(", ", maps.Select(m => $"map {m.Id} ran {m.Ran}"));
            if (paused && (!MultiplayerAcceptance.Paused(second[i]) || ran != 0 || maps.Any(m => m.Ran != 0)))
                problems.Add($"the {Peers[i].Role}'s game goes on: {clocks}");
            if (!paused && (ran == 0 || maps.Any(m => m.Paused || m.Ran == 0)))
                problems.Add($"the {Peers[i].Role}'s game does not go on: {clocks}");
        }
    }

    private async Task MeetingAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        await ResumeAsync();
        await CheckAsync("while the caravan meets another", evidence, [await MeetAsync(party)]);
    }

    // Each bar also has groups without a meeting: the home map, a second caravan of colony A and one of colony B.
    private async Task OtherGroupsAsync(JsonObject evidence)
    {
        await CaravanAsync(b!);
        await CaravanAsync(a!);
        await MeetingAsync(evidence);
    }

    private async Task CloseAndReopenAsync(Colony owner, JsonObject evidence)
    {
        var party = await CaravanAsync(owner);
        await ResumeAsync();
        var meeting = await MeetAsync(party);
        await CheckAsync("while the caravan meets another", evidence, [meeting]);
        await WindowAsync(meeting, "close");
        await CheckAsync("after the dialog was closed without an answer", evidence, [meeting with { Closed = true }]);
        await WindowAsync(meeting, "reopen");
        await CheckAsync("after the dialog was opened again", evidence, [meeting]);
        await AnswerAsync(meeting, meeting.Leave);
        await CheckAsync("after the caravan moved on", evidence, []);
    }

    private async Task TwoAsync(Colony firstOwner, Colony secondOwner, bool secondDemands, JsonObject evidence)
    {
        var (firstParty, secondParty) = (await CaravanAsync(firstOwner), await CaravanAsync(secondOwner));
        await ResumeAsync();
        var first = await MeetAsync(firstParty);
        var second = await MeetAsync(secondParty, secondDemands);
        await CheckAsync("while both caravans wait for an answer", evidence, [first, second]);
        await AnswerAsync(first, first.Leave);
        await CheckAsync($"after {firstOwner.Name} answered", evidence, [second]);
        await AnswerAsync(second, second.Leave);
        await CheckAsync("after both answered", evidence, []);
    }

    private async Task TradeAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        await ResumeAsync();
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Trade");
        await CheckAsync("while the caravan trades", evidence, [], trading: party);
        await CloseTradeAsync(party);
        await CheckAsync("after the trade", evidence, []);
    }

    private async Task TradeDuringDemandAsync(JsonObject evidence)
    {
        var (party, other) = (await CaravanAsync(a!), await CaravanAsync(b!));
        await ResumeAsync();
        var demand = await MeetAsync(other, demand: true);
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Trade");
        await CheckAsync("while colony A trades and colony B has a demand", evidence, [demand], trading: party);
        await CloseTradeAsync(party);
        await CheckAsync("after the trade, while colony B has a demand", evidence, [demand]);
        await AnswerAsync(demand, demand.Leave);
        await CheckAsync("after the trade and the demand", evidence, []);
    }

    // Accepts a deal that moves nothing. The harness knows the other caravan, which is on no tile, by its ID.
    private async Task CloseTradeAsync(Party party)
    {
        var trade = (await WaitPair())[0]["trades"]!.AsArray().FirstOrDefault(t => party.Pawns.Contains((string?)t!["negotiator"]))
            ?? throw new CaseFailure($"{party.Name} has no trade to close");
        await AcceptTradeAsync(party.Owner.Player, (string)trade["trader"]!);
    }

    // The battle would use the home map if the caravan still stood on its tile.
    private async Task AttackAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        var sent = await SendCaravanToTile(host, party.Name);
        await WaitCaravanSentAsync(sent);
        await RunUntilArrivedAsync(sent);
        await ResumeAsync();
        var before = (await WaitPair())[1];
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Attack");
        var after = (await WaitPair(p => p.All(v => v["long_event"] == null && v["battles"] is JsonObject { Count: 1 }), 120))[1];
        evidence["client_looks_at"] = new JsonObject
        {
            ["before"] = $"{before["view"]} {before["current_map"]}", ["after"] = $"{after["view"]} {after["current_map"]}",
        };
        if ((string?)before["view"] != (string?)after["view"] || I(before, "current_map") != I(after, "current_map"))
            throw new CaseFailure("The client (colony B) was taken to colony A's battle", evidence);
        await CheckAsync("after the attack", evidence, [], paused: true);
    }

    private async Task JoinPointAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        await ResumeAsync();
        var meeting = await MeetAsync(party);
        if (!(await OpenDialogs(host)).Any(d => IsOf(d!, meeting))) throw new CaseFailure("setup: the host has no meeting");
        // The harness only makes one in a paused game.
        await host.InvokeAsync("pause", ct);
        var before = await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
        foreach (var peer in Peers) await peer.EventAsync("arm reload", "reload_armed", ct);
        await host.InvokeAsync("save reload", ct);
        await WaitPair(p => p.Zip(before).All(v => (bool?)v.First["reload_reconstructed"] == true
            && I(v.First, "snapshot_tick") > I(v.Second, "snapshot_tick")), 120);
        await NoThreatsAsync();
        await ResumeAsync();
        await CheckAsync("after the join point", evidence, []);
        await StayInSyncAsync();
    }

    // Long enough for Multiplayer to compare the games again.
    private async Task StayInSyncAsync()
    {
        var start = await WaitPair();
        await WaitPair(p => I(p[1], "last_valid_tick") > I(start[1], "last_valid_tick")
            && p.Zip(start).All(v => I(v.First, "game_tick") >= I(v.Second, "game_tick") + 300));
    }

    // The met caravan is on no tile, so no save holds it or its goods. The client joins through a save of the host's game,
    // which the host loads too.
    private async Task JoinDuringTradeAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        await ResumeAsync();
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Trade");
        await CheckAsync("while the caravan trades", evidence, [], trading: party);
        evidence["join"] = await WarmJoinAsync();
        await TakeColonyAsync(client, ColonyB);
        await NoThreatsAsync();
        await MeetingsAsync(s => s["sessions"]!.AsArray().Count + s["trades"]!.AsArray().Count == 0
            && s["caravans"]!.AsArray() is { Count: 1 } caravans && (int?)caravans[0]!["silver"] == 400);
        if (logs.SelectMany(l => l.ReadNewLines()).FirstOrDefault(l => l.Contains(BrokenTradeLog)) is { } broken)
            throw new CaseFailure("A game loaded a trade without its goods: " + broken, evidence);
        await ResumeAsync();
        await CheckAsync("after the client joined", evidence, []);
        await StayInSyncAsync();
    }

    // Colony B has no map for another case after this one.
    private async Task TradeWithoutHomeAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(b!);
        await GiveUpHomeAsync(b!);
        await ResumeAsync();
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Trade");
        await CheckAsync("while the caravan trades", evidence, [], trading: party);
        await CloseTradeAsync(party);
        await CheckAsync("after the trade", evidence, []);
    }

    // The last case. Maps hold the time for a meeting when there are any, and the world must do it without them.
    private async Task MeetingWithoutMapsAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        await GiveUpHomeAsync(a!);
        await ResumeAsync();
        var meeting = await MeetAsync(party);
        await CheckAsync("while the caravan meets another", evidence, [meeting]);
        await AnswerAsync(meeting, meeting.Leave);
        await CheckAsync("after the caravan moved on", evidence, []);
    }

    private Task GiveUpHomeAsync(Colony colony) => CommandAsync(colony.Player, "Giving up the home", () =>
        colony.Player.RequestAsync("give up home", "home_given_up", new JsonObject { ["map"] = colony.Home }, ct));

    // The window also opens for the other colony. The case is about the pause, so that only shows in the evidence.
    private async Task SplitAsync(JsonObject evidence)
    {
        await CaravanAsync(b!);
        await CaravanAsync(a!);
        var party = await CaravanAsync(a!, colonists: 2);
        await ResumeAsync();
        await CommandAsync(host, "The split", () => host.RequestAsync("press", "pressed",
            new JsonObject { ["world_object"] = party.Name, ["label_key"] = "CommandSplitCaravan" }, ct));
        await CheckSplitAsync("while the caravan is split", evidence, party);
        Task UseAsync(string action) => CommandAsync(host, $"\"{action}\" in the split window", () => host.RequestAsync("split window",
            "split_window", new JsonObject { ["do"] = action, ["pawn"] = party.Pawns[1] }, ct));
        await UseAsync("move");
        await CheckSplitAsync("after a colonist was chosen", evidence, party);
        await UseAsync("accept");
        await CheckAsync("after the split", evidence, []);
        await CheckSplitAsync("after the split, too", evidence, null);
        await host.InvokeAsync("pause", ct);
        await MeetingsAsync(s => party.Pawns.All(pawn => s["caravans"]!.AsArray().Any(c =>
            (int?)c!["colony"] == a!.Id && c["pawns"]!.AsArray() is { Count: 1 } pawns && (string?)pawns[0] == pawn)));
    }

    private async Task CheckSplitAsync(string when, JsonObject evidence, Party? splitting)
    {
        var problems = new List<string>();
        var first = await WaitPair();
        await Task.Delay(LookMilliseconds, ct);
        var second = await WaitPair();
        evidence[when] = new JsonObject { ["first"] = Arr(first), ["second"] = Arr(second) };
        if (Has(second[0], SplitWindow) != (splitting != null))
            problems.Add($"the host (colony A) {(splitting == null ? "still has the split window" : "has no split window")}");
        for (var i = 0; i < 2; i++)
        {
            var offering = second[i]["dialogs_button"]!.AsArray()
                .Where(g => g!["options"]!.AsArray().Any(o => Offers(o!, SplitOption))).Select(g => (string)g!["group"]!).ToList();
            string[] wanted = i == 0 && splitting != null ? [splitting.Name] : [];
            if (!offering.SequenceEqual(wanted))
                problems.Add($"the {Peers[i].Role} should be offered the split on {Names(wanted)}, and is on {Names(offering)}");
        }
        CheckClock(first, second, paused: splitting != null, problems);
        if (problems.Count > 0) throw new CaseFailure($"{when}: {string.Join("; ", problems)}", evidence);
    }

    private static string Names(IReadOnlyCollection<string> groups) => groups.Count == 0 ? "no group" : string.Join(", ", groups);
}
