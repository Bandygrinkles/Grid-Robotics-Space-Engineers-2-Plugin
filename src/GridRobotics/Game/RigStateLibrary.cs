using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GridRobotics.Core;
using RigClip = GridRobotics.Game.GridNpc.RigClip;
using RigRule = GridRobotics.Game.GridNpc.RigRule;

namespace GridRobotics.Game;

/// <summary>
/// The player's saved states: a state whole (its own clip, how fast it plays, its further clips with their conditions)
/// under a name, in %APPDATA%\SpaceEngineers2\GridRobotics\states\&lt;name&gt;.state (JSON). Read and written on the UI
/// thread.
/// </summary>
static class RigStateLibrary
{
    public sealed class Saved
    {
        public string Name = "", From = "", State = ""; public bool Machine;
        public RigClip Clip;                                   // its own clip (null: none, only further clips)
        public float Rate = 1f;
        public List<RigRule> Rules = new();                    // its further clips' conditions, each naming a clip in RuleClips
        public Dictionary<string, RigClip> RuleClips = new();

        public Saved Clone() => new()
        {
            Name = Name, From = From, State = State, Machine = Machine, Clip = Clip?.Clone(), Rate = Rate,
            Rules = (Rules ?? new()).Where(r => r != null).Select(r => r.Clone()).ToList(),
            RuleClips = (RuleClips ?? new()).Where(k => k.Value != null).ToDictionary(k => k.Key, k => k.Value.Clone()),
        };

        public string Line() => $"{(Machine ? "regular grid" : "mech")}  ·  {State.Replace('_', ' ')}  ·  {(Clip != null ? $"{Clip.T.Count} key(s), {Clip.Length:0.0} s" : "no own clip")}{(Rules.Count > 0 ? $"  ·  + {Rules.Count} more" : "")}";
    }

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    static string Dir => Path.Combine(ModLog.DataDir, "states");
    static List<Saved> _all;

    static string FileOf(string name) =>
        Path.Combine(Dir, string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".state");

    internal static List<Saved> All()
    {
        if (_all != null) return _all;
        var list = new List<Saved>();
        try
        {
            if (Directory.Exists(Dir))
                foreach (var f in Directory.GetFiles(Dir, "*.state"))
                {
                    try
                    {
                        var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), Json);
                        if (s == null) continue;
                        if (string.IsNullOrWhiteSpace(s.Name)) s.Name = Path.GetFileNameWithoutExtension(f);
                        s.Rules ??= new(); s.RuleClips ??= new(); s.From ??= ""; s.State ??= "";
                        if (s.Clip != null) { s.Clip.Ch ??= new(); s.Clip.Loose ??= new(); if (s.Clip.T == null || s.Clip.T.Count == 0) s.Clip = null; }
                        if (s.Clip == null && s.Rules.Count == 0) continue;
                        list.Add(s);
                    }
                    catch (Exception e) { ModLog.Error($"saved states: reading {Path.GetFileName(f)}", e); }
                }
        }
        catch (Exception e) { ModLog.Error("saved states: reading the folder", e); }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _all = list;
    }

    /// <summary>A state saved under a name of its own (numbered if the name is taken). The name it has.</summary>
    internal static string Save(string name, Saved state)
    {
        var all = All();
        if (string.IsNullOrWhiteSpace(name)) name = "state";
        string stem = name; int n = 2;
        while (all.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{stem} {n++}";
        var saved = state.Clone(); saved.Name = name;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FileOf(name), JsonSerializer.Serialize(saved, Json));
            ModLog.Write($"saved states: '{name}' saved ({saved.Line()})");
        }
        catch (Exception e) { ModLog.Error($"saved states: saving '{name}'", e); }
        all.Add(saved);
        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return name;
    }

    /// <summary>A saved state renamed (null: done; else why not).</summary>
    internal static string Rename(string name, string to)
    {
        var all = All();
        var s = all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (s == null) return $"'{name}' is no longer among the saved states.";
        if (string.IsNullOrWhiteSpace(to)) return "No name given.";
        if (!to.Equals(name, StringComparison.OrdinalIgnoreCase) && all.Any(x => x.Name.Equals(to, StringComparison.OrdinalIgnoreCase))) return $"A saved state is named '{to}' already.";
        try
        {
            string old = FileOf(name);
            s.Name = to;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FileOf(to), JsonSerializer.Serialize(s, Json));
            if (File.Exists(old) && !string.Equals(old, FileOf(to), StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            ModLog.Write($"saved states: '{name}' renamed '{to}'");
        }
        catch (Exception e) { ModLog.Error($"saved states: renaming '{name}'", e); return "It could not be renamed (see the log)."; }
        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return null;
    }

    internal static void Delete(string name)
    {
        try { var f = FileOf(name); if (File.Exists(f)) File.Delete(f); ModLog.Write($"saved states: '{name}' deleted"); }
        catch (Exception e) { ModLog.Error($"saved states: deleting '{name}'", e); }
        _all?.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
