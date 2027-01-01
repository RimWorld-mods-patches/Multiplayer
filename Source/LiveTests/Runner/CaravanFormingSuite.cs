using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Two colonies in one game: colony A, the host's, and colony B, which the client founds. While a player forms or reforms
/// a caravan, only the players of that colony may see the window and change it. The cases check what each player is
/// offered and what both games hold, so they also run on a build with a fix. Each map has its own speed, as the game is
/// hosted with async time.
/// </summary>
internal sealed class CaravanFormingSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : MultiplayerSuite(hostPeer, clientPeer, token)
{
    private const string ColonyB = "Live colony B", MapB = "B";
    private const string Window = "Multiplayer.Client.CaravanFormingProxy";
    private const string DialogsOption = "MpCaravanFormingSession";

    /// <summary>
    /// The synced commands of a session, and "count", which changes the count of a pawn. Those that can end it come last,
    /// and the owner's own "send" and "reform" are tried too when the other player's did nothing: the game may refuse them
    /// for another reason than the sender.
    /// </summary>
    private static readonly string[] Commands = ["supplies", "route", "count", "reset", "cancel", "send", "reform"];

    public static readonly SuiteDefinition Definition = Define("caravan-forming",
        "Two colonies: only the one that forms a caravan gets its window", [],
        (h, c, t) => new CaravanFormingSuite(h, c, t));

    /// <summary>A colony with the player who runs it. The home map is null for colony A, whose map the actions use by default.</summary>
    private sealed record Colony(Peer Player, int Id, string Name, string? Home, string HomeKey);

    /// <summary>A colony's traveller at a camp of their own.</summary>
    private sealed record Camp(string Name, string Traveller);

    // Null until the game is set up.
    private Colony? a, b;
    private int camps;

    public override List<CaseResult> Cases { get; } =
    [
        new("CF01", "Colony A reforms a caravan at a camp; colony B's player is not offered its window") { NeedsWindow = true },
        new("CF02", "Colony B's player sends each command of colony A's session; none changes anything"),
        new("CF03", "Colony B reforms a caravan; colony A's player is not offered its window, and no command of theirs changes anything")
            { NeedsWindow = true },
        new("CF04", "Both players of colony A open and change one window, and the client sends the caravan") { NeedsWindow = true },
        new("CF05", "Colony A sends a caravan from its home map while colony B plays on its own; both games have the same caravan")
            { NeedsWindow = true },
    ];

    public override async Task RunAsync()
    {
        (string Id, Func<Task<JsonNode>> Run)[] cases =
        [
            ("CF01", async () => await ReformedAsync(() => a!, () => b!, offer: true, commands: false)),
            ("CF02", async () => await ReformedAsync(() => a!, () => b!, offer: false, commands: true)),
            ("CF03", async () => await ReformedAsync(() => b!, () => a!, offer: true, commands: true)),
            ("CF04", SharedWindowAsync),
            ("CF05", WhileOtherPlaysAsync),
        ];
        foreach (var (id, run) in cases)
        {
            try
            {
                await Step(id, run);
            }
            // Some cases fail until their fix is merged, and the others still have to run. Without two colonies none can.
            catch (CaseFailure) when (b != null && id != cases[^1].Id)
            {
                Console.WriteLine("Warm-joining the client, so the next case starts from the host's game...");
                await ResyncClientAsync();
            }
        }
    }

    private async Task SetUpAsync()
    {
        await Connect(multifaction: true);
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        await FoundColonyAsync(ColonyB, MapB);
        // Founding gives the games different ideoligions until the client loads the host's game (RIMW-233).
        await WarmJoinAsync();
        var report = await ColoniesAsync(host);
        var own = (int)report["own"]!["colony"]!;
        var name = (string)report["shared"]!["colonies"]!.AsArray().First(c => (int)c!["id"]! == own)!["name"]!;
        var map = (int)report["shared"]!["maps"]!.AsArray().First(m => (int?)m!["colony"] == own)!["id"]!;
        a = new Colony(host, own, name, null, $"map {map}");
        b = new Colony(client, ColonyId(report, ColonyB) ?? throw new CaseFailure("setup: there is no colony B"), ColonyB, MapB, MapB);
    }

    // Pauses, puts each player into their own colony, looking at its map, and removes what the last case left.
    private async Task StartCaseAsync()
    {
        if (b == null) await SetUpAsync();
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        if ((int?)(await ColoniesAsync(client))["own"]!["colony"] != b!.Id) await TakeColonyAsync(client, ColonyB);
        await ClearAsync();
    }

