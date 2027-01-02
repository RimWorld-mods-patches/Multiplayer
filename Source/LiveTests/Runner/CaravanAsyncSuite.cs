using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// The caravans of <see cref="CaravanMeetingsSuite"/> with async time, where each map has its own speed: a meeting, trade or
/// split of colony A's caravan pauses colony A, and colony B plays on. Colony A's map runs at Fast and colony B's at Normal, so
/// that the cases can tell which speed the world goes on at.
/// </summary>
internal sealed class CaravanAsyncSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CaravanSuite(hostPeer, clientPeer, token)
{
    /// <summary>Ticks of Multiplayer's timer between two looks at the clocks. A pawn's needs change every 150 ticks of the world.</summary>
    private const int LookTicks = 360;

    private const int DayTicks = 60000;

    /// <summary>How long a slow PC may take for a part of the day.</summary>
    private const int DaySeconds = 600;

    /// <summary>The ticks a map or the world runs per tick of the timer.</summary>
    private const double SpeedA = 3, SpeedB = 1;

    public static readonly SuiteDefinition Definition = Define("caravan-async",
        "Two colonies with async time: a caravan's meeting, trade or split pauses only its owner", [],
        (h, c, t) => new CaravanAsyncSuite(h, c, t));

    public override List<CaseResult> Cases { get; } =
    [
        new("CY01", "Colony A's caravan has a meeting: colony A's map, caravans and their pawns' needs stop, and colony B plays on"),
        new("CY02", "A colonist of colony B is on colony A's map: colony A's meeting pauses that whole map, and not colony B's"),
        new("CY03", "A caravan with an open meeting gets no second incident"),
        new("CY04", "Colony A trades with the caravan it met: only colony A's map is paused"),
        new("CY06", "Colony A splits a caravan: only colony A is paused, until the split is cancelled or done"),
        new("CY07", "A split puts the chosen colonist and silver into the new caravan, the same in both games"),
        new("CY05", "Both colonies play a day at different speeds, with a meeting each, without a desync"),
    ];

    protected override bool AsyncTime => true;

    // The day comes last: it can end at night, when caravans rest and so can't show whether something stops them.
    protected override (string Id, Func<JsonObject, Task> Run)[] Steps =>
    [
        ("CY01", MeetingAsync), ("CY02", VisitorAsync), ("CY03", SecondIncidentAsync), ("CY04", TradeAsync), ("CY06", SplitAsync),
        ("CY07", SplitResultAsync), ("CY05", DayAsync),
    ];

    /// <summary>Each caravan sets off for the other colony's home, at least a few thousand ticks away. Needs a caravan of both, still at home.</summary>
    private async Task SetOffAsync(params Party[] travellers)
    {
        var caravans = (await WaitPair())[0]["caravans"]!;
        var homes = travellers.GroupBy(p => p.Owner).ToDictionary(g => g.Key, g => (int)caravans[g.First().Name]!["tile"]!);
        foreach (var party in travellers)
            await WaitCaravanSentAsync(await SendCaravanToTile(party.Owner.Player, party.Name, homes[party.Owner == a ? b! : a!]));
    }

    /// <summary>The caravans set off, and the game runs until each is on its way, so that only the case can stop them.</summary>
    private async Task TravelAsync(params Party[] travellers)
    {
        await SetOffAsync(travellers);
        var start = await WaitPair();
        await ResumeAsync();
        static JsonNode? Way(JsonObject snapshot, Party party) => snapshot["travel"]!["caravans"]![party.Name]!["way"];
        try
        {
            await WaitPair(p => p.Zip(start).All(v => travellers.All(t => !JsonNode.DeepEquals(Way(v.First, t), Way(v.Second, t)))), 30);
        }
        catch (TimeoutException)
        {
            throw new CaseFailure("setup: a caravan does not travel, as at night, so the case can't tell whether anything stops it");
        }
    }

    private async Task SpeedsAsync(string speedA, string speedB)
    {
        await MapSpeedAsync(host, a!.Home, speedA);
        await MapSpeedAsync(client, b!.Home, speedB);
        // Both clocks run before anything happens, so that a pause can only come from that.
        var start = await WaitPair();
        await WaitPair(p => p.Zip(start).All(v => Colonies.All(c => Ticks(v.First, c) >= Ticks(v.Second, c) + 10)));
    }

