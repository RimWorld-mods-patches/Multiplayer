using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

/// After a desync the server passes on the traces of the game that the desynced one was compared with.
[TestFixture]
public class DesyncTracesTest
{
    private MultiplayerServer server = null!;

    [SetUp]
    public void SetUp() =>
        server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { gameName = "Test", direct = false, lan = false })
        {
            hostUsername = "host"
        };

    [TearDown]
    public void TearDown() => MultiplayerServer.instance = null;

    [Test]
    public void WithoutArbiterTheHostIsAsked()
    {
        var (host, client) = (AddPlayer("host"), AddPlayer("client"));

        server.playerManager.OnDesync(client.Player, 30, 5);

        Assert.That(host.TracePackets, Is.EqualTo(1));
        Assert.That(client.TracePackets, Is.EqualTo(0));
    }

    [Test]
    public void WithArbiterTheArbiterIsAskedEvenForTheHost()
    {
        var (host, arbiter) = (AddPlayer("host"), AddPlayer("arbiter", PlayerType.Arbiter));

        server.playerManager.OnDesync(host.Player, 30, 5);

        Assert.That(arbiter.TracePackets, Is.EqualTo(1));
        Assert.That(host.TracePackets, Is.EqualTo(0));
    }

    [Test]
    public void ArbiterThatStillLoadsIsNotAsked()
    {
        var (host, arbiter) = (AddPlayer("host"), AddPlayer("arbiter", PlayerType.Arbiter));
        arbiter.Player.status = PlayerStatus.Simulating;

        server.playerManager.OnDesync(host.Player, 30, 5);

        Assert.That(host.TracePackets, Is.EqualTo(1));
        Assert.That(arbiter.TracePackets, Is.EqualTo(0));
    }

    [Test]
    public void OnlyTheTracesOfTheAskedGameArePassedOn()
    {
        var (host, arbiter, client) = (AddPlayer("host"), AddPlayer("arbiter", PlayerType.Arbiter), AddPlayer("client"));
        var traces = new ClientTracesPacket { playerId = client.Player.id, rawTraces = [1, 2, 3] };

        ((ServerPlayingState)host.StateObj!).HandleTraces(traces);
        Assert.That(client.TracePackets, Is.EqualTo(0));

        ((ServerPlayingState)arbiter.StateObj!).HandleTraces(traces);
        Assert.That(client.TracePackets, Is.EqualTo(1));
    }

    private TestConnection AddPlayer(string username, PlayerType type = PlayerType.Normal)
    {
        var conn = new TestConnection(username);
        conn.Player = new ServerPlayer(server.playerManager.Players.Count + 1, conn) { type = type, status = PlayerStatus.Playing };
        conn.serverPlayer = conn.Player;
        conn.ChangeState(ConnectionStateEnum.ServerPlaying);
        server.playerManager.Players.Add(conn.Player);
        return conn;
    }

    private class TestConnection : ConnectionBase
    {
        public ServerPlayer Player = null!;
        public int TracePackets;

        public TestConnection(string username) => this.username = username;

        public override int Latency { get => 0; set { } }

        protected override void SendRaw(byte[] raw, bool reliable)
        {
            if ((raw[0] & 0x3F) == (byte)Packets.Server_Traces) TracePackets++;
        }

        protected override void OnClose(ServerDisconnectPacket? goodbye) { }
    }
}