    private async Task ClearAsync()
    {
        foreach (var peer in Peers) await UseWindowAsync(peer, "close");
        await host.EventAsync("clear forming", "forming_cleared", ct);
        await FormingAsync(f => f["caravans"]!.AsArray().Count == 0 && f["maps"]!.AsObject().Count == 2);
        foreach (var colony in new[] { a!, b! }) await ViewAsync(colony.Player, colony.Home);
    }

    private Task ViewAsync(Peer peer, string? map) =>
        peer.RequestAsync("view", "view_requested", new JsonObject { ["map"] = map }, ct);

    private Task UseWindowAsync(Peer peer, string action, JsonObject? request = null)
    {
        request ??= new JsonObject();
        request["do"] = action;
        return peer.RequestAsync("forming window", "forming_window", request, ct);
    }

    /// <summary>What the paused games hold of maps, sessions and caravans, once it is equal in both and meets the condition.</summary>
    private async Task<JsonObject> FormingAsync(Func<JsonObject, bool>? condition = null) =>
        (JsonObject)(await WaitState(new JsonObject { ["forming"] = true }, s => condition?.Invoke((JsonObject)s["forming"]!) != false, 30))
            [0]["forming"]!.DeepClone();

    private static JsonObject? Session(JsonObject forming, string map) => forming["maps"]?[map]?["session"] as JsonObject;

    /// <summary>A new colonist of the colony leaves home and camps next to it.</summary>
    private async Task<Camp> CampAsync(Colony owner)
    {
        var camp = new Camp($"camp {++camps}", $"traveller {camps}");
        await SpawnAsync(owner, camp.Traveller);
        await owner.Player.RequestAsync("caravan", "caravan_formed",
            new JsonObject { ["name"] = $"caravan {camps}", ["pawns"] = new JsonArray(camp.Traveller) }, ct);
        await owner.Player.RequestAsync("camp", "camped",
            new JsonObject { ["caravan"] = $"caravan {camps}", ["name"] = camp.Name }, ct, 180);
        await FormingAsync(f => (int?)f["maps"]?[camp.Name]?["faction"] == owner.Id);
        return camp;
    }

    private Task SpawnAsync(Colony owner, string colonist) =>
        owner.Player.RequestAsync("colonist", "spawned", new JsonObject { ["name"] = colonist, ["map"] = owner.Home }, ct);

    // The owner presses the camp's Reform caravan button and chooses a route, so that nothing but the sender speaks
    // against a command. The window stays open, as it does for a player.
    private async Task<JsonObject> ReformAsync(Colony owner, Camp camp)
    {
        await owner.Player.RequestAsync("press", "pressed",
            new JsonObject { ["world_object"] = camp.Name, ["label_key"] = "CommandReformCaravan" }, ct);
        await FormingAsync(f => (int?)Session(f, camp.Name)?["faction"] == owner.Id);
        await ViewAsync(owner.Player, camp.Name);
        await UseWindowAsync(owner.Player, "route");
        return await FormingAsync(f => (int?)Session(f, camp.Name)?["destination_tile"] >= 0);
    }

    private async Task<JsonNode> ReformedAsync(Func<Colony> ownerOf, Func<Colony> otherOf, bool offer, bool commands)
    {
        await StartCaseAsync();
        var (owner, other) = (ownerOf(), otherOf());
        var camp = await CampAsync(owner);
        var evidence = new JsonObject { ["session"] = await ReformAsync(owner, camp) };
        var problems = new List<string>();
        try
        {
            if (offer) await CheckOfferAsync(owner, other, camp, problems, evidence);
            if (commands) await CheckCommandsAsync(owner, other, camp, problems, evidence);
            await PlayOnAsync(problems);
        }
        // What was found before a later step broke still belongs in the result.
        catch (Exception e) when (problems.Count > 0 && e is not (OperationCanceledException or CaseBlocked))
        {
            problems.Add("then the case could not go on: " + e.Message);
        }
        return problems.Count == 0 ? evidence : throw new CaseFailure(string.Join("; ", problems), evidence);
    }

