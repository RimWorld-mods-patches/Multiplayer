using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// What happens when a caravan attacks another, is ambushed, or is the first to reach the escape ship. The game makes the
/// map in a long event after the command or the tick that caused it, when it no longer runs for the colony that owns the
/// caravan, and pauses then. The cases run in five suites: with one or two colonies, with async time, and with
/// Multiplayer's arbiter. They check what each game holds, so they also run on a build with a fix.
/// </summary>
internal sealed class CaravanAttackSuite : MultiplayerSuite
{
    private const string ColonyB = "Live colony B", MapB = "B";
    private const string NoFactionLog = "Couldn't set the faction context for map gen";
    private const string EmptyCollectionLog = "Getting random element from empty collection";

    /// <summary>An in-game hour.</summary>
    private const int Hour = 2500;

    /// <summary>How long a battle goes on where a case needs no whole hour, and after its last enemy is gone.</summary>
    private const int Moment = 600;

    /// <summary>How long every game may take to make a map.</summary>
    private const int MapSeconds = 120;

    /// <summary>What a suite is hosted with, and its cases in the order they run.</summary>
    private sealed record Setup(string Suite, string Description, string[] Cases, bool Colonies = false, bool AsyncTime = false,
        bool WithArbiter = false);

    private static readonly Setup[] Setups =
    [
        new("caravan-attack", "One colony: its caravan attacks another and wins", ["CAT01", "CAT02"]),
        new("caravan-attack-async", "One colony with async time: its caravan attacks another", ["CAT03"], AsyncTime: true),
        new("caravan-attack-arbiter", "One colony with an arbiter: its caravan attacks another, wins and reforms, and a player joins",
            ["CAT04", "CAT05", "CAT13"], WithArbiter: true),
        // The reform follows the win of CAT07, and the ambush has a battle of its own.
        new("caravan-attack-colonies", "Two colonies: attacks, ambushes and the first visit to the escape ship",
            ["CAT06", "CAT07", "CAT09", "CAT08", "CAT10"], Colonies: true),
        new("caravan-attack-colonies-arbiter", "Two colonies with an arbiter: a caravan attacks another, wins and reforms",
            ["CAT11", "CAT12"], Colonies: true, WithArbiter: true),
    ];

    // All start in one world. The one made from the async suite's name has a faction whose ideoligion the game removes at
    // once, with an error.
    public static readonly SuiteDefinition[] Definitions = Setups.Select(s => Define(s.Suite, s.Description, [],
        (h, c, t) => new CaravanAttackSuite(h, c, t, s), startingGame: StartingGame.For("caravan-attack"), arbiter: s.WithArbiter)).ToArray();

    /// <summary>A colony with the player who runs it. The home map is null for colony A, whose map the actions use by default.</summary>
    private sealed record Colony(Peer Player, int Id, string Name, string? Home);

    /// <summary>The battle that is going on, with the colony whose caravan fights it and its colonists.</summary>
    private sealed record Battle(string Name, string Def, Colony Owner, string[] Fighters)
    {
        /// <summary>Whether the games know it by its name yet.</summary>
        public bool Named { get; set; }
    }

    private readonly Setup setup;
    private readonly Dictionary<string, Func<Task<JsonNode>>> work;

    // Null until the game is set up; b stays null with one colony.
    private Colony? a, b;
    private Battle? battle;
    private int parties;
    private Dictionary<Peer, LogTail> logs = new();

    private CaravanAttackSuite(Peer hostPeer, Peer clientPeer, CancellationToken token, Setup setup) : base(hostPeer, clientPeer, token)
    {
        this.setup = setup;
        work = new()
        {
            ["CAT01"] = PausesAsync,
            ["CAT02"] = () => WinAsync(Moment),
            ["CAT03"] = PausesAsync,
            ["CAT04"] = async () =>
            {
                var evidence = await SameBattleAsync();
                await PlayOnAsync();
                return evidence;
            },
            ["CAT05"] = async () => new JsonObject { ["won"] = await WinAsync(Moment), ["reformed"] = await ReformAsync() },
            ["CAT06"] = SameBattleAsync,
            ["CAT07"] = () => WinAsync(Hour),
            ["CAT08"] = AmbushAsync,
            ["CAT09"] = ReformAsync,
            ["CAT10"] = EscapeShipAsync,
            ["CAT11"] = SameBattleAsync,
            ["CAT12"] = async () => new JsonObject { ["won"] = await WinAsync(Hour), ["reformed"] = await ReformAsync() },
            ["CAT13"] = JoinAsync,
        };
        Cases = setup.Cases.Select(id => new CaseResult(id, Names[id])).ToList();
    }

