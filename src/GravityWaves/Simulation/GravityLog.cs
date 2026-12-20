// Gravity Waves: the mod's lines in the game's log, each starting "[GridRobotics.Gravity]" (%APPDATA%\SpaceEngineers2\Temp\Logs).
using System;
using System.Collections.Concurrent;
using Keen.VRage.Library.Diagnostics;

namespace GridRobotics.Gravity;

/// <summary>The mod's lines in the game's log ("[GridRobotics.Gravity] ..."); some are said only once a game.</summary>
public static class GravityLog
{
    private static readonly ConcurrentDictionary<string, byte> Said = new();

    /// <summary>A line in the game's log.</summary>
    public static void Say(string text) => Log.Default?.WriteLine("[GridRobotics.Gravity] " + text);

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