    // The groups of a player's colonist bar whose Dialogs button offers a forming window.
    private async Task<List<string>> OffersAsync(Peer peer, JsonObject evidence)
    {
        var snapshot = await peer.SnapshotAsync(ct);
        var groups = snapshot["dialogs_button"] as JsonArray
            ?? throw new CaseFailure($"setup: the {peer.Role} can't tell what the Dialogs button offers");
        evidence["offered_to_" + peer.Role] = groups.DeepClone();
        return groups.Where(g => g!["options"]!.AsArray().Any(o => o!["keys"]!.AsArray().Any(k => (string?)k == DialogsOption)))
            .Select(g => (string)g!["group"]!).ToList();
    }

    private async Task CheckOfferAsync(Colony owner, Colony other, Camp camp, List<string> problems, JsonObject evidence)
    {
        if (!(await OffersAsync(owner.Player, evidence)).Contains(camp.Name))
            throw new CaseFailure($"The {owner.Player.Role}, who reforms the caravan, is not offered its window on the Dialogs button", evidence);
        var offered = await OffersAsync(other.Player, evidence);
        if (offered.Count > 0)
            problems.Add($"The {other.Player.Role} of {other.Name} is offered the window of {owner.Name}'s caravan, on the Dialogs "
                + $"button of {string.Join(", ", offered)}");
        if (await HasWindowAsync(other.Player))
            problems.Add($"The {other.Player.Role} of {other.Name} has the window of {owner.Name}'s caravan open");

        // The other player starts a caravan of their own at the same camp, which has a session already.
        await UseWindowAsync(other.Player, "close");
        var before = await FormingAsync();
        var (ownerSaw, otherSaw) = (await MessagesAsync(owner.Player), await MessagesAsync(other.Player));
        var (after, reached, apart) = await SendAsync(() => UseWindowAsync(other.Player, "open", new JsonObject { ["map"] = camp.Name }));
        if (apart != null) throw new CaseFailure($"After the {other.Player.Role} of {other.Name} started a caravan there too: {apart}", evidence);
        if (!reached) problems.Add($"The start of a caravan by the {other.Player.Role} of {other.Name} did not reach both games");
        var told = (await MessagesAsync(other.Player)).Except(otherSaw).ToList();
        evidence["told_why_not"] = new JsonArray(told.Select(m => (JsonNode)m).ToArray());
        if (told.Count == 0) problems.Add($"The {other.Player.Role} of {other.Name} started a caravan there too, and got no message");
        if ((await MessagesAsync(owner.Player)).Except(ownerSaw).ToList() is { Count: > 0 } extra)
            problems.Add($"The {owner.Player.Role} got a message about it: {string.Join(", ", extra)}");
        var changes = Acceptance.Differences(before, after, "before", "after");
        if (changes.Count > 0)
            problems.Add($"The {other.Player.Role} of {other.Name} started a caravan there too, which changed {string.Join(", ", changes.Take(3))}");
        if (await HasWindowAsync(other.Player))
        {
            problems.Add($"The {other.Player.Role} of {other.Name} started a caravan there too, and got the window of {owner.Name}'s caravan");
            await UseWindowAsync(other.Player, "close");
        }
    }

    private async Task<List<string>> MessagesAsync(Peer peer) =>
        (await peer.RequestAsync("state", "state", new JsonObject { ["messages"] = true }, ct))["messages"]!.AsArray()
            .Select(m => (string)m!).ToList();

    private async Task<bool> HasWindowAsync(Peer peer) =>
        (await peer.SnapshotAsync(ct))["windows"]!.AsArray().Any(w => (string?)w == Window);

