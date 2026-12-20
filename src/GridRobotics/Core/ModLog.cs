using System;
using System.Collections.Generic;
using System.IO;

namespace GridRobotics.Core;

/// <summary>The plugin's own folder, %APPDATA%\SpaceEngineers2\GridRobotics (as Keen's plugins keep theirs): its log
/// (gridrobotics.log), tuning.ini and the grid NPC designs (npcs).</summary>
public static class ModLog
{
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "GridRobotics");
    static readonly object Gate = new();
    static string _path;
    static bool _fileFailTold;

    public static void Init()
    {
        Directory.CreateDirectory(DataDir);
        _path = Path.Combine(DataDir, "gridrobotics.log");
        try { if (File.Exists(_path) && new FileInfo(_path).Length > 2_000_000) File.Delete(_path); } catch { }
        Always($"---- Grid Robotics {typeof(ModLog).Assembly.GetName().Version} starting " + DateTime.Now.ToString("u"));
    }

    /// <summary>Debug mode (features.ini debug_log, on unless switched off): what the plugin does is written. Off: only
    /// its errors (Error) and Always lines.</summary>
    public static volatile bool Debug = true;

    public static void Write(string line)
    {
        if (Debug) Always(line);
    }

    /// <summary>A line written whether debug mode is on or not.</summary>
    public static void Always(string line)
    {
        lock (Gate)
        {
            try { File.AppendAllText(_path ?? Path.Combine(DataDir, "gridrobotics.log"), $"[{DateTime.Now:HH:mm:ss.fff}] {line}{Environment.NewLine}"); }
            catch (Exception e)
            {
                // (once: why the file can't be written, in the game's own log; a session's lines reached only the game's
                // log, the file untouched, no reason known)
                if (!_fileFailTold)
                {
                    _fileFailTold = true;
                    try { Keen.VRage.Library.Diagnostics.Log.Default?.WriteLine($"[Grid Robotics] gridrobotics.log couldn't be written ({_path ?? DataDir}): {e.GetType().Name}: {e.Message}"); } catch { }
                }
            }
        }
        try { Keen.VRage.Library.Diagnostics.Log.Default?.WriteLine("[GridRobotics] " + line); } catch { }
    }

    static readonly Dictionary<string, (long Until, int Skipped)> Repeats = new();

    /// <summary>An error, with its stack. The same one again (the same part, kind and message) within 10 s is only counted,
    /// the count written with the next one written: an error every frame would otherwise cost a frame each (writing a
    /// stack with its source lines is slow), stuttering the game.</summary>
    public static void Error(string what, Exception e)
    {
        string key = $"{what}|{e.GetType().FullName}|{e.Message}";
        long now = Environment.TickCount64;
        int skipped;
        lock (Gate)
        {
            if (Repeats.TryGetValue(key, out var r) && now < r.Until) { Repeats[key] = (r.Until, r.Skipped + 1); return; }
            skipped = r.Skipped;
            Repeats[key] = (now + 10_000, 0);
        }
        Always($"ERROR {what}: {e}" + (skipped > 0 ? $"{Environment.NewLine}   (the same error {skipped} more time(s) before this, not written)" : ""));
    }
}
