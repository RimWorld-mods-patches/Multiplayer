using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

/// Packets without a handler: a client that joins again drops the ones the server sent before it read the request.
[NonParallelizable]
public class DroppedPacketTest
{
    private readonly List<string> warnings = [];
    private readonly List<string> errors = [];
    private Action<string>? prevWarning;
    private Action<string>? prevError;

    [SetUp]
    public void SetUp()
    {
        warnings.Clear();
        errors.Clear();
        (prevWarning, prevError) = (ServerLog.warning, ServerLog.error);
        ServerLog.warning = warnings.Add;
        ServerLog.error = errors.Add;

        SetClientState(ConnectionStateEnum.ClientPlaying, typeof(PlayingState));
        SetClientState(ConnectionStateEnum.ClientLoading, typeof(LoadingState));
        // Registers the server's states
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MultiplayerServer).TypeHandle);
    }

    [TearDown]
    public void TearDown()
    {
        (ServerLog.warning, ServerLog.error) = (prevWarning, prevError);
        MpConnectionState.ClearImplementation(ConnectionStateEnum.ClientPlaying);
        MpConnectionState.ClearImplementation(ConnectionStateEnum.ClientLoading);
    }

    [Test]
    public void ReliablePacketDuringRejoinIsDroppedWithWarning()
    {
        var conn = Rejoining(new TestConnection(ConnectionStateEnum.ClientPlaying));

        conn.Receive(Packet(Packets.Server_PlayerList));

        Assert.That(warnings, Is.EqualTo(new[] { "No handler for packet Server_PlayerList in state ClientLoading" }));
        Assert.That(errors, Is.Empty);

        conn.Receive(Packet(Packets.Server_WorldData, 1, 2, 3));
        Assert.That(conn.WorldData, Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    [TestCase(ConnectionStateEnum.ClientLoading)]
    [TestCase(ConnectionStateEnum.ClientPlaying)]
    [TestCase(ConnectionStateEnum.ServerPlaying)]
    public void UnreliablePacketIsDroppedWithWarningInAnyState(ConnectionStateEnum state)
    {
        var conn = new TestConnection(state);

        conn.Receive(Packet(Packets.Server_Cursor), reliable: false);

        Assert.That(warnings, Is.EqualTo(new[] { $"No handler for packet Server_Cursor in state {state}" }));
        Assert.That(errors, Is.Empty);
    }

    [TestCase(ConnectionStateEnum.ClientLoading)]
    [TestCase(ConnectionStateEnum.ClientPlaying)]
    [TestCase(ConnectionStateEnum.ServerPlaying)]
    public void ReliablePacketOutsideRejoinThrows(ConnectionStateEnum state)
    {
        var conn = new TestConnection(state);

        var e = Assert.Throws<PacketReadException>(() => conn.Receive(Packet(Packets.Server_PlayerList)));

        Assert.That(e!.Message, Is.EqualTo($"No handler for packet Server_PlayerList in state {state}"));
        Assert.That(warnings, Is.Empty);
    }

    [Test]
    public void FragmentedPacketDroppedDuringRejoinIsLoggedOnce()
    {
        var conn = Rejoining(new TestConnection(ConnectionStateEnum.ClientPlaying));
        var server = new TestConnection(ConnectionStateEnum.ServerPlaying);

        foreach (var part in server.Fragments(Packets.Server_SyncInfo, new byte[5000]))
            conn.Receive(part);

        Assert.That(warnings, Is.EqualTo(new[] { "No handler for packet Server_SyncInfo in state ClientLoading" }));
        Assert.That(errors, Is.Empty);
        AssertWorldDataArrives(server, conn);
    }

    [Test]
    public void WorldDataArrivesWhenRejoinStartsInTheMiddleOfAFragmentedPacket()
    {
        var conn = new TestConnection(ConnectionStateEnum.ClientPlaying);
        var server = new TestConnection(ConnectionStateEnum.ServerPlaying);
        var parts = server.Fragments(Packets.Server_SyncInfo, new byte[5000]);

        foreach (var part in parts.Take(2))
            conn.Receive(part);
        Rejoining(conn);
        foreach (var part in parts.Skip(2))
            conn.Receive(part);

        AssertWorldDataArrives(server, conn);
        Assert.That(errors, Is.Empty);
    }

    private static void AssertWorldDataArrives(TestConnection server, TestConnection client)
    {
        var world = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        foreach (var part in server.Fragments(Packets.Server_WorldData, world))
            client.Receive(part);
        Assert.That(client.WorldData, Is.EqualTo(world));
    }

    /// What Rejoiner.DoRejoin does to the connection.
    private static TestConnection Rejoining(TestConnection conn)
    {
        conn.ChangeState(ConnectionStateEnum.ClientLoading);
        conn.Lenient = true;
        return conn;
    }

    private static void SetClientState(ConnectionStateEnum state, Type type)
    {
        MpConnectionState.ClearImplementation(state);
        MpConnectionState.SetImplementation(state, type);
    }

    private static byte[] Packet(Packets id, params byte[] data) => [(byte)id, .. data];

    private class TestConnection : ConnectionBase
    {
        private readonly List<byte[]> sent = [];
        public byte[]? WorldData;

        public TestConnection(ConnectionStateEnum state) => ChangeState(state);

        public override int Latency { get => 0; set { } }

        public void Receive(byte[] raw, bool reliable = true) => HandleReceiveRaw(new ByteReader(raw), reliable);

        /// The raw messages in which the other side gets the packet
        public List<byte[]> Fragments(Packets id, byte[] data)
        {
            sent.Clear();
            SendFragmented(id, data);
            Assert.That(sent, Has.Count.GreaterThan(3));
            return [.. sent];
        }

        protected override void SendRaw(byte[] raw, bool reliable = true) => sent.Add(raw);
        protected override void OnClose(ServerDisconnectPacket? goodbye) { }
    }

    public class PlayingState(ConnectionBase connection) : MpConnectionState(connection)
    {
        [PacketHandler(Packets.Server_SyncInfo, allowFragmented: true)]
        public void HandleSyncInfo(ByteReader data) => data.Seek(data.Length);
    }

    public class LoadingState(ConnectionBase connection) : MpConnectionState(connection)
    {
        [PacketHandler(Packets.Server_WorldData, allowFragmented: true)]
        public void HandleWorldData(ByteReader data) =>
            ((TestConnection)connection).WorldData = data.ReadRaw(data.Left);
    }
}