    private Task ResumeAsync() => SpeedsAsync("Fast", "Normal");

    private Colony[] Colonies => [a!, b!];

    private static int Ticks(JsonObject snapshot, Colony colony) =>
        (int)snapshot["maps"]!.AsArray().First(m => (int)m!["id"]! == colony.Map)!["ticks"]!;

    private static int WorldTicks(JsonObject snapshot) => (int)snapshot["travel"]!["ticks"]!;

    /// <summary>
    /// Looks twice at both games: at the dialogs, each map's and the world's speed, and each caravan's travel and its pawns'
    /// needs. The map and caravans of a <paramref name="held"/> colony must stand still, and everything else must go on, the
    /// world at the speed of the fastest map that runs. Without <paramref name="caravans"/> the held colony's caravans are only
    /// reported. Fails with everything that differs, or when a held caravan would stand still anyway. The held caravans whose
    /// pawns' needs go on are returned, so that a case can finish its other checks first.
    /// </summary>
    private async Task<List<string>> CheckAsync(string when, JsonObject evidence, Encounter[] open, Colony? held = null,
        bool caravans = true, Party? travelling = null)
    {
        var problems = new List<string>();
        var first = await WaitPair();
        var second = await WaitPair(p => p.Zip(first).All(v => I(v.First, "timer") >= I(v.Second, "timer") + LookTicks));
        var report = new JsonObject { ["first"] = Arr(first), ["second"] = Arr(second) };
        evidence[when] = report;
        foreach (var player in Peers) await CheckDialogsAsync(player, open, report, problems);
        var found = first.Zip(second, (f, s) => ClockProblems(f, s, held, caravans)).ToList();
        if (travelling != null)
        {
            for (var i = 0; i < 2; i++)
                if (CaravanProgress.Problem(first[i]["travel"]!, second[i]["travel"]!, travelling.Owner.Name, travelling.Name) is { } problem)
                    found[i].Add(problem);
        }
        problems.AddRange(found[0].Intersect(found[1]).Select(p => p + " in both games"));
        for (var i = 0; i < 2; i++) problems.AddRange(found[i].Except(found[1 - i]).Select(p => $"{p} in the {Peers[i].Role}'s game"));
        var needs = caravans ? first.Zip(second, (f, s) => NeedsOf(f, s, held)).SelectMany(n => n).Distinct().ToList() : [];
        if (problems.Count > 0) throw new CaseFailure($"{when}: {string.Join("; ", problems.Concat(needs))}", evidence);
        var idle = caravans ? first.Concat(second).SelectMany(s => IdleOf(s, held)).Distinct().ToList() : [];
        if (idle.Count > 0) throw new CaseFailure($"setup: {when}: {string.Join("; ", idle)}, so the case can't tell whether anything stops it", evidence);
        return needs;
    }

    // The caravans of the held colony that would stand still anyway.
    private static IEnumerable<string> IdleOf(JsonObject snapshot, Colony? held) =>
        from caravan in snapshot["travel"]!["caravans"]!.AsObject()
        where held != null && (int)caravan.Value!["colony"]! == held.Id
        let rests = (bool)caravan.Value!["rests"]!
        where rests || !(bool)caravan.Value["way"]!["moving"]!
        select $"{held!.Name}'s caravan {caravan.Key} {(rests ? "rests for the night" : "has nowhere to go")}";

    // The caravans of the held colony whose pawns' needs changed between the two looks.
    private static IEnumerable<string> NeedsOf(JsonObject first, JsonObject second, Colony? held) =>
        from caravan in second["travel"]!["caravans"]!.AsObject()
        where held != null && (int)caravan.Value!["colony"]! == held.Id && first["travel"]!["caravans"]![caravan.Key] is { } then
            && !JsonNode.DeepEquals(then["needs"], caravan.Value["needs"])
        select $"the needs of the pawns in {held!.Name}'s caravan {caravan.Key} go on";

