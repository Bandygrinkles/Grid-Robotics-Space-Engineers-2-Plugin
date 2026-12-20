using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace GridRobotics.Core;

/// <summary>
/// Optional look-and-feel numbers in %APPDATA%\SpaceEngineers2\GridRobotics\tuning.ini (key=value). Every value has a default,
/// so the file never has to exist; it lets a tester adjust brightness or the HUD without a new build.
/// </summary>
public static class Tuning
{
    static readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);

    public static void Load()
    {
        try
        {
            var path = Path.Combine(ModLog.DataDir, "tuning.ini");
            if (!File.Exists(path)) return;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                var eq = line.IndexOf('=');
                if (eq > 0) Values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            ModLog.Write($"tuning.ini: {Values.Count} values");
        }
        catch (Exception e) { ModLog.Error("tuning.ini", e); }
    }

    public static float F(string key, float def) =>
        Values.TryGetValue(key, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : def;

    public static string S(string key, string def) => Values.TryGetValue(key, out var v) ? v : def;
    public static bool B(string key, bool def) => Values.TryGetValue(key, out var v) ? v.Trim() is "1" or "true" or "on" or "yes" : def;
}