    private static readonly Dictionary<string, string> Names = new()
    {
        ["CAT01"] = "A caravan attacks another at Superfast: both games open the battle map and pause, and the client can go on",
        ["CAT02"] = "The victory letter comes once, after the last enemy is gone",
        ["CAT03"] = "A caravan attacks another at Superfast, with async time: the new map is paused and the home map keeps its speed",
        ["CAT04"] = "A caravan attacks another: the arbiter makes the same map as both players, and the game goes on",
        ["CAT05"] = "The caravan wins and reforms: no desync, and the arbiter still plays",
        ["CAT06"] = "Colony A's caravan attacks another while colony B's player looks at another map: both games make the same battle",
        ["CAT07"] = "Colony A's battle goes on for an hour: the victory letter comes once, after the last enemy is gone",
        ["CAT08"] = "Colony B's caravan is ambushed and fights for an hour: the victory letter comes once, after the last enemy is gone",
        ["CAT09"] = "Colony A reforms the caravan after the win and travels on",
        ["CAT10"] = "Colony A's caravan is the first to reach the escape ship: the ship is colony A's in both games",
        ["CAT11"] = "Colony A's caravan attacks another: the arbiter makes the same battle as both players",
        ["CAT12"] = "Colony A's battle goes on for an hour, then the caravan wins, reforms and travels on: the arbiter still plays",
        ["CAT13"] = "A player joins mid-game: the arbiter still plays after the join point",
    };

    public override List<CaseResult> Cases { get; }

    public override async Task RunAsync()
    {
        string? blocked = null;
        foreach (var id in setup.Cases)
        {
            try
            {
                await Step(id, blocked == null ? work[id] : () => throw new CaseBlocked(blocked));
            }
            catch (CaseBlocked) when (blocked != null)
            {
            }
            // Some cases fail until their fix is merged, and the others still have to run. Without its colonies none can.
            catch (CaseFailure) when (a != null && id != setup.Cases[^1])
            {
                // The arbiter can't join again, so its game stays as the failed case left it.
                if (Arbiter != null) blocked = $"{id} failed, and the next case needs the battle and an arbiter that still plays";
                else await ResyncAsync();
            }
        }
    }

    private async Task SetUpAsync()
    {
        await Connect(multifaction: setup.Colonies, asyncTime: setup.AsyncTime);
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        if (setup.Colonies)
        {
            await FoundColonyAsync(ColonyB, MapB);
            // Founding gives the games different ideoligions until the client loads the host's game (RIMW-233).
            await WarmJoinAsync();
        }
        await host.EventAsync("battle rules", "battle_rules", ct);
        var report = await ColoniesAsync(host);
        if (setup.Colonies)
            b = new Colony(client, ColonyId(report, ColonyB) ?? throw new CaseFailure("setup: there is no colony B"), "colony B", MapB);
        a = new Colony(host, (int)report["own"]!["colony"]!, "colony A", null);
    }

    // Pauses, puts the client into colony B, and starts to read the logs for the case.
    private async Task StartCaseAsync()
    {
        if (a == null) await SetUpAsync();
        await ReturnAsync();
        logs = LoggingPeers.ToDictionary(p => p, p => new LogTail(p.LogPath));
    }

    private async Task ReturnAsync()
    {
        await host.InvokeAsync("pause", ct);
        await NoThreatsAsync();
        if (b != null && (int?)(await ColoniesAsync(client))["own"]!["colony"] != b.Id) await TakeColonyAsync(client, ColonyB);
    }