    // What one game does that it should not. The speeds are rounded, so that both games usually say the same.
    private List<string> ClockProblems(JsonObject first, JsonObject second, Colony? held, bool caravans)
    {
        var problems = new List<string>();
        double timer = I(second, "timer") - I(first, "timer");
        double Speed(Func<JsonObject, int> ticks) => Math.Round((ticks(second) - ticks(first)) / timer, 1);
        void Compare(string clock, double speed, double wanted)
        {
            if (speed != wanted) problems.Add($"{clock} {(speed == 0 ? "is paused" : $"runs at speed {speed}")}, not {(wanted == 0 ? "paused" : $"at {wanted}")},");
        }
        var wanted = Colonies.ToDictionary(c => c, c => c == held ? 0 : c == a ? SpeedA : SpeedB);
        foreach (var colony in Colonies) Compare($"{colony.Name}'s map", Speed(s => Ticks(s, colony)), wanted[colony]);
        Compare("the world", Speed(WorldTicks), wanted.Values.Max());

        var before = first["travel"]!["caravans"]!.AsObject();
        foreach (var (name, now) in second["travel"]!["caravans"]!.AsObject())
        {
            if (before[name] is not { } then) continue;
            var colony = Colonies.First(c => c.Id == (int)now!["colony"]!);
            // Of a caravan that rests or has arrived, only the needs show that it goes on.
            if (colony != held && JsonNode.DeepEquals(then["needs"], now!["needs"]))
                problems.Add($"{colony.Name}'s caravan {name} stands still, needs and all,");
            if (colony == held && caravans && !JsonNode.DeepEquals(then["way"], now!["way"]))
                problems.Add($"{colony.Name}'s caravan {name} travels on");
        }
        return problems;
    }

    // Colony A's second caravan has no meeting, and stops too.
    private async Task MeetingAsync(JsonObject evidence)
    {
        var (party, second, other) = (await CaravanAsync(a!), await CaravanAsync(a!), await CaravanAsync(b!));
        await TravelAsync(party, second, other);
        await CheckAsync("before the meeting", evidence, []);
        var meeting = await MeetAsync(party);
        var needs = await CheckAsync("while the caravan meets another", evidence, [meeting], held: a, travelling: other);
        await AnswerAsync(meeting, meeting.Leave);
        await CheckAsync("after the caravan moved on", evidence, []);
        if (needs.Count > 0) throw new CaseFailure($"while the caravan meets another: {string.Join("; ", needs)}", evidence);
    }

