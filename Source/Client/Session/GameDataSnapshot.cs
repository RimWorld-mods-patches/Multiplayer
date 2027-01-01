using System.Collections.Generic;
using Multiplayer.Common;

namespace Multiplayer.Client;

public record GameDataSnapshot(
    int CachedAtTime,
    byte[] GameData,
    byte[] SessionData,
    Dictionary<int, byte[]> MapData,
    Dictionary<int, List<ScheduledCommand>> MapCmds // All cmds are under -1 (Global), only older saves have them by map. This is mutated by MultiplayerSession.ScheduleCommand
);
