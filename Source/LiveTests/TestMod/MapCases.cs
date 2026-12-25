using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Common;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

public static partial class Actions
{
    [DebugAction(Category, "Live: resume first map", allowedGameStates = AllowedGameStates.Playing)]
    public static void ResumeFirstMap()
    {
        MP.Client.SendCommand(CommandType.MapTimeSpeed, Fixture.mapId, (byte)TimeSpeed.Normal);
        Emit("map_speed_requested", new { id = Fixture.mapId });
    }
}
