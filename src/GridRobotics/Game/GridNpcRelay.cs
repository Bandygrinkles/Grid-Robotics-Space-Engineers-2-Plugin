using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Detectors;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Multiplayer.SecureIds;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>What the Mecha Relay's panel in a control panel shows for the block picked there (the server's answer).</summary>
internal sealed class RelayView
{
    public EntityId Id; public bool Relay;                     // the block asked about; whether it is a Mecha Relay
    public string Name = "", Program = "", State = "";         // its name, and what it gives its grid (from its name)
    public bool Working, Detects;
    public string Grid = "", Kind = "", Now = "";              // its grid (its mech's or regular grid's name), what that is, what it does now
    public string[] Own = Array.Empty<string>();               // its grid's own custom states
    public (string State, string From, string Label)[] Others = Array.Empty<(string, string, string)>();   // other grids' (copied over when picked)
    public string[] Programs = Array.Empty<string>();          // the saved programs
}

internal static class RelayLink
{
    internal static volatile RelayView View;   // the latest answer (GridNpc.RelayAsk)
}

/// <summary>
/// The Mecha Relay: the game's Sensor with ids of its own (tools/mecharelay/make_mecha_relay.py). Its control panel has a
/// program and a state picked (RigRelayUi.cs), kept in its name ("[program: X] [state: Y]", so they go with the world,
/// blueprints and copies). While it detects something (its own area and filters) its grid runs that saved program and
/// plays that custom state, whatever the state's own conditions say: a mech's or robot's body (its program's switches,
/// GridNpcCustom.cs CustomTick) or a regular grid (taken by itself as a machine: RigMachines.cs, GridNpcMachineProg.cs).
/// A custom state of another grid picked is copied onto this one (off, so only the relay plays it), its clip fitted to
/// this grid's parts by their names. The player's mechs still act on their own only with a working Mecha Brain.
/// </summary>
public static partial class GridNpc
{
    /// <summary>The Mecha Relay's block (its powerable block definition).</summary>
    internal static readonly Guid RelayBlock = new("0f3bcde1-32fb-964a-8fcf-f27300e0247b");
    /// <summary>Its compositions (a control panel's list says which a block is).</summary>
    internal static readonly Guid RelayServerComp = new("4f041ab8-18c3-caa8-5383-96c83c29e9d8"), RelayClientComp = new("303a88ce-b019-db21-f819-bcc3d33cb5ed");

    static bool IsRelay(Entity blk) => blk?.TryGet<CubeBlockComponent>()?.Definition?.Guid == RelayBlock;

    sealed partial class Body
    {
        public string RelayProg, RelayState, RelayFrom;   // a Mecha Relay on it detecting: its saved program and custom state (null: none), its name
        public string RelayMissing;                       // (a relay's state or program it hasn't: said once)
    }