    // A command that ended the session, or took its colonist out, would hide what the next one does, so the owner then
    // starts again: at the same camp, or at a new one after "send" and "reform".
    private async Task CheckCommandsAsync(Colony owner, Colony other, Camp camp, List<string> problems, JsonObject evidence)
    {
        var results = new JsonObject();
        evidence["commands"] = results;
        var before = await FormingAsync();
        foreach (var command in Commands)
        {
            var (after, reached, apart) = await SendAsync(other.Player, camp, command);
            if (!reached)
                problems.Add($"\"{command}\" from the {other.Player.Role} of {other.Name} did not reach both games, so the case "
                    + "shows nothing about it");
            if (apart != null)
            {
                results[command] = apart;
                problems.Add($"\"{command}\" from the {other.Player.Role} of {other.Name}: {apart}");
                return;
            }
            var changes = Acceptance.Differences(before, after, "before", "after");
            var result = new JsonObject { ["reached_both_games"] = reached, ["changes"] = new JsonArray(changes.Select(c => (JsonNode)c).ToArray()) };
            results[command] = result;
            if (changes.Count > 0)
                problems.Add($"\"{command}\" from the {other.Player.Role} of {other.Name} changed {string.Join(", ", changes.Take(3))}");
            if (changes.Count == 0 && command is "send" or "reform")
            {
                await UseWindowAsync(owner.Player, "close");
                (after, _, apart) = await SendAsync(owner.Player, camp, command);
                if (apart != null) throw new CaseFailure($"\"{command}\" from the owner: {apart}", evidence);
                var own = Acceptance.Differences(before, after, "before", "after");
                result["owner_changes"] = new JsonArray(own.Select(c => (JsonNode)c).ToArray());
                if (own.Count == 0)
                    problems.Add($"\"{command}\" changes nothing for the owner either, so the case shows nothing about it");
            }
            if (command == Commands[^1]) return;
            if (command == "send")
            {
                await ClearAsync();
                camp = await CampAsync(owner);
                before = await ReformAsync(owner, camp);
            }
            else if (changes.Count > 0 && command is "count" or "reset" or "cancel")
            {
                await UseWindowAsync(owner.Player, "close");
                if (Session(after!, camp.Name) != null) (after, _, _) = await SendAsync(owner.Player, camp, "cancel");
                if (after == null || Session(after, camp.Name) != null)
                    throw new CaseFailure("The owner could not cancel the session", evidence);
                before = await ReformAsync(owner, camp);
            }
            else before = after!;
        }
    }

    // Sends one command without a window, and waits until both games ran it. Apart says how the games differ after it.
    private Task<(JsonObject? After, bool Reached, string? Apart)> SendAsync(Peer sender, Camp camp, string command) =>
        SendAsync(() => sender.RequestAsync("forming command", "forming_command",
            new JsonObject { ["map"] = camp.Name, ["command"] = command, ["pawn"] = camp.Traveller }, ct));

    private async Task<(JsonObject? After, bool Reached, string? Apart)> SendAsync(Func<Task> send)
    {
        var start = await WaitPair();
        await send();
        try
        {
            var arrived = start;
            var reached = true;
            try
            {
                await Until(async () =>
                {
                    arrived = await WaitPair();  // fails at once on a desync
                    return arrived.Select((v, i) => I(v, "received_commands") > I(start[i], "received_commands")).All(x => x);
                }, 20, "the command did not arrive");
            }
            catch (TimeoutException)
            {
                reached = false;
            }
            // A command is counted when it arrives, and runs a few ticks of the timer later, which runs on while the game is
            // paused.
            await WaitPair(p => p.Select((v, i) => I(v, "timer") >= I(arrived[i], "timer") + 90).All(x => x));
            return (await FormingAsync(), reached, null);
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException)
        {
            return (null, true, e.Message);
        }
    }

    // Both home maps run on, long enough for Multiplayer to compare the games again.
    private async Task PlayOnAsync(List<string>? problems = null)
    {
        try
        {
            var start = await WaitPair();
            // Not RunPairUntil, which takes a camp that waits for its session for a stopped clock.
            await ResumeAsync();
            try
            {
                await WaitPair(p => p.Select((v, i) => HomeTicks(v).Zip(HomeTicks(start[i]), (now, then) => now >= then + 300).All(x => x)).All(x => x)
                    && I(p[1], "last_valid_tick") > I(start[1], "last_valid_tick"));
            }
            finally
            {
                await host.InvokeAsync("pause", ct);
            }
            await FormingAsync();
        }
        catch (Exception e) when (problems != null && e is CaseFailure or TimeoutException)
        {
            problems!.Add("then, while the game ran on: " + e.Message);
        }
    }