    // Only the maps' clocks matter here, and a clock is the whole map's: whoever stands on it, stops with it.
    private async Task VisitorAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        const string visitor = "cy02 visitor";
        await ColonistAsync(b!, visitor, at: a!);
        evidence["visitor"] = await WaitColoniesAsync(r => r["shared"]!["colonists"]!.AsArray()
            .Any(c => (int)c!["colony"]! == b!.Id && (int)c["map"]! == a!.Map), "setup: no colonist of colony B is on colony A's map");
        await ResumeAsync();
        var meeting = await MeetAsync(party);
        await CheckAsync("while the caravan meets another", evidence, [meeting], held: a, caravans: false);
        await AnswerAsync(meeting, meeting.Leave);
        await CheckAsync("after the caravan moved on", evidence, []);
    }

    // The game itself refuses an incident on a tile with a map, so the caravan leaves home first.
    private async Task SecondIncidentAsync(JsonObject evidence)
    {
        var party = await CaravanAsync(a!);
        var sent = await SendCaravanToTile(host, party.Name);
        await WaitCaravanSentAsync(sent);
        await RunUntilArrivedAsync(sent);
        await ResumeAsync();
        var meeting = await MeetAsync(party, check: true);
        var second = await FireAsync(party, demand: true, check: true);
        evidence["second_incident"] = second.DeepClone();
        // A demand can also happen without a dialog.
        await CheckOnlyDialogsAsync("after a demand came during the meeting", evidence, [meeting],
            (bool?)second["fired"] == false ? [] : ["the game let the demand happen"]);
        await AnswerAsync(meeting, meeting.Leave);
        await CheckAsync("after the caravan moved on", evidence, []);
        // The same demand happens now, so it was the meeting that kept it away.
        var demand = await MeetAsync(party, demand: true, check: true);
        await CheckOnlyDialogsAsync("after a demand came later", evidence, [demand]);
        await AnswerAsync(demand, demand.Leave);
        await CheckAsync("after the demand", evidence, []);
    }

    private async Task CheckOnlyDialogsAsync(string when, JsonObject evidence, Encounter[] open, params string[] found)
    {
        var problems = found.ToList();
        var report = new JsonObject();
        evidence[when] = report;
        foreach (var player in Peers) await CheckDialogsAsync(player, open, report, problems);
        if (problems.Count > 0) throw new CaseFailure($"{when}: {string.Join("; ", problems)}", evidence);
    }

    private async Task TradeAsync(JsonObject evidence)
    {
        var (party, other) = (await CaravanAsync(a!), await CaravanAsync(b!));
        await TravelAsync(party, other);
        await AnswerAsync(await MeetAsync(party), "CaravanMeeting_Trade");
        await WaitPair(p => p.All(v => v["trades"]!.AsArray().Any(t => party.Pawns.Contains((string?)t!["negotiator"]))));
        await CheckAsync("while the caravan trades", evidence, [], held: a, caravans: false);
        await CloseTradeAsync(party);
        await CheckAsync("after the trade", evidence, []);
    }

    // The faster colony changes at half time, and each colony plays on for a while as the other one thinks.
    private async Task DayAsync(JsonObject evidence)
    {
        var (partyA, partyB) = (await CaravanAsync(a!), await CaravanAsync(b!));
        await SetOffAsync(partyA, partyB);
        var start = await WaitPair();
        async Task RunAsync(int ticks, params Colony[] colonies) => await WaitPair(
            p => p.Zip(start).All(v => colonies.All(c => Ticks(v.First, c) >= Ticks(v.Second, c) + ticks)), DaySeconds);

        await SpeedsAsync("Superfast", "Ultrafast");
        await RunAsync(DayTicks / 6, a!, b!);
        var meetingA = await MeetAsync(partyA);
        await RunAsync(DayTicks / 2, b!);
        await AnswerAsync(meetingA, meetingA.Leave);
        await SpeedsAsync("Ultrafast", "Superfast");
        var meetingB = await MeetAsync(partyB);
        await RunAsync(DayTicks / 2, a!);
        await AnswerAsync(meetingB, meetingB.Leave);
        await RunAsync(DayTicks, a!, b!);
        // Multiplayer has compared the games for the whole day.
        var end = await WaitPair();
        var compared = await WaitPair(p => I(p[1], "last_valid_tick") >= I(end[1], "timer"));
        evidence["start"] = Arr(start);
        evidence["end_of_day"] = Arr(compared);
    }

    // CY01 checks the needs; here they only show in the evidence.
    private async Task SplitAsync(JsonObject evidence)
    {
        var (party, other) = (await CaravanAsync(a!, colonists: 2), await CaravanAsync(b!));
        await TravelAsync(party, other);
        await StartSplitAsync(party);
        await CheckAsync("while the caravan is split", evidence, [], held: a);
        await UseSplitAsync(party, "cancel");
        await CheckAsync("after the split was cancelled", evidence, []);
        await StartSplitAsync(party);
        await CheckAsync("while the caravan is split again", evidence, [], held: a);
        await UseSplitAsync(party, "move", new JsonObject { ["pawn"] = party.Pawns[1] });
        await UseSplitAsync(party, "accept");
        await CheckAsync("after the split", evidence, []);
    }

    private async Task SplitResultAsync(JsonObject evidence)
    {
        const int all = 400, chosen = 150;
        var party = await CaravanAsync(a!, colonists: 2);
        await ResumeAsync();
        await StartSplitAsync(party);
        await UseSplitAsync(party, "move", new JsonObject { ["pawn"] = party.Pawns[1] });
        await UseSplitAsync(party, "move", new JsonObject { ["silver"] = chosen });
        await UseSplitAsync(party, "accept");
        await host.InvokeAsync("pause", ct);
        // Equal in both games.
        var after = await MeetingsAsync();
        evidence["after_split"] = after;
        var got = after["caravans"]!.AsArray()
            .Select(c => $"{string.Join(" and ", c!["pawns"]!.AsArray())} with {c["silver"]} silver of colony {c["colony"]}").Order().ToArray();
        string[] wanted = [$"{party.Pawns[0]} with {all - chosen} silver of colony {a!.Id}", $"{party.Pawns[1]} with {chosen} silver of colony {a.Id}"];
        if (!got.SequenceEqual(wanted))
            throw new CaseFailure($"The split should leave the caravans {string.Join(", ", wanted)}, and left {string.Join(", ", got)}", evidence);
        if (after["sessions"]!.AsArray().Count > 0)
            throw new CaseFailure($"The split is done, and these sessions are still open: {after["sessions"]!.ToJsonString()}", evidence);
    }
}