    static readonly Regex RelayProgTag = new(@"\[\s*program\s*:\s*([^\]]*)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex RelayStateTag = new(@"\[\s*state\s*:\s*([^\]]*)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly List<Entity> RelayBlocks = new();
    static readonly Dictionary<Entity, string> RelayTold = new();   // each relay: what it was last said to do (logged when that changes)
    static readonly Dictionary<Entity, double> RelayNoTake = new(); // grids with a relay that couldn't be taken as a regular grid: when (tried again 30 s on)
    static double _relayScanAt = -100, _relayTickAt = -100, _relayTakeAt = -100;
    static bool _relayErr, _relayIdsTold, _relayLookupTold;

    /// <summary>The program and state a relay's name gives ("" none).</summary>
    internal static (string Program, string State) RelayTags(string name)
    {
        name ??= "";
        var p = RelayProgTag.Match(name);
        var s = RelayStateTag.Match(name);
        return (p.Success ? p.Groups[1].Value.Trim() : "", s.Success ? s.Groups[1].Value.Trim() : "");
    }

    /// <summary>A relay's name with this program and state ("" none) in place of the ones it had.</summary>
    static string RelayNamed(string name, string program, string state)
    {
        string bare = RelayStateTag.Replace(RelayProgTag.Replace(name ?? "", ""), "").Trim();
        while (bare.Contains("  ", StringComparison.Ordinal)) bare = bare.Replace("  ", " ", StringComparison.Ordinal);
        if (bare.Length == 0) bare = "Mecha Relay";
        if (!string.IsNullOrEmpty(program)) bare += $" [program: {program}]";
        if (!string.IsNullOrEmpty(state)) bare += $" [state: {state}]";
        return bare;
    }

    /// <summary>A grid the mech side has (named "NPC: ...", or a powered-down body, a wreck, GK's copy): never taken as a
    /// regular grid for a relay, as MachineAutoTake skips them.</summary>
    static bool RelayMechSide(Entity grid)
    {
        string name = "";
        try { name = grid.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName.ToString()?.Trim() ?? ""; } catch { }
        return name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || AutoTakeSkip.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase));
    }

    static Body RelayBodyOf(Entity grid) =>
        grid == null || !BodyGrids.Contains(grid) ? null : Bodies.FirstOrDefault(x => !x.Released && x.Grids != null && Array.IndexOf(x.Grids, grid) >= 0);

    static Machine RelayMachineOf(Entity grid) => grid == null ? null : Machines.FirstOrDefault(x => x.Grids != null && Array.IndexOf(x.Grids, grid) >= 0);

    /// <summary>A relay's regular grid taken as a machine (a second apart at most, each grid that can't be taken once).</summary>
    static Machine RelayTake(Session server, Entity grid, double now, bool asked = false)
    {
        if (grid == null || (RelayNoTake.TryGetValue(grid, out double failed) && now - failed < 30.0) || BodyGrids.Contains(grid) || GkGrids.Contains(grid) || RelayMechSide(grid)) return null;
        if (!asked && now - _relayTakeAt < 1.0) return null;
        _relayTakeAt = now;
        var m = MachineFor(server, grid, false, out string why);
        if (m != null) ModLog.Write($"machines: '{m.Name}' has a Mecha Relay: taken as a regular grid by itself (no editor needed), so its program and state can run on it");
        else
        {
            bool said = RelayNoTake.ContainsKey(grid);
            RelayNoTake[grid] = now;
            if (!said) ModLog.Write($"mecha relay: its grid can't run a program or play a state ({why}); tried again every 30 s");
        }
        return m;
    }

    /// <summary>
    /// Four times a second (simulation thread): each Mecha Relay that works and detects something, with a program or state
    /// picked, gives them to its grid's body or regular grid; the rest have none from a relay. The first relay of a grid
    /// that detects wins. The relays are looked for every two seconds.
    /// </summary>
    static void RelayTick(Session server)
    {
        double now = ServerClock.Elapsed.TotalSeconds;
        if (now - _relayTickAt < 0.25) return;
        _relayTickAt = now;
        if (now - _relayScanAt > 2.0)
        {
            _relayScanAt = now;
            RelayBlocks.Clear();
            foreach (var e in server.GetEntitiesOfType<SensorComponent>()) if (Live(e) && IsRelay(e)) RelayBlocks.Add(e);
            foreach (var gone in RelayTold.Keys.Where(k => !Live(k)).ToList()) RelayTold.Remove(gone);
            foreach (var gone in RelayNoTake.Keys.Where(g => !Live(g)).ToList()) RelayNoTake.Remove(gone);
        }
        var toBodies = new Dictionary<Body, (string P, string S, string From)>();
        var toMachines = new Dictionary<Machine, (string P, string S, string From)>();
        foreach (var blk in RelayBlocks)
        {
            string name = "";
            try
            {
                if (!Live(blk)) continue;
                var fb = Find<FunctionalBlockComponent>(blk);
                var sc = Find<SensorComponent>(blk);
                if (fb == null || sc == null) continue;
                name = fb.DisplayName.RawText ?? "";
                var (prog, state) = RelayTags(name);
                string told = "";
                if ((prog.Length > 0 || state.Length > 0) && fb.Working && sc.IsEntityDetected)
                {
                    var grid = blk.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                    var b = RelayBodyOf(grid);
                    var m = b == null && grid != null && !BodyGrids.Contains(grid) && !GkGrids.Contains(grid) ? RelayMachineOf(grid) ?? RelayTake(server, grid, now) : null;
                    string what = (prog.Length > 0 ? $"runs '{prog}'" : "") + (prog.Length > 0 && state.Length > 0 ? " and " : "") + (state.Length > 0 ? $"plays '{state}'" : "");
                    if (b != null) { toBodies.TryAdd(b, (prog, state, name)); told = $"'{b.Design.Name}' {what}"; }
                    else if (m != null) { toMachines.TryAdd(m, (prog, state, name)); told = $"'{m.Name}' {what}"; }
                }
                RelayTold.TryGetValue(blk, out var was);
                if ((was ?? "") != told)
                {
                    RelayTold[blk] = told;
                    if (told.Length > 0) ModLog.Write($"mecha relay: '{name}' detects something: {told}");
                    else if (!string.IsNullOrEmpty(was)) ModLog.Write($"mecha relay: '{name}' detects nothing now (or is off): its grid has its own program and states again");
                }
            }
            catch (Exception e) { if (!_relayErr) { _relayErr = true; ModLog.Error($"mecha relay: '{name}' looked at", e); } }
        }
        foreach (var b in Bodies)
        {
            toBodies.TryGetValue(b, out var r);
            b.RelayProg = string.IsNullOrEmpty(r.P) ? null : r.P; b.RelayState = string.IsNullOrEmpty(r.S) ? null : r.S; b.RelayFrom = r.From;
        }
        foreach (var m in Machines)
        {
            toMachines.TryGetValue(m, out var r);
            m.RelayProg = string.IsNullOrEmpty(r.P) ? null : r.P; m.RelayState = string.IsNullOrEmpty(r.S) ? null : r.S; m.RelayFrom = r.From;
        }
    }

    /// <summary>The saved program a relay gives a body now (null: none, or none of that name saved: said once).</summary>
    static ProgLibrary.Saved RelaySaved(Body b)
    {
        if (string.IsNullOrEmpty(b.RelayProg)) return null;
        var runs = SavedProgram(b.RelayProg);
        if (runs == null && b.RelayMissing != b.RelayProg)
        {
            b.RelayMissing = b.RelayProg;
            ModLog.Write($"mecha relay: '{b.RelayFrom}' gives '{b.Design.Name}' the program '{b.RelayProg}', which is no saved program now: its own runs");
        }
        return runs;
    }

    /// <summary>A body's program while a relay gives it one and it has no rig (CustomTick isn't reached): the saved
    /// program's switches, its places and Mecha Brain scripts its own (null: none).</summary>
    static MechProgram RelayProgOf(Body b, MechProgram into)
    {
        var runs = RelaySaved(b);
        if (runs == null) return null;
        var from = b.ScriptOnly && b.ScriptProg != null ? b.ScriptProg : b.Prog;
        var p = into ?? new MechProgram();
        p.Weapons = runs.Weapons; p.Tools = runs.Tools; p.Melee = runs.Melee; p.Flight = runs.Flight; p.Attack = runs.Attack; p.Defend = runs.Defend; p.Repair = runs.Repair; p.Gather = runs.Gather; p.Patrol = runs.Patrol;
        p.Route = from.Route; p.Site = from.Site; p.Drop = from.Drop; p.Slots = from.Slots;
        return p;
    }

    // ================= its control panel (RigRelayUi.cs asks through RoboBrain.ServerQueue) =================
    internal static Entity RelayEntity(Session server, EntityId id)
    {
        try
        {
            var ids = server.TryGet<ISecureEntityIds>();
            if (ids == null && !_relayIdsTold) { _relayIdsTold = true; ModLog.Write("mecha relay: the game's entity ids aren't there: its control panel can't find its block"); }
            return ids?.TryGetEntity(id, null);
        }
        catch { return null; }
    }

    /// <summary>The panel asks what a block picked in a control panel is (and gets RelayLink.View).</summary>
    internal static void RelayAsk(Session server, EntityId id) => RelayPublish(server, id);

    static void RelayPublish(Session server, EntityId id)
    {
        var v = new RelayView { Id = id };
        try
        {
            var blk = RelayEntity(server, id);
            if (blk == null && !_relayLookupTold) { _relayLookupTold = true; ModLog.Write("mecha relay: a block picked in a control panel wasn't found by the id the panel has for it (its Program and State menus can't show)"); }
            if (blk == null || !Live(blk) || !IsRelay(blk)) { RelayLink.View = v; return; }
            v.Relay = true;
            var fb = Find<FunctionalBlockComponent>(blk);
            var sc = Find<SensorComponent>(blk);
            v.Name = fb?.DisplayName.RawText ?? "";
            (v.Program, v.State) = RelayTags(v.Name);
            v.Working = fb?.Working ?? false;
            v.Detects = sc?.IsEntityDetected ?? false;
            var grid = blk.TryGet<CubeBlockComponent>()?.Grid?.Entity;
            string ownKey = null; Rig own = null;
            var b = RelayBodyOf(grid);
            if (b != null)
            {
                v.Grid = b.Design.Name; v.Kind = KindOf(b) + (NoBrain(b) ? ": no working Mecha Brain, so it doesn't act by itself" : "");
                string rn = RigNameOf(b);
                own = RigOf(rn) ?? RigOf(b); ownKey = "rig:" + SafeName(own == RigOf(rn) ? rn : b.Design.Name);
            }
            else if (grid != null && (BodyGrids.Contains(grid) || RelayMechSide(grid))) { v.Grid = ""; v.Kind = "a mech's or robot's that isn't standing (powered down, or not yet up)"; }
            else if (grid != null)
            {
                var m = RelayMachineOf(grid) ?? RelayTake(server, grid, ServerClock.Elapsed.TotalSeconds, asked: true);
                if (m != null) { v.Grid = m.Name; v.Kind = "regular grid"; own = MachineRigOf(m.Name); ownKey = "machine:" + SafeName(m.Name); }
                else { v.Grid = grid.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName.ToString() ?? ""; v.Kind = "regular grid with no hinge, rotor or piston: nothing to animate or aim"; }
            }
            v.Own = (own?.Custom ?? new()).Where(c => c != null).Select(c => c.Name).ToArray();
            var others = new List<(string, string, string)>();
            foreach (var (k, r) in Rigs) if ("rig:" + k != ownKey) foreach (var c in r?.Custom ?? new()) if (c != null) others.Add((c.Name, "rig:" + k, k));
            foreach (var (k, r) in MachineRigs) if ("machine:" + k != ownKey) foreach (var c in r?.Custom ?? new()) if (c != null) others.Add((c.Name, "machine:" + k, k));
            v.Others = others.OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Item3, StringComparer.OrdinalIgnoreCase).Take(60).ToArray();
            v.Programs = ProgLibrary.Names();
            bool picked = v.Program.Length > 0 || v.State.Length > 0;
            v.Now = !v.Working ? "Off: switched off, unpowered or not finished."
                  : !v.Detects ? "Detects nothing now." + (picked ? " Its grid has its own program and states." : "")
                  : picked ? "Detects something: its grid runs what is picked here now." : "Detects something. Pick a program or a state for its grid.";
        }
        catch (Exception e) { if (!_relayErr) { _relayErr = true; ModLog.Error("mecha relay: what its control panel shows", e); } }
        RelayLink.View = v;
    }

    /// <summary>The panel picks a program and/or a state (null: left as it is; "": none). A state of another grid (from:
    /// "rig:key" or "machine:key") is copied onto this one first.</summary>
    internal static void RelaySet(Session server, EntityId id, string program, string state, string from)
    {
        try
        {
            var blk = RelayEntity(server, id);
            var fb = blk != null && Live(blk) && IsRelay(blk) ? Find<FunctionalBlockComponent>(blk) : null;
            if (fb != null)
            {
                string name = fb.DisplayName.RawText ?? "";
                var (p, s) = RelayTags(name);
                if (program != null) p = program.Trim();
                if (state != null)
                {
                    s = state.Trim();
                    // (another grid's: copied onto this one first; that failing, the state is left as it was)
                    if (s.Length > 0 && !string.IsNullOrEmpty(from)) s = RelayCopyState(server, blk, from, s) ?? RelayTags(name).State;
                }
                string to = RelayNamed(name, p, s);
                if (to != name)
                {
                    fb.DisplayName = new LocalizableText(to);
                    ModLog.Write($"mecha relay: '{name}' is '{to}' now: while it detects something its grid {(p.Length > 0 ? $"runs '{p}'" : "runs its own program")} and {(s.Length > 0 ? $"plays '{s}'" : "plays its own states")}");
                }
            }
        }
        catch (Exception e) { ModLog.Error("mecha relay: setting its program or state", e); }
        RelayPublish(server, id);
    }

    /// <summary>Another grid's custom state put on this relay's grid (its body's rig or its regular grid's): under its name
    /// (numbered if this grid has one of that name), off (only the relay plays it), its clip fitted to this grid's parts by
    /// their names (the same name, else the same last name). Its name here, or null if it couldn't be put there.</summary>
    static string RelayCopyState(Session server, Entity blk, string from, string stateName)
    {
        Rig src = null;
        if (from.StartsWith("rig:", StringComparison.Ordinal)) Rigs.TryGetValue(from[4..], out src);
        else if (from.StartsWith("machine:", StringComparison.Ordinal)) MachineRigs.TryGetValue(from[8..], out src);
        var c0 = CustomNamed(src, stateName);
        if (c0 == null) { ModLog.Write($"mecha relay: no custom state '{stateName}' found to copy ({from})"); return null; }
        var grid = blk.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        var b = RelayBodyOf(grid);
        var m = b == null && grid != null && !BodyGrids.Contains(grid) ? RelayMachineOf(grid) ?? RelayTake(server, grid, ServerClock.Elapsed.TotalSeconds, asked: true) : null;
        if (b == null && m == null) { Notices.Enqueue("The Mecha Relay's grid can't take a state (no hinge, rotor or piston, or a powered-down mech)"); return null; }
        string target = b != null ? RigNameOf(b) : m.Name;
        var rig = (b != null ? RigOf(target) ?? RigOf(b) : MachineRigOf(target))?.Clone() ?? new Rig();
        rig.Clips ??= new(); rig.States ??= new(); rig.Speeds ??= new();
        var list = (rig.Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToList();
        // (one of that name there already, copied before or its own: that one plays, no second copy)
        var same = list.FirstOrDefault(c => c.Name.Equals(stateName, StringComparison.OrdinalIgnoreCase));
        if (same != null) { ModLog.Write($"mecha relay: '{target}' has a custom state '{same.Name}' already: the relay plays that one (no copy made)"); return same.Name; }
        if (list.Count >= CustomMax) { Notices.Enqueue($"'{Hud.Name(target)}' has {CustomMax} custom states already"); return null; }
        string nm = stateName;
        for (int k = 2; list.Any(c => c.Name.Equals(nm, StringComparison.OrdinalIgnoreCase)) || rig.States.ContainsKey(nm); k++)
        {
            string suffix = " " + k;
            nm = (stateName.Length + suffix.Length > 24 ? stateName[..(24 - suffix.Length)].TrimEnd() : stateName) + suffix;
        }
        var copy = c0.Clone();
        copy.Name = nm; copy.On = false; copy.Clip = "";
        int matched = 0, total = 0;
        var clip = CustomClip(src, c0, out _);
        if (clip != null)
        {
            string[] keys = b != null ? RigKeys(b.Parts) : m.Keys;
            var fitted = RelayFit(clip, keys, b != null, out matched, out total);
            if (matched > 0 || total == 0) { rig.Clips[nm] = fitted; rig.States[nm] = nm; }
        }
        list.Add(copy);
        CustomApply(rig, list, null, null, machine: m != null);
        if (b != null) { RigStore(target, rig); RigNows.Remove(b.RestM); }
        else MachineStore(target, rig);
        string fit = clip == null ? "it has no clip" : matched == 0 && total > 0 ? "its clip fits none of this grid's parts (named differently): it plays no clip here" : $"its clip fitted ({matched} of {total} part(s))";
        ModLog.Write($"mecha relay: '{stateName}' ({from}) copied onto '{target}' as '{nm}' (off: only the relay plays it); {fit}");
        Notices.Enqueue($"'{Hud.Name(nm)}' copied onto '{Hud.Name(target)}' ({(clip == null ? "no clip" : $"{matched} of {total} part(s) fit")})");
        return nm;
    }

    /// <summary>A clip's channels under this grid's names for the same parts (the same name, else the same last name);
    /// the whole-body channels kept for a body only; the rest left out.</summary>
    static RigClip RelayFit(RigClip clip, string[] keys, bool body, out int matched, out int total)
    {
        matched = 0; total = 0;
        var byTail = keys.Where(k => !string.IsNullOrEmpty(k)).GroupBy(k => k.Split('/').Last()).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        string To(string key)
        {
            string suffix = RigRes.FirstOrDefault(r => key.EndsWith(r, StringComparison.Ordinal)) ?? "";
            string bare = suffix.Length > 0 ? key[..^suffix.Length] : key;
            string to = keys.Contains(bare) ? bare : byTail.TryGetValue(bare.Split('/').Last(), out var t) ? t : null;
            return to == null ? null : to + suffix;
        }
        var fitted = clip.Clone();
        fitted.Ch = new Dictionary<string, List<float>>();
        foreach (var (key, vals) in clip.Ch)
        {
            if (Array.IndexOf(RigRoot, key) >= 0) { if (body) fitted.Ch[key] = new List<float>(vals); continue; }
            bool res = RigRes.Any(r => key.EndsWith(r, StringComparison.Ordinal));
            if (!res) total++;
            string to = To(key);
            if (to == null || fitted.Ch.ContainsKey(to)) continue;
            fitted.Ch[to] = new List<float>(vals);
            if (!res) matched++;
        }
        foreach (var sub in fitted.Subs ?? new())
            sub.D = (sub.D ?? new()).Select(kv => (To: Array.IndexOf(RigRoot, kv.Key) >= 0 ? (body ? kv.Key : null) : To(kv.Key), kv.Value))
                                   .Where(x => x.To != null).GroupBy(x => x.To).ToDictionary(g => g.Key, g => g.First().Value);
        return fitted;
    }
}