    private async Task ResyncAsync()
    {
        Console.WriteLine("Warm-joining the client, so the game goes on from the host's...");
        await ResyncClientAsync();
        await ReturnAsync();
    }

    private Task ViewAsync(Peer peer, string? map) =>
        peer.RequestAsync("view", "view_requested", new JsonObject { ["map"] = map }, ct);

    private static JsonObject BattlesRequest => new() { ["battles"] = true };

    /// <summary>What the paused games hold of battles, ships and caravans, once it is equal in all and meets the condition.</summary>
    private async Task<JsonObject> BattlesAsync(Func<JsonObject, bool>? condition = null) =>
        (JsonObject)(await WaitState(BattlesRequest, s => condition?.Invoke((JsonObject)s["battles"]!) != false, 30))[0]["battles"]!.DeepClone();

    /// <summary>The battle in a game's snapshot; there is never more than one.</summary>
    private static JsonObject? BattleIn(JsonObject snapshot) => (snapshot["battles"] as JsonObject)?.FirstOrDefault().Value as JsonObject;

    private static JsonObject? BattleMap(JsonObject snapshot) => BattleIn(snapshot) is { } found
        ? (JsonObject?)snapshot["maps"]!.AsArray().FirstOrDefault(m => (int)m!["id"]! == (int)found["map"]!) : null;

    private static int BattleTicks(JsonObject snapshot) => (int?)BattleMap(snapshot)?["ticks"] ?? -1;

    private static void ThrowAny(List<string> problems, JsonObject evidence)
    {
        if (problems.Count > 0) throw new CaseFailure(string.Join("; ", problems), evidence);
    }

    // Colonists of the colony leave home as a caravan, without supplies.
    private async Task<(string Caravan, string[] Pawns)> CaravanAsync(Colony owner)
    {
        await host.EventAsync("clear battles", "battles_cleared", ct);
        battle = null;
        await BattlesAsync(s => s["maps"]!.AsArray().Count + s["ships"]!.AsArray().Count + s["caravans"]!.AsArray().Count == 0);
        // Colonists only spawn for a player who looks at a map.
        await ViewAsync(owner.Player, owner.Home);
        parties++;
        string[] pawns = [$"fighter {parties}a", $"fighter {parties}b"];
        foreach (var pawn in pawns)
            await owner.Player.RequestAsync("colonist", "spawned",
                new JsonObject { ["name"] = pawn, ["map"] = owner.Home, ["violent"] = true }, ct);
        await owner.Player.RequestAsync("caravan", "caravan_formed",
            new JsonObject { ["name"] = $"caravan {parties}", ["pawns"] = new JsonArray(pawns.Select(p => (JsonNode)p).ToArray()) }, ct);
        return ($"caravan {parties}", pawns);
    }

