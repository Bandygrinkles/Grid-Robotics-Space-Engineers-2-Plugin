using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GridRobotics.Core;
using RigClip = GridRobotics.Game.GridNpc.RigClip;

namespace GridRobotics.Game;

/// <summary>
/// Saved clips: clips kept by name on their own, apart from any mech's rig and any world, in
/// %APPDATA%\SpaceEngineers2\GridRobotics\clips\&lt;name&gt;.clip (JSON). The rig editor saves the clip being edited there
/// and puts a saved one on any mech, robot or regular grid, whole or one limb of it (RigView: its parts are matched by
/// what they are, "left arm 1/left arm 2", not by which mech they were made on). Read and written on the UI thread (small
/// files, nothing of the game's).
/// </summary>
static class RigClipLibrary
{
    public sealed class Saved
    {
        public string Name = "", From = "", State = ""; public bool Machine;   // its name; the mech it was made on, the state (a regular grid's: the clip's own name) it was made for
        public RigClip Clip = new();
    }

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    static string Dir => Path.Combine(ModLog.DataDir, "clips");
    static List<Saved> _all;

    static string FileOf(string name) =>
        Path.Combine(Dir, string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".clip");

    /// <summary>The saved clips, by name (read from the folder the first time, and again when asked).</summary>
    internal static List<Saved> All(bool reload = false)
    {
        if (_all != null && !reload) return _all;
        var list = new List<Saved>();
        try
        {
            if (Directory.Exists(Dir))
                foreach (var f in Directory.GetFiles(Dir, "*.clip"))
                {
                    try
                    {
                        var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), Json);
                        if (s?.Clip?.T == null || s.Clip.T.Count == 0) continue;
                        if (string.IsNullOrWhiteSpace(s.Name)) s.Name = Path.GetFileNameWithoutExtension(f);
                        s.Clip.Ch ??= new(); s.Clip.Loose ??= new(); s.From ??= ""; s.State ??= "";
                        list.Add(s);
                    }
                    catch (Exception e) { ModLog.Error($"saved clips: reading {Path.GetFileName(f)}", e); }
                }
        }
        catch (Exception e) { ModLog.Error("saved clips: reading the folder", e); }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _all = list;
    }

    /// <summary>A clip saved under a name (one of that name already there: replaced; asNew: kept, this one numbered). The name it has.</summary>
    internal static string Save(string name, RigClip clip, string from, string state, bool machine, bool asNew)
    {
        var all = All();
        if (string.IsNullOrWhiteSpace(name)) name = "clip";
        if (asNew)
        {
            string stem = name; int n = 2;
            while (all.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{stem} {n++}";
        }
        var saved = new Saved { Name = name, From = from ?? "", State = state ?? "", Machine = machine, Clip = clip };
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FileOf(name), JsonSerializer.Serialize(saved, Json));
            ModLog.Write($"saved clips: '{name}' saved ({clip.T.Count} key(s), {clip.Ch.Count} part(s), {clip.Length:0.##} s; from '{from}', {state})");
        }
        catch (Exception e) { ModLog.Error($"saved clips: saving '{name}'", e); }
        all.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        all.Add(saved);
        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return name;
    }

    /// <summary>A saved clip renamed (null: done; else why not).</summary>
    internal static string Rename(string name, string to)
    {
        var all = All();
        var s = all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (s == null) return $"'{name}' is no longer among the saved clips.";
        if (string.IsNullOrWhiteSpace(to)) return "No name given.";
        if (!to.Equals(name, StringComparison.OrdinalIgnoreCase) && all.Any(x => x.Name.Equals(to, StringComparison.OrdinalIgnoreCase))) return $"A saved clip is named '{to}' already.";
        try
        {
            string old = FileOf(name);
            s.Name = to;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FileOf(to), JsonSerializer.Serialize(s, Json));
            if (File.Exists(old) && !string.Equals(old, FileOf(to), StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            ModLog.Write($"saved clips: '{name}' renamed '{to}'");
        }
        catch (Exception e) { ModLog.Error($"saved clips: renaming '{name}'", e); return "It could not be renamed (see the log)."; }
        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return null;
    }

    internal static void Delete(string name)
    {
        try { var f = FileOf(name); if (File.Exists(f)) File.Delete(f); ModLog.Write($"saved clips: '{name}' deleted"); }
        catch (Exception e) { ModLog.Error($"saved clips: deleting '{name}'", e); }
        _all?.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