    private Task ResumeAsync() =>
        host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = "Superfast" }, ct);

    // The two colonies' maps are the first ones; a camp stands still while its session is open.
    private static int[] HomeTicks(JsonObject snapshot) =>
        snapshot["maps"]!.AsArray().Take(2).Select(m => (int)m!["ticks"]!).ToArray();

    private async Task<JsonNode> SharedWindowAsync()
    {
        await StartCaseAsync();
        await TakeColonyAsync(client, a!.Name);
        await ViewAsync(client, null);
        const string traveller = "cf04 traveller";
        await SpawnAsync(a, traveller);
        await UseWindowAsync(host, "open");
        var opened = await FormingAsync(f => (int?)Session(f, a.HomeKey)?["faction"] == a.Id);
        // The host's window is open already, and comes back from the button too.
        await UseWindowAsync(host, "close");
        foreach (var peer in Peers)
        {
            await OpenFromDialogsButton(peer, DialogsOption);
            if (!await HasWindowAsync(peer)) throw new CaseFailure($"The {peer.Role} did not get the window from the Dialogs button");
        }

        await ChooseAsync(client, a, traveller);
        await UseWindowAsync(host, "route");
        await FormingAsync(f => (int?)Session(f, a.HomeKey)?["destination_tile"] >= 0);
        foreach (var peer in Peers)
        {
            var was = (bool)Session(await FormingAsync(), a.HomeKey)!["selects_supplies"]!;
            await UseWindowAsync(peer, "supplies");
            await FormingAsync(f => (bool?)Session(f, a.HomeKey)?["selects_supplies"] == !was);
        }
        var changed = await FormingAsync();
        var sent = await SendFromWindowAsync(client, a, traveller);
        await PlayOnAsync();
        return new JsonObject { ["opened"] = opened, ["changed"] = changed, ["sent"] = sent };
    }

    private async Task<JsonNode> WhileOtherPlaysAsync()
    {
        await StartCaseAsync();
        const string traveller = "cf05 traveller";
        await SpawnAsync(a!, traveller);
        await UseWindowAsync(host, "open");
        var opened = await FormingAsync(f => (int?)Session(f, a!.HomeKey)?["faction"] == a!.Id);
        // Colony B plays while colony A decides: only colony A's map waits.
        var start = await WaitPair();
        await MapSpeedAsync(client, MapB, "Normal");
        var played = await WaitPair(p => p.Select((v, i) => HomeTicks(v)[1] >= HomeTicks(start[i])[1] + 120).All(x => x));
        await host.InvokeAsync("pause", ct);
        if (played.Select((v, i) => HomeTicks(v)[0] != HomeTicks(start[i])[0]).Any(x => x))
            throw new CaseFailure("Colony A's map ran on while its caravan was being formed");

        await ChooseAsync(host, a!, traveller);
        await UseWindowAsync(host, "route");
        await FormingAsync(f => (int?)Session(f, a!.HomeKey)?["destination_tile"] >= 0);
        var sent = await SendFromWindowAsync(host, a!, traveller);
        await PlayOnAsync();
        return new JsonObject { ["opened"] = opened, ["played"] = Arr(played), ["sent"] = sent };
    }

    private async Task ChooseAsync(Peer player, Colony owner, string traveller)
    {
        await UseWindowAsync(player, "count", new JsonObject { ["pawn"] = traveller, ["count"] = 1 });
        await FormingAsync(f => Session(f, owner.HomeKey)?["counts"]!.AsArray().Any(c => (string?)c == $"{traveller}: 1") == true);
    }

    // Presses Send, then runs the game until the colonist has left the map as a caravan of their colony.
    private async Task<JsonNode> SendFromWindowAsync(Peer player, Colony owner, string traveller)
    {
        await UseWindowAsync(player, "send");
        var gathering = await FormingAsync(f => Session(f, owner.HomeKey) == null
            && f["maps"]![owner.HomeKey]!["gathering"]!.AsArray().Any(g => Has(g, traveller)));
        await ResumeAsync();
        try
        {
            await Until(async () =>
            {
                await WaitPair();  // fails at once on a desync
                var state = await host.RequestAsync("state", "state", new JsonObject { ["forming"] = true }, ct);
                return state["forming"]?["caravans"]?.AsArray().Any(c => Has(c, traveller)) == true;
            }, 180, $"{traveller} did not leave the map as a caravan");
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }
        var travelling = await FormingAsync();
        var caravans = travelling["caravans"]!.AsArray();
        if (caravans.Count != 1 || !Has(caravans[0], traveller) || (int?)caravans[0]!["faction"] != owner.Id)
            throw new CaseFailure($"Wanted one caravan, of {owner.Name} with {traveller}: {caravans.ToJsonString()}", travelling);
        return new JsonObject { ["gathering"] = gathering, ["travelling"] = travelling };
    }

    private static bool Has(JsonNode? group, string pawn) => group!["pawns"]!.AsArray().Any(p => (string?)p == pawn);
}
