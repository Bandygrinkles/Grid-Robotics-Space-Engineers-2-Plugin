using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The player's saved grid programs: a program's switches under a name, in
/// %APPDATA%\SpaceEngineers2\GridRobotics\programs\&lt;name&gt;.json. Its places (where it gathers, its drop-off, its
/// patrol's points) are not kept: they are each mech's own. Written on the UI thread; the simulation reads one by name
/// (Find: a custom state running it, GridNpcMachineProg.cs), so its list is changed under a lock, and Rev counts each
/// change.
/// </summary>
static class ProgLibrary
{
    public sealed class Saved
    {
        public string Name = "";
        public bool Weapons = true, Tools = true, Melee = true, Flight = true, Attack, Defend = true, Repair, Gather, Patrol;
        public Dictionary<string, GridCondition> Conds = new();   // Its jobs' conditions (GridNpcConditions.cs)

        public Saved Clone() => new()
        { Name = Name, Weapons = Weapons, Tools = Tools, Melee = Melee, Flight = Flight, Attack = Attack, Defend = Defend, Repair = Repair, Gather = Gather, Patrol = Patrol, Conds = GridNpc.CondsCopy(Conds) };

        /// <summary>As a program (its switches; no places).</summary>
        public MechProgram ToProgram() => new()
        { Weapons = Weapons, Tools = Tools, Melee = Melee, Flight = Flight, Attack = Attack, Defend = Defend, Repair = Repair, Gather = Gather, Patrol = Patrol, Conds = GridNpc.CondsCopy(Conds) };

        public bool Get(string id) => id switch
        {
            "weapons" => Weapons, "tools" => Tools, "melee" => Melee, "flight" => Flight, "attack" => Attack, "defend" => Defend,
            "repair" => Repair, "gather" => Gather, "patrol" => Patrol, _ => false,
        };

        public void Set(string id, bool on)
        {
            switch (id)
            {
                case "weapons": Weapons = on; break; case "tools": Tools = on; break; case "melee": Melee = on; break; case "flight": Flight = on; break; case "attack": Attack = on; break;
                case "defend": Defend = on; break; case "repair": Repair = on; break; case "gather": Gather = on; break; case "patrol": Patrol = on; break;
            }
        }

        public static Saved Of(string name, MechProgram p) => new()
        { Name = name, Weapons = p.Weapons, Tools = p.Tools, Melee = p.Melee, Flight = p.Flight, Attack = p.Attack, Defend = p.Defend, Repair = p.Repair, Gather = p.Gather, Patrol = p.Patrol, Conds = GridNpc.CondsCopy(p.Conds) };

        public (string Id, bool On)[] Switches => new[]
        { ("weapons", Weapons), ("tools", Tools), ("melee", Melee), ("flight", Flight), ("attack", Attack), ("defend", Defend), ("repair", Repair), ("gather", Gather), ("patrol", Patrol) };

        public string Line()
        {
            var on = new List<string>();
            if (Attack) on.Add("attack"); if (Defend) on.Add("defend"); if (Repair) on.Add("repair"); if (Gather) on.Add("gather"); if (Patrol) on.Add("patrol");
            var off = new List<string>();
            if (!Weapons) off.Add("no weapons"); if (!Tools) off.Add("no tools"); if (!Melee) off.Add("no melee"); if (!Flight) off.Add("no flight");
            int conds = Conds?.Count(kv => kv.Value != null && kv.Value.IsSet()) ?? 0;
            return (on.Count == 0 ? "no jobs" : string.Join(", ", on)) + (off.Count > 0 ? "; " + string.Join(", ", off) : "") + (conds > 0 ? $"; {conds} condition(s)" : "");
        }
    }

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    static string Dir => Path.Combine(ModLog.DataDir, "programs");
    static List<Saved> _all;
    static readonly object Gate = new();
    static int _rev;
    /// <summary>Counts up with every change to the saved programs (the simulation's copies are read again).</summary>
    internal static int Rev => System.Threading.Volatile.Read(ref _rev);
    static void Changed() => System.Threading.Interlocked.Increment(ref _rev);

    static string FileOf(string name) =>
        Path.Combine(Dir, string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".json");

    internal static List<Saved> All()
    {
        lock (Gate) return Load();
    }

    /// <summary>Any thread: the saved programs' names, as they are now (a copy: All's list is changed on the UI thread).</summary>
    internal static string[] Names()
    {
        lock (Gate) return Load().Select(s => s.Name).ToArray();
    }