    /// <summary>
    /// A caravan of the colony attacks one that it meets, or is ambushed, on the tile next to its home; a game in which that
    /// happens at <paramref name="speed"/> runs before it. Returns once every game has the battle map.
    /// </summary>
    private async Task OpenAsync(Colony owner, bool ambush = false, string? speed = null)
    {
        var (caravan, pawns) = await CaravanAsync(owner);
        var sent = await SendCaravanToTile(owner.Player, caravan);
        await WaitCaravanSentAsync(sent);
        await RunUntilArrivedAsync(sent);
        await BattlesAsync();
        // The other player, of whichever colony, looks at their own map.
        if (owner.Player == host) await ViewAsync(client, b?.Home);
        else await ViewAsync(host, a!.Home);
        if (speed != null)
        {
            await host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = speed }, ct);
            await WaitPair(p => p.All(v =>
                v["maps"]!.AsArray().All(m => (string?)m!["speed"] == speed && (bool?)m["paused"] == false)));
        }

        // No threat points of its own: a few raiders are enough, as nobody is hurt.
        var fired = await FireIncident(owner.Player, ambush ? "Ambush" : "CaravanMeeting", caravan, points: ambush ? 200 : null);
        if ((bool?)fired["fired"] != true) throw new CaseFailure("setup: the incident did not happen: " + fired.ToJsonString());
        if (!ambush) await PickInDialog(owner.Player, "CaravanMeeting_Attack");
        await EveryGameAsync("has no battle map", s => BattleIn(s) != null);
        battle = new Battle($"battle {parties}", ambush ? "Ambush" : "AttackedNonPlayerCaravan", owner, pawns);
    }

    /// <summary>
    /// Waits until every game, the arbiter's too, is done with its long events and meets the condition. Unlike
    /// <see cref="MultiplayerSuite.WaitPair"/> it doesn't stop at a desync, as the case then says what differs.
    /// </summary>
    private async Task EveryGameAsync(string otherwise, Func<JsonObject, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(MapSeconds);
        while (true)
        {
            string? problem = null;
            var onHost = await host.SnapshotAsync(ct);
            foreach (var peer in LoggingPeers)
            {
                var (snapshot, silence) = peer == host ? (onHost, null) : await AskAsync(peer);
                problem ??= snapshot == null ? silence
                    : snapshot["long_event"] is { } longEvent
                        ? $"The {peer.Role} is in the long event \"{longEvent}\", its timer at {snapshot["timer"]} and the host's at {onHost["timer"]}"
                    : condition(snapshot) ? null : $"The {peer.Role} {otherwise}";
            }
            if (problem == null) return;
            if (DateTime.UtcNow >= deadline) throw new CaseFailure($"{problem} after {MapSeconds} s");
            await Task.Delay(500, ct);
        }
    }

    // A frozen game may not answer at all.
    private async Task<(JsonObject? Snapshot, string? Silence)> AskAsync(Peer peer)
    {
        try
        {
            return (await peer.SnapshotAsync(ct), null);
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException
                                  || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, $"The {peer.Role} stopped responding: {e.Message}");
        }
    }

    /// <summary>
    /// The entries in which the paused games differ from the host's, read from each at once and without waiting for them to
    /// become equal: nothing may run in between. Both reports are kept as evidence.
    /// </summary>
    private async Task<List<string>> DifferencesAsync(JsonObject evidence)
    {
        var reports = new JsonObject();
        evidence["games"] = reports;
        var differences = new List<string>();
        foreach (var peer in LoggingPeers)
        {
            reports[peer.Role] = (await peer.RequestAsync("state", "state", BattlesRequest, ct))["battles"]?.DeepClone();
            if (peer != host) differences.AddRange(Acceptance.Differences(reports[host.Role], reports[peer.Role], host.Role, peer.Role));
        }
        return differences;
    }

    private static string Brief(List<string> differences) =>
        string.Join("; ", differences.Take(6)) + (differences.Count > 6 ? $"; and {differences.Count - 6} more" : "");

    /// <summary>Names the games that logged a text since the case started, or since the last time it was looked for.</summary>
    private void CheckLogs(List<string> problems, params string[] texts)
    {
        var lines = logs.ToDictionary(l => l.Key, l => l.Value.ReadNewLines());
        foreach (var text in texts)
            if (lines.Where(l => l.Value.Any(line => line.Contains(text))).Select(l => l.Key.Role).ToList() is { Count: > 0 } roles)
                problems.Add($"\"{text}\" is in the log of the {string.Join(" and the ", roles)}");
    }

    // CAT01 and CAT03. The two samples are apart, so that a map which only says that it is paused shows.
    private async Task<JsonNode> PausesAsync()
    {
        const string speed = "Superfast";
        await StartCaseAsync();
        await OpenAsync(a!, speed: speed);
        var first = await WaitPair();
        await Task.Delay(2000, ct);
        var second = await WaitPair();
        var evidence = new JsonObject { ["first"] = Arr(first), ["second"] = Arr(second) };
        var problems = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var battleMap = (int)BattleIn(first[i])!["map"]!;
            foreach (var map in second[i]["maps"]!.AsArray())
            {
                var id = (int)map!["id"]!;
                var ran = (int)map["ticks"]! - (int)first[i]["maps"]!.AsArray().First(m => (int)m!["id"]! == id)!["ticks"]!;
                var paused = (bool)map["paused"]! && (string?)map["speed"] == "Paused" && ran == 0;
                var name = id == battleMap ? "the battle map" : "the home map";
                if (id == battleMap || !setup.AsyncTime)
                {
                    if (!paused)
                        problems.Add($"In the {Peers[i].Role}'s game {name} is not paused: its speed is {map["speed"]}, and it ran {ran} "
                            + "ticks in 2 s");
                }
                else if ((string?)map["speed"] != speed || ran == 0)
                    problems.Add($"In the {Peers[i].Role}'s game {name} did not keep its speed: it is {map["speed"]} now, and it ran {ran} "
                        + "ticks in 2 s");
            }
        }
        var speeds = second.Select(v => string.Join(", ", v["maps"]!.AsArray().Select(m => $"map {m!["id"]} {m["speed"]}"))).ToArray();
        if (speeds[0] != speeds[1]) problems.Add($"The games show different speeds: host {speeds[0]}, client {speeds[1]}");
        ThrowAny(problems, evidence);

        if (!setup.AsyncTime)
        {
            await client.InvokeAsync("resume", ct);
            evidence["resumed"] = Arr(await WaitPair(p => p.All(v => BattleTicks(v) >= BattleTicks(second[0]) + 60)));
        }
        await host.InvokeAsync("pause", ct);
        await BattlesAsync();
        return evidence;
    }

    // CAT04, CAT06 and CAT11.
    private async Task<JsonNode> SameBattleAsync()
    {
        await StartCaseAsync();
        var evidence = new JsonObject();
        ThrowAny(await OpenAndCompareAsync(a!, ambush: false, evidence), evidence);
        return evidence;
    }

    private async Task<List<string>> OpenAndCompareAsync(Colony owner, bool ambush, JsonObject evidence)
    {
        await OpenAsync(owner, ambush);
        var problems = new List<string>();
        var differences = await DifferencesAsync(evidence);
        if (differences.Count > 0)
            problems.Add($"The games differ once the battle of {owner.Name} began, before they ran on: {Brief(differences)}");
        CheckLogs(problems, NoFactionLog);
        return problems;
    }

    // All games run on, the arbiter's too, and are still the same.
    private async Task PlayOnAsync()
    {
        var start = await WaitPair();
        await RunPairUntil(p => p.Zip(start).All(v => (int)v.First["game_tick"]! >= (int)v.Second["game_tick"]! + Moment), speed: "Superfast");
        await WaitSameGame();
    }

    // CAT13. The host makes a join point for the new player, and the arbiter has to load it too.
    private async Task<JsonNode> JoinAsync()
    {
        await StartCaseAsync();
        var evidence = await WarmJoinAsync();
        await PlayOnAsync();
        return evidence;
    }

    /// <summary>
    /// Uses the battle that the last case left. Without one, or with one that is over where the case needs enemies, colony A
    /// attacks again; when the games then differ, as CAT06 finds, the client joins again, so that this case finds its own faults.
    /// </summary>
    private async Task HaveBattleAsync(bool enemies, JsonObject evidence)
    {
        if (battle != null && (await WaitPair()).All(v => BattleIn(v) is { } found && !(enemies && (bool)found["won"]!)))
            return;
        await OpenAsync(a!);
        if (await DifferencesAsync(evidence) is { Count: > 0 } && Arbiter == null) await ResyncAsync();
    }

    // The buttons and actions that a case uses on a battle need its name.
    private async Task NameBattleAsync()
    {
        if (battle!.Named) return;
        await battle.Owner.Player.RequestAsync("name world object", "world_object_named",
            new JsonObject { ["name"] = battle.Name, ["def"] = battle.Def }, ct);
        battle.Named = true;
    }

    // CAT02, CAT05, CAT07 and CAT12.
    private async Task<JsonNode> WinAsync(int ticks)
    {
        await StartCaseAsync();
        var evidence = new JsonObject();
        await HaveBattleAsync(enemies: true, evidence);
        var problems = new List<string>();
        await FightAsync(ticks, problems, evidence);
        ThrowAny(problems, evidence);
        return evidence;
    }

    // CAT08.
    private async Task<JsonNode> AmbushAsync()
    {
        await StartCaseAsync();
        var evidence = new JsonObject();
        var problems = await OpenAndCompareAsync(b!, ambush: true, evidence);
        // From one game again, so that the rest of the case finds more than what follows from this.
        if (problems.Count > 0) await ResyncAsync();
        await FightAsync(Hour, problems, evidence);
        ThrowAny(problems, evidence);
        return evidence;
    }

    /// <summary>
    /// The battle goes on, then its last enemy is gone. The victory letter must come to the players of the colony that
    /// fought once, and not before, and to nobody else, and the battle is recorded for one of its colonists.
    /// </summary>
    private async Task FightAsync(int ticks, List<string> problems, JsonObject evidence)
    {
        try
        {
            await NameBattleAsync();
            var (name, owner) = (battle!.Name, battle.Owner);
            var before = await BattlesAsync();
            evidence["before"] = before;
            var start = await WaitPair();
            // It stops at the first sign that the battle is over: a game that finds it won and fails logs that every tick.
            await RunPairUntil(p => p.All(v => BattleTicks(v) >= BattleTicks(start[0]) + ticks) || p.Any(Over), 300, "Ultrafast");
            // Once both stand still, or a battle that ended in the last moment would count as won afterwards.
            var fought = await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
            evidence["fought"] = Arr(fought);
            if (fought.Any(Over))
            {
                var ran = (int)fought[0]["game_tick"]! - (int)start[0]["game_tick"]!;
                problems.Add($"The battle of {owner.Name} was over within {ran} ticks, before its last enemy was gone: {Show(fought)}");
                return;
            }
            if (!(await BattlesAsync())["maps"]![0]!["enemies_of"]!.AsArray().Any(c => ((string)c!).EndsWith($"#{owner.Id}")))
                problems.Add($"setup: {owner.Name} has no enemies left after {ticks} ticks, before the case removed them");

            evidence["removed"] = (await owner.Player.RequestAsync("remove enemies", "enemies_removed",
                new JsonObject { ["battle"] = name }, ct)).DeepClone();
            var last = await WaitPair();
            var over = await RunPairUntil(
                p => p.All(v => BattleIn(v) == null || BattleTicks(v) >= BattleTicks(last[0]) + Moment), speed: "Superfast");
            evidence["over"] = Arr(over);
            for (var i = 0; i < 2; i++)
            {
                var shown = (int?)BattleIn(over[i])?["letters_shown"];
                // With one colony it is the client's battle too.
                if (b != null && Peers[i] != owner.Player)
                {
                    if (shown > 0)
                        problems.Add($"The {Peers[i].Role}, who plays the other colony, should not get the victory letter of {owner.Name}: "
                            + Show(over));
                }
                else if (shown != 1)
                    problems.Add($"The {Peers[i].Role} of {owner.Name} should get one victory letter within {Moment} ticks after the last "
                        + $"enemy is gone: {Show(over)}");
            }
            var after = await BattlesAsync();
            evidence["after"] = after;
            var known = before["victories"]!.AsArray().Select(v => (int)v!["id"]!).ToHashSet();
            var victories = after["victories"]!.AsArray().Where(v => !known.Contains((int)v!["id"]!)).ToList();
            if (victories.Count != 1 || (int?)victories[0]!["colony"] != owner.Id
                || !battle.Fighters.Contains((string?)victories[0]!["pawn"]))
                problems.Add($"The battle should be recorded once, for a colonist of {owner.Name}, and is recorded for: "
                    + (victories.Count == 0 ? "nobody"
                        : string.Join(", ", victories.Select(v => $"{v!["pawn"]} of colony {v["colony"]}"))));
            await WaitSameGame();
        }
        // What was found before a later step broke still belongs in the result.
        catch (Exception e) when (e is CaseFailure or TimeoutException or InvalidOperationException)
        {
            problems.Add(e.Message);
        }
        finally
        {
            CheckLogs(problems, EmptyCollectionLog);
        }
    }

    // Won, or its map is gone.
    private static bool Over(JsonObject snapshot) => BattleIn(snapshot) is not { } found || (bool)found["won"]! || (int)found["letters_made"]! > 0;

    private string Show(JsonObject[] pair) => string.Join(", ", pair.Select((v, i) => $"{Peers[i].Role} "
        + (BattleIn(v) is { } found
            ? $"{((bool)found["won"]! ? "won" : "not won")}, victory letters: {found["letters_made"]} made, {found["letters_shown"]} shown to its player"
            : "has no battle map")));

    // CAT09, and the second half of CAT05 and CAT12.
    private async Task<JsonNode> ReformAsync()
    {
        await StartCaseAsync();
        var evidence = new JsonObject();
        await HaveBattleAsync(enemies: false, evidence);
        await NameBattleAsync();
        var (name, owner, fighters) = (battle!.Name, battle.Owner, battle.Fighters);
        // Gone already after a win; CAT07 leaves them when it fails.
        await owner.Player.RequestAsync("remove enemies", "enemies_removed", new JsonObject { ["battle"] = name }, ct);
        var start = await WaitPair();
        await RunPairUntil(p => p.All(v => BattleTicks(v) >= BattleTicks(start[0]) + 60));

        await owner.Player.RequestAsync("press", "pressed",
            new JsonObject { ["world_object"] = name, ["label_key"] = "CommandReformCaravan" }, ct);
        await WaitPair(p => p.All(v => (bool?)BattleIn(v)?["reforming"] == true));
        await owner.Player.RequestAsync("reform after battle", "battle_reformed", new JsonObject { ["battle"] = name }, ct);
        evidence["reformed"] = await BattlesAsync(s => s["caravans"]!.AsArray() is { Count: 1 } caravans
            && (int?)caravans[0]!["colony"] == owner.Id && fighters.All(f => caravans[0]!["pawns"]!.AsArray().Any(p => (string?)p == f)));
        var caravan = $"reformed {parties}";
        await owner.Player.RequestAsync("name world object", "world_object_named",
            new JsonObject { ["name"] = caravan, ["def"] = "Caravan" }, ct);
        var sent = await SendCaravanToTile(owner.Player, caravan);
        await WaitCaravanSentAsync(sent);
        await RunUntilArrivedAsync(sent);
        battle = null;
        evidence["travelled"] = await BattlesAsync(s => s["maps"]!.AsArray().Count == 0);
        await WaitSameGame();
        return evidence;
    }

    // CAT10. It asks both games before anything makes the client load the host's.
    private async Task<JsonNode> EscapeShipAsync()
    {
        await StartCaseAsync();
        var (caravan, _) = await CaravanAsync(a!);
        await host.RequestAsync("place escape ship", "escape_ship_placed",
            new JsonObject { ["name"] = "ship", ["caravan"] = caravan }, ct);
        await BattlesAsync(s => s["ships"]!.AsArray() is { Count: 1 } ships && ships[0]!["colony"] == null);
        await ViewAsync(client, MapB);
        var sent = await SendCaravan(host, caravan, "ship", "VisitEscapeShip");
        await WaitCaravanSentAsync(sent);
        await host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = "Ultrafast" }, ct);
        try
        {
            await EveryGameAsync("does not have the caravan at the escape ship", s => MultiplayerAcceptance.CaravanArrived(s, sent));
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }
        var evidence = new JsonObject();
        await DifferencesAsync(evidence);
        var problems = new List<string>();
        foreach (var (role, game) in evidence["games"]!.AsObject())
        {
            var ship = game!["ships"]!.AsArray().FirstOrDefault();
            if (ship == null || (int)ship["map"]! < 0) problems.Add($"In the {role}'s game the escape ship has no map");
            else if ((int?)ship["colony"] != a!.Id)
                problems.Add($"In the {role}'s game the escape ship belongs to "
                    + ((int?)ship["colony"] is not { } id ? "nobody" : id == b!.Id ? b.Name : $"faction {id}")
                    + $", not to {a.Name}, whose caravan reached it");
        }
        ThrowAny(problems, evidence);
        return evidence;
    }
}
