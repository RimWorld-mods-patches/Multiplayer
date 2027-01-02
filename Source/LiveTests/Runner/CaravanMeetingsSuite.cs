using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Caravan meetings and demands with two colonies in one game and one speed for every map: colony A, the host's, and colony
/// B, which the client founds. Only the player whose caravan it is may get the choice, and the game stands still for both
/// until every one is answered. The cases check what each player is shown and offered and what both games hold, so they also
/// run on a build with a fix.
/// </summary>
internal sealed class CaravanMeetingsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CaravanSuite(hostPeer, clientPeer, token)
{
    private const string TradeWindow = "Multiplayer.Client.TradingWindow";
    private const string SplitWindow = "Multiplayer.Client.Persistent.CaravanSplittingProxy";
    private const string TradeOption = "MpTradingSession", SplitOption = "MpCaravanSplittingSession";

    /// <summary>What the Dialogs button offers for other sessions. Every other option counts as a meeting's: its text is the fix's own.</summary>
    private static readonly string[] OtherOptions = [TradeOption, SplitOption, "MpCaravanFormingSession"];

    /// <summary>Between the two looks at a game that should stand still, or run.</summary>
    private const int LookMilliseconds = 2000;

    public static readonly SuiteDefinition Definition = Define("caravan-meetings",
        "Two colonies: who sees and answers a caravan meeting, and what it pauses", [],
        (h, c, t) => new CaravanMeetingsSuite(h, c, t));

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
        new("CM09", "Colony A attacks the caravan it met: the meeting ends, and the battle map opens paused") { NeedsWindow = true },
        new("CM10", "A join point is made during colony A's meeting: the meeting ends in both games, and they go on") { NeedsWindow = true },
        new("CM11", "Colony A splits a caravan: both games are paused until it is done") { NeedsWindow = true },
    ];

    protected override bool AsyncTime => false;

    protected override (string Id, Func<JsonObject, Task> Run)[] Steps =>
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
    ];

    // The game runs before a caravan meets anyone, so that a pause can only come from the meeting.
    private async Task ResumeAsync()
    {
        await host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = "Normal" }, ct);
        var start = await WaitPair();
        await WaitPair(p => p.Zip(start).All(v => I(v.First, "game_tick") >= I(v.Second, "game_tick") + 10));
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
            await CheckDialogsAsync(player, open, report, problems);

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

    private static bool IsMeeting(JsonNode? option) => !OtherOptions.Any(key => Offers(option!, key));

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

    // The battle would use the home map if the caravan still stood on its tile.
    private async Task AttackAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        var sent = await SendCaravanToTile(host, party.Name);
        await WaitCaravanSentAsync(sent);
        await RunUntilArrivedAsync(sent);
        await ResumeAsync();
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Attack");
        await WaitPair(p => p.All(v => v["long_event"] == null && v["battles"] is JsonObject { Count: 1 }), 120);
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
        // Long enough for Multiplayer to compare the games again.
        var start = await WaitPair();
        await WaitPair(p => I(p[1], "last_valid_tick") > I(start[1], "last_valid_tick")
            && p.Zip(start).All(v => I(v.First, "game_tick") >= I(v.Second, "game_tick") + 300));
    }

    // The window also opens for the other colony. The case is about the pause, so that only shows in the evidence.
    private async Task SplitAsync(JsonObject evidence)
    {
        await CaravanAsync(b!);
        await CaravanAsync(a!);
        var party = await CaravanAsync(a!, colonists: 2);
        await ResumeAsync();
        await StartSplitAsync(party);
        await CheckSplitAsync("while the caravan is split", evidence, party);
        await UseSplitAsync(party, "move", new JsonObject { ["pawn"] = party.Pawns[1] });
        await CheckSplitAsync("after a colonist was chosen", evidence, party);
        await UseSplitAsync(party, "accept");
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