    static List<Saved> Load()
    {
        if (_all != null) return _all;
        var list = new List<Saved>();
        try
        {
            if (Directory.Exists(Dir))
                foreach (var f in Directory.GetFiles(Dir, "*.json"))
                {
                    try
                    {
                        var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), Json);
                        if (s == null) continue;
                        if (string.IsNullOrWhiteSpace(s.Name)) s.Name = Path.GetFileNameWithoutExtension(f);
                        s.Conds ??= new();
                        list.Add(s);
                    }
                    catch (Exception e) { ModLog.Error($"saved programs: reading {Path.GetFileName(f)}", e); }
                }
        }
        catch (Exception e) { ModLog.Error("saved programs: reading the folder", e); }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _all = list;
    }

    static void Write(Saved s)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FileOf(s.Name), JsonSerializer.Serialize(s, Json));
    }

    /// <summary>A program saved under a name (asNew: one of that name already there is kept, this one numbered). The name it has.</summary>
    internal static string Save(string name, MechProgram p, bool asNew)
    {
        var all = All();
        if (string.IsNullOrWhiteSpace(name)) name = "Program";
        if (asNew)
        {
            string stem = name; int n = 2;
            while (all.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{stem} {n++}";
        }
        var saved = Saved.Of(name, p);
        try { Write(saved); ModLog.Write($"saved programs: '{name}' saved ({saved.Line()})"); }
        catch (Exception e) { ModLog.Error($"saved programs: saving '{name}'", e); }
        lock (Gate)
        {
            string n0 = name;
            all.RemoveAll(s => s.Name.Equals(n0, StringComparison.OrdinalIgnoreCase));
            all.Add(saved);
            all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Changed();
        }
        return name;
    }

    /// <summary>A saved program renamed (null: done; else why not).</summary>
    internal static string Rename(string name, string to)
    {
        var all = All();
        var s = all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (s == null) return $"'{name}' is no longer among the saved programs.";
        if (string.IsNullOrWhiteSpace(to)) return "No name given.";
        if (!to.Equals(name, StringComparison.OrdinalIgnoreCase) && all.Any(x => x.Name.Equals(to, StringComparison.OrdinalIgnoreCase))) return $"A saved program is named '{to}' already.";
        try
        {
            string old = FileOf(name);
            lock (Gate) { s.Name = to; Changed(); }
            Write(s);
            if (File.Exists(old) && !string.Equals(old, FileOf(to), StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            ModLog.Write($"saved programs: '{name}' renamed '{to}'");
        }
        catch (Exception e) { ModLog.Error($"saved programs: renaming '{name}'", e); return "It could not be renamed (see the log)."; }
        lock (Gate) all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        // (the custom states that run it run it under its new name: GridNpcCustom.cs)
        string from = name, now = to;
        RoboBrain.ServerQueue.Enqueue(_ => { try { GridNpc.ProgRenamedInStates(from, now); } catch (Exception e) { ModLog.Error("saved programs: renaming in the custom states", e); } });
        return null;
    }

    internal static void Delete(string name)
    {
        try { var f = FileOf(name); if (File.Exists(f)) File.Delete(f); ModLog.Write($"saved programs: '{name}' deleted"); }
        catch (Exception e) { ModLog.Error($"saved programs: deleting '{name}'", e); }
        lock (Gate) { _all?.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); Changed(); }
    }

    /// <summary>Is there a saved program of that name (UI thread)?</summary>
    internal static bool Exists(string name) => !string.IsNullOrWhiteSpace(name) && All().Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Any thread: a copy of the saved program of that name (null: none).</summary>
    internal static Saved Find(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (Gate) return Load().FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Clone();
    }

    /// <summary>A job's condition of a saved program set (null: none). False: no such program.</summary>
    internal static bool SetCond(string name, string job, GridCondition cond)
    {
        Saved s; var c = GridNpc.CondClean(cond);
        lock (Gate)
        {
            s = Load().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); if (s == null) return false;
            var conds = new Dictionary<string, GridCondition>(s.Conds ?? new());
            if (c == null) conds.Remove(job); else conds[job] = c;
            s.Conds = conds; Changed();
        }
        try { Write(s); ModLog.Write($"saved programs: '{s.Name}': {job} {(c == null ? "has no condition" : "runs while " + GridNpc.CondSaid(c))}"); }
        catch (Exception e) { ModLog.Error($"saved programs: saving '{name}'", e); }
        return true;
    }

    /// <summary>One switch of a saved program set (Grid Programming, the program picked on its own). False: no such program.</summary>
    internal static bool SetSwitch(string name, string id, bool on)
    {
        Saved s;
        lock (Gate) { s = Load().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); if (s == null) return false; s.Set(id, on); Changed(); }
        try { Write(s); ModLog.Write($"saved programs: '{s.Name}': {id} {(on ? "on" : "off")} ({s.Line()})"); }
        catch (Exception e) { ModLog.Error($"saved programs: saving '{name}'", e); }
        return true;
    }
}
