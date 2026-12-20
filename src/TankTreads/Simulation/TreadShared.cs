// Tank Treads: the mod's log lines ("[GridRobotics.Treads]" in the game's log, %APPDATA%\SpaceEngineers2\Temp\Logs), its clock, and
// which scene is a player's (in single player and for a host both scenes run in one game process).
using System;
using System.Collections.Concurrent;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Diagnostics;

namespace GridRobotics.Treads;

/// <summary>The mod's log, clock and the player's scene.</summary>
public static class TreadShared
{
    private static readonly ConcurrentDictionary<string, byte> Said = new();

    /// <summary>A player's session (set by the client side's jobs; none on a dedicated server).</summary>
    public static Session ClientSession;

    /// <summary>Milliseconds since the PC started.</summary>
    public static long Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Is this entity in a player's scene (not the server's)?</summary>
    public static bool IsClient(Entity entity)
    {
        Session client = ClientSession;
        return client != null && entity.GetSession() == client;
    }

    /// <summary>A line in the game's log.</summary>
    public static void Say(string text) => Log.Default?.WriteLine("[GridRobotics.Treads] " + text);

    /// <summary>A line said only the first time for its key.</summary>
    public static void Once(string key, string text)
    {
        if (Said.TryAdd(key, 0))
            Say(text);
    }

    /// <summary>A job's error, said once for where it was (with the top of its stack); the game carries on.</summary>
    public static void Failed(string where, Exception e)
    {
        string at = e.StackTrace ?? "";
        int cut = at.IndexOf((char)10);
        Once("failed:" + where, $"{where} failed: {e.GetType().Name}: {e.Message} at {(cut > 0 ? at[..cut] : at).Trim()}");
    }
}
