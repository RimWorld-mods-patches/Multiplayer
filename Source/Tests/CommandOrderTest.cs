using Multiplayer.Common;

namespace Tests;

/// <summary>
/// A client that joins without a new join point replays the commands since the last one, and has to run the commands of
/// one tick in the order the server sent them.
/// </summary>
[TestFixture]
public class CommandOrderTest
{
    private const int World = ScheduledCommand.Global;

    // Maps, the world and a map again, so no order by map gives the same result.
    private static readonly int[] SentTo = [1, World, 2, World, 1, 0];

    private MultiplayerServer server = null!;
    private string tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"mp-command-order-{Guid.NewGuid():N}");
        server = MakeServer();
    }

    [TearDown]
    public void TearDown()
    {
        MultiplayerServer.instance = null;

        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, true);
    }

    [Test]
    public void CommandsOfOneTick_ReplayInTheOrderTheyWereSent()
    {
        SendToEach();

        Assert.That(Replayed(server.worldData.mapCmds), Is.EqualTo(Sent()));
    }

    [Test]
    public void CommandsSentWhileAJoinPointIsMade_ReplayInTheOrderTheyWereSent()
    {
        server.commands.Send(CommandType.Sync, 0, 1, [99]);
        Assert.That(server.worldData.TryStartJoinPointCreation(true), Is.True);
        SendToEach();
        server.worldData.EndJoinPointCreation();

        Assert.That(Replayed(server.worldData.mapCmds), Is.EqualTo(Sent()));
    }

    [Test]
    public void CommandsOfAStandaloneSave_ReplayInTheOrderTheyWereSent()
    {
        server.worldData.savedGame = [1];
        foreach (var map in new[] { 0, 1, 2 })
            server.worldData.mapData[map] = [1];
        SendToEach();
        server.persistence!.WriteJoinPoint(server.worldData, server.gameTimer);

        var reloaded = MakeServer();
        reloaded.persistence!.LoadInto(reloaded);

        Assert.That(Replayed(reloaded.worldData.mapCmds), Is.EqualTo(Sent()));
    }

    private MultiplayerServer MakeServer() =>
        MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { gameName = "Test", direct = false, lan = false })
        {
            gameTimer = 100,
            persistence = new StandalonePersistence(tempDir)
        };

    // Two players in turn, all on one tick. The data is the command's place in the order.
    private void SendToEach()
    {
        var players = new[] { "first", "second" }
            .Select((name, i) => new ServerPlayer(i + 1, new RecordingConnection(name))).ToArray();
        for (var i = 0; i < SentTo.Length; i++)
            server.commands.Send(CommandType.Designator, 0, SentTo[i], [(byte)i], sourcePlayer: players[i % 2]);
    }

    private static string[] Sent() => SentTo.Select((map, i) => $"{i} to {map}").ToArray();

    // As the client runs one tick (TickPatch.RunCmds): the world's list first, then those of the maps, the last map first.
    private static string[] Replayed(Dictionary<int, List<byte[]>> lists) =>
        lists.OrderBy(list => list.Key == World ? 0 : 1).ThenByDescending(list => list.Key)
            .SelectMany(list => list.Value)
            .Select(cmd => ScheduledCommand.Deserialize(new ByteReader(cmd)))
            .Select(cmd => $"{cmd.data[0]} to {cmd.mapId}")
            .ToArray();
}
