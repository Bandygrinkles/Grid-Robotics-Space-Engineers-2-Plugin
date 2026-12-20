using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.Parameters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A condition as the game's Event Controller block has one: one of the game's own parameters, the blocks it reads (by
/// name: every block of that name on the mech's grids), its comparison and compared value, And/Or over several blocks,
/// and When True / When False. "" Param: no condition.
/// </summary>
public sealed class GridCondition
{
    public string Param = "";            // the game's parameter class (full name); "": none
    public List<string> Blocks = new();  // the blocks it reads, by name (not for a grid's own parameters)
    public int Mode;                     // the game's ComparisionModeEnum (0 Equal To ...)
    public float Value = 1f;             // the compared value (yes/no: 1 or 0; a % one: 0..1)
    public bool Or;                      // several blocks: any of them (Or), else all (And)
    public bool WhenFalse;               // holds while the test is false

    public bool IsSet() => !string.IsNullOrEmpty(Param);
    public GridCondition Clone() => new() { Param = Param ?? "", Blocks = new(Blocks ?? new()), Mode = Mode, Value = Value, Or = Or, WhenFalse = WhenFalse };
    public string Key() => $"{Param}|{string.Join("\u001f", Blocks ?? new())}|{Mode}|{Value:R}|{Or}|{WhenFalse}";
}

/// <summary>One of the game's Event Controller parameters, as the tabs list it.</summary>
public sealed class CondParam
{
    public string Type = "", Short = "", Label = "";
    public int Kind;            // the game's ParameterValue.ValueType: 1 yes/no, 2 whole number, 3 number
    public bool Grid, Event;    // read off the grid itself (no blocks picked); fires as it happens (a shot)
}

/// <summary>A block name on a mech's grids, how many have it, and which parameters (catalogue bits) read it.</summary>
public sealed class CondBlock { public string Name = ""; public int Count; public ulong Mask; }

/// <summary>A grid of a mech's as the Grid Programming tab lists it (as the game's Control Panel does): its name and its
/// named (functional) blocks. Block: the block's entity, handed back to the simulation to rename it; the tab never reads it.</summary>
public sealed class PanelGrid { public string Name = ""; public PanelBlock[] Blocks = Array.Empty<PanelBlock>(); public PanelBlock[] Groups = Array.Empty<PanelBlock>(); }
public sealed class PanelBlock { public string Name = ""; public object Block; public object Owner; public int Depth; }   // (a group: Block its GridGroup, Owner its grid's groups)

public static partial class GridNpc
{
    /// <summary>The jobs a program's condition may gate.</summary>
    public static readonly string[] CondJobs = { "attack", "defend", "repair", "gather", "patrol" };

    // ================= the game's parameters =================
    static CondParam[] _condCat;
    static Dictionary<string, (SubclassOf<EntityParameterBase> Sub, ParameterAttribute Info, int Index)> _condTypes;
    static ParameterPostProcessor _condProc;
    static readonly object CondCatGate = new();

    /// <summary>The Event Controller's parameters in its own order (by their names); null until read.</summary>
    internal static CondParam[] CondCatalogue { get { CondCatalogueBuild(); return _condCat; } }

    internal static CondParam CondParamOf(string type)
    {
        var cat = CondCatalogue;
        if (cat == null || string.IsNullOrEmpty(type)) return null;
        foreach (var p in cat) if (p.Type == type) return p;
        return null;
    }

    static void CondCatalogueBuild()
    {
        if (_condCat != null) return;
        lock (CondCatGate)
        {
            if (_condCat != null) return;
            try
            {
                var proc = Singleton<DefinitionManager>.Instance?.GetPostProcessor<ParameterPostProcessor>();
                if (proc == null || proc.Parameters.Count == 0) return;
                // (as the game's EventControllerDetailModel lists them: ordered by their names)
                var rows = proc.Parameters.Select(kv => (Sub: kv.Key, Info: kv.Value, Label: LabelOf(kv.Value))).OrderBy(x => x.Label).ToList();
                var types = new Dictionary<string, (SubclassOf<EntityParameterBase>, ParameterAttribute, int)>();
                var cat = new List<CondParam>();
                foreach (var (sub, info, label) in rows)
                {
                    var t = sub.Type;
                    if (t?.FullName == null || types.ContainsKey(t.FullName) || cat.Count >= 64) continue;
                    bool grid = info.Types != null && info.Types.Length > 0 && info.Types.All(x => (x.Namespace ?? "").StartsWith("Keen.Game2.Simulation.WorldObjects.CubeGrids", StringComparison.Ordinal));
                    types[t.FullName] = (sub, info, cat.Count);
                    cat.Add(new CondParam { Type = t.FullName, Short = t.Name, Label = label, Kind = (int)info.Type, Grid = grid, Event = info.RepeatCondition });
                }
                _condProc = proc; _condTypes = types; _condCat = cat.ToArray();
                ModLog.Write($"conditions: the Event Controller's {cat.Count} parameters read: {string.Join(", ", cat.Select(c => c.Label))}");
            }
            catch (Exception e) { ModLog.Error("conditions: reading the Event Controller's parameters", e); }
        }
    }

    static string LabelOf(ParameterAttribute info)
    {
        try { var s = info.Label.EvaluateText(); if (!string.IsNullOrWhiteSpace(s)) return s; } catch { }
        return "?";
    }

    // ================= the game's parameter objects, kept while used =================
    /// <summary>One game parameter on one entity, made through the game's own ParameterPostProcessor (as the Event
    /// Controller makes its own); it keeps its Value up to date by itself. This is its event: it notes when it fired.</summary>
    sealed class CondWatch : IEntityEvent
    {
        public EntityParameterBase P; public Entity E; public long FiredAt = long.MinValue / 2; public double UsedAt;
        public void Evaluate(EntityParameterBase parameter) => FiredAt = Environment.TickCount64;
    }

    static readonly Dictionary<(Entity, Type), CondWatch> CondWatches = new();
    static readonly HashSet<Entity> CondHooked = new();
    static readonly object CondLock = new();
    static Session _condSession;
    static double _condSweepAt;
    static readonly Action<Entity> CondGoneAction = CondGone;
    static bool _condErrLogged;

    static CondWatch CondWatchOf(Session server, Entity e, SubclassOf<EntityParameterBase> sub, double now)
    {
        lock (CondLock)
        {
            if (!ReferenceEquals(server, _condSession)) { CondWatches.Clear(); CondHooked.Clear(); _condSession = server; }   // (another world: the old one's went with it)
            var key = (e, sub.Type);
            if (CondWatches.TryGetValue(key, out var w)) { w.UsedAt = now; return w; }
            w = new CondWatch { E = e, UsedAt = now };
            var p = _condProc.TryCreateParameter(sub, w, e);
            if (p == null) return null;
            w.P = p;
            CondWatches[key] = w;
            if (CondHooked.Add(e)) server.OnBeforeEntityRemovedFromScene.Add(e, CondGoneAction);
            return w;
        }
    }

    /// <summary>An entity a parameter reads leaves the world: its parameters let go first (as the Event Controller does).</summary>
    static void CondGone(Entity e)
    {
        lock (CondLock)
        {
            foreach (var key in CondWatches.Keys.Where(k => k.Item1 == e).ToList())
            {
                try { CondWatches[key].P?.Dispose(); } catch { }
                CondWatches.Remove(key);
            }
            var s = _condSession;
            if (CondHooked.Remove(e) && s != null) try { s.OnBeforeEntityRemovedFromScene.Remove(e, CondGoneAction); } catch { }
        }
    }

    /// <summary>Every 5 s: parameters no condition read for 15 s let go.</summary>
    static void CondSweep(double now)
    {
        if (now - _condSweepAt < 5) return;
        _condSweepAt = now;
        lock (CondLock)
        {
            foreach (var (key, w) in CondWatches.Where(kv => now - kv.Value.UsedAt > 15).ToList())
            {
                CondWatches.Remove(key);
                if (Live(key.Item1)) try { w.P?.Dispose(); } catch { }
                var s = _condSession;
                if (!CondWatches.Keys.Any(k => k.Item1 == key.Item1) && CondHooked.Remove(key.Item1) && s != null)
                    try { s.OnBeforeEntityRemovedFromScene.Remove(key.Item1, CondGoneAction); } catch { }
            }
        }
    }

    /// <summary>The world closed: its parameters went with it (nothing to let go).</summary>
    internal static void CondClear()
    {
        lock (CondLock) { CondWatches.Clear(); CondHooked.Clear(); _condSession = null; }
    }

    // ================= reading a condition =================
    sealed class CondCache
    {
        public readonly Dictionary<string, (double At, int State)> States = new();
        public readonly Dictionary<string, (double At, List<Entity> Targets)> Targets = new();
        public double BlocksAt = -100; public CondBlock[] Blocks = Array.Empty<CondBlock>();
        public double PanelAt = -100; public PanelGrid[] Panel = Array.Empty<PanelGrid>();
    }

    /// <summary>A mech's grids and their functional blocks by name, in the order the game lists them (the Grid Programming
    /// tab's block list); looked at again each second while the tab asks.</summary>
    static PanelGrid[] PanelOf(object owner, Entity[] grids, double now)
    {
        var cache = CondCaches.GetOrCreateValue(owner);
        if (now - cache.PanelAt < 1) return cache.Panel;
        cache.PanelAt = now;
        try
        {
            var list = new List<PanelGrid>();
            foreach (var g in grids ?? Array.Empty<Entity>())
            {
                if (g == null || !Live(g)) continue;
                var rows = new List<PanelBlock>();
                foreach (var blk in BlocksOf(g))
                {
                    var f = Find<FunctionalBlockComponent>(blk);
                    if (f == null) continue;
                    string n = CondBlockName(f);
                    if (n.Length > 0) rows.Add(new PanelBlock { Name = n, Block = blk });
                }
                // its block groups, as the Control Panel lists them (a group's own groups under it)
                var groups = new List<PanelBlock>();
                try
                {
                    var gc = g.TryGet<CubeGridGroupsComponent>();
                    if (gc != null)
                    {
                        void Add(GridGroup grp, int depth)
                        {
                            if (grp == null || groups.Count > 200) return;
                            groups.Add(new PanelBlock { Name = string.IsNullOrWhiteSpace(grp.DisplayName) ? "Group" : grp.DisplayName, Block = grp, Owner = gc, Depth = depth });
                            foreach (var sub in grp.SubGroups) Add(sub, depth + 1);
                        }
                        foreach (var root in gc.RootGroups) Add(root, 0);
                    }
                }
                catch (Exception e) { if (!_condErrLogged) { _condErrLogged = true; ModLog.Error("grid programming: listing a grid's block groups", e); } }
                if (rows.Count == 0 && groups.Count == 0) continue;
                string gn = "Grid";
                try { gn = g.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName.ToString() ?? gn; } catch { }
                list.Add(new PanelGrid { Name = gn, Blocks = rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToArray(), Groups = groups.ToArray() });
            }
            cache.Panel = list.ToArray();
        }
        catch (Exception e) { if (!_condErrLogged) { _condErrLogged = true; ModLog.Error("grid programming: listing a mech's blocks", e); } }
        return cache.Panel;
    }

    /// <summary>Simulation thread: a block of a mech's renamed from the Grid Programming tab (its name in the game's
    /// Control Panel and every list of blocks).</summary>
    public static void ProgRenameBlock(object block, string to)
    {
        if (block is not Entity blk || !Live(blk) || string.IsNullOrWhiteSpace(to)) return;
        var f = Find<FunctionalBlockComponent>(blk);
        if (f == null) return;
        string was = CondBlockName(f);
        f.DisplayName = new Keen.VRage.Library.Localization.LocalizableText(to.Trim());
        // (the tab's lists and the conditions' block names read again at once)
        foreach (var kv in CondCaches) { kv.Value.PanelAt = -100; kv.Value.BlocksAt = -100; }
        ModLog.Write($"grid programming: a block renamed: '{was}' is '{to.Trim()}' now");
    }
    /// <summary>Simulation thread: a block group renamed from the Grid Programming tab, as the game's Control Panel renames
    /// one (its grid's groups' SetDisplayName).</summary>
    public static void ProgRenameGroup(object owner, object group, string to)
    {
        if (owner is not CubeGridGroupsComponent gc || group is not GridGroup grp || string.IsNullOrWhiteSpace(to) || gc.Entity?.Scene == null) return;
        string was = grp.DisplayName;
        gc.SetDisplayName(grp, to.Trim());
        foreach (var kv in CondCaches) { kv.Value.PanelAt = -100; kv.Value.BlocksAt = -100; }
        ModLog.Write($"grid programming: a block group renamed: '{was}' is '{to.Trim()}' now");
    }
    static readonly ConditionalWeakTable<object, CondCache> CondCaches = new();
    static readonly Dictionary<string, EntityParameterCondition> CondTests = new();

    /// <summary>
    /// A condition's state for a mech or regular grid (owner), read at most four times a second: 1 it holds, 0 it
    /// doesn't, -1 nothing to read (no block of those names that the parameter reads), -2 a parameter the game hasn't.
    /// Its blocks' parameters are the game's own (as an Event Controller on its grid would have them); the test is the
    /// game's EntityParameterCondition, And/Or over its blocks as the Event Controller's, then When True / When False.
    /// </summary>
    static int CondState(object owner, Entity[] grids, Entity main, GridCondition c, double now)
    {
        if (c == null || !c.IsSet()) return 1;
        var cache = CondCaches.GetOrCreateValue(owner);
        string key = c.Key();
        if (cache.States.TryGetValue(key, out var had) && now - had.At < 0.25) return had.State;
        int state = -1;
        try { state = CondRead(cache, grids, main, c, key, now); }
        catch (Exception e) { if (!_condErrLogged) { _condErrLogged = true; ModLog.Error("conditions: reading a condition", e); } }
        cache.States[key] = (now, state);
        if (cache.States.Count > 64) foreach (var k in cache.States.Where(kv => now - kv.Value.At > 10).Select(kv => kv.Key).ToList()) cache.States.Remove(k);
        CondSweep(now);
        return state;
    }

    static int CondRead(CondCache cache, Entity[] grids, Entity main, GridCondition c, string key, double now)
    {
        var server = _simServer;
        CondCatalogueBuild();
        if (server == null || _condTypes == null || !_condTypes.TryGetValue(c.Param, out var pt)) return -2;
        // its targets, looked for again every 2 s (blocks come and go)
        if (!cache.Targets.TryGetValue(key, out var tg) || now - tg.At > 2 || tg.Targets.Any(t => !Live(t)))
        {
            tg = (now, CondTargets(server, grids, main, c, pt.Sub));
            cache.Targets[key] = tg;
        }
        if (tg.Targets.Count == 0) return -1;
        if (!CondTests.TryGetValue(key, out var test))
        {
            var v = new ParameterValue((ParameterValue.ValueType)(byte)pt.Info.Type);
            switch (pt.Info.Type)
            {
                case ParameterValue.ValueType.Bool: v.BoolValue = c.Value >= 0.5f; break;
                case ParameterValue.ValueType.Int: v.IntValue = (int)MathF.Round(c.Value); break;
                default: v.FloatValue = c.Value; break;
            }
            test = new EntityParameterCondition { Mode = (ComparisionModeEnum)Math.Clamp(c.Mode, 0, 5), Value = v };
            if (CondTests.Count > 256) CondTests.Clear();
            CondTests[key] = test;
        }
        long tick = Environment.TickCount64;
        int read = 0, yes = 0;
        foreach (var t in tg.Targets)
        {
            var w = CondWatchOf(server, t, pt.Sub, now);
            if (w?.P == null) continue;
            read++;
            var val = w.P.Value;
            // (one that fires as it happens, a shot say: holds for a second after it fired)
            bool ok = test.Evaluate(in val) && (!pt.Info.RepeatCondition || tick - w.FiredAt < 1000);
            if (ok) yes++;
        }
        if (read == 0) return -1;
        bool result = c.Or ? yes > 0 : yes == read;
        return (result != c.WhenFalse) ? 1 : 0;
    }

    /// <summary>What a parameter reads, as the Event Controller picks it: the session's, else the grid's own (its main
    /// grid), else the blocks of the names picked on its grids that the parameter reads.</summary>
    static List<Entity> CondTargets(Session server, Entity[] grids, Entity main, GridCondition c, SubclassOf<EntityParameterBase> sub)
    {
        var list = new List<Entity>();
        if (server.SessionComponents != null && _condProc.IsCompatible(sub, server.SessionComponents)) { list.Add(server.SessionComponents); return list; }
        if (main != null && Live(main) && _condProc.IsCompatible(sub, main)) { list.Add(main); return list; }
        if (c.Blocks == null || c.Blocks.Count == 0 || grids == null) return list;
        var names = new HashSet<string>(c.Blocks, StringComparer.OrdinalIgnoreCase);
        foreach (var g in grids)
        {
            if (g == null || !Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                var f = Find<FunctionalBlockComponent>(blk);
                if (f == null || !names.Contains(CondBlockName(f)) || !Live(blk)) continue;
                if (_condProc.IsCompatible(sub, blk)) list.Add(blk);
            }
        }
        return list;
    }

    static string CondBlockName(FunctionalBlockComponent f)
    {
        try { return f.DisplayName.ToString()?.Trim() ?? ""; } catch { return ""; }
    }

    /// <summary>The functional blocks on its grids by name (as the game's block list names them), each with the
    /// parameters that read it; looked at again every 5 s while a tab asks.</summary>
    static CondBlock[] CondBlocksOf(object owner, Entity[] grids, double now)
    {
        var cache = CondCaches.GetOrCreateValue(owner);
        if (now - cache.BlocksAt < 5) return cache.Blocks;
        cache.BlocksAt = now;
        try
        {
            CondCatalogueBuild();
            if (_condCat == null || grids == null) return cache.Blocks = Array.Empty<CondBlock>();
            var subs = _condCat.Select(p => _condTypes[p.Type].Sub).ToArray();
            var by = new Dictionary<string, CondBlock>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in grids)
            {
                if (g == null || !Live(g)) continue;
                foreach (var blk in BlocksOf(g))
                {
                    var f = Find<FunctionalBlockComponent>(blk);
                    if (f == null) continue;
                    string n = CondBlockName(f);
                    if (n.Length == 0) continue;
                    if (!by.TryGetValue(n, out var cb)) by[n] = cb = new CondBlock { Name = n };
                    cb.Count++;
                    for (int i = 0; i < subs.Length; i++)
                        if (!_condCat[i].Grid && (cb.Mask & (1UL << i)) == 0 && _condProc.IsCompatible(subs[i], blk)) cb.Mask |= 1UL << i;
                }
            }
            cache.Blocks = by.Values.Where(x => x.Mask != 0).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) { if (!_condErrLogged) { _condErrLogged = true; ModLog.Error("conditions: listing a mech's blocks", e); } }
        return cache.Blocks;
    }

    // ================= a program's jobs, gated =================
    sealed partial class Body
    {
        public MechProgram CondProg; public object CondFrom; public double CondAt = -100; public int CondBits;
    }

    /// <summary>
    /// The program in effect with its jobs' conditions applied: a job with a condition runs only while it holds. No
    /// conditions: the program itself. Its conditions are read at most four times a second.
    /// </summary>
    static MechProgram CondJobsGate(Body b, MechProgram raw)
    {
        var conds = raw?.Conds;
        if (conds == null || conds.Count == 0) return raw;
        double now = ServerClock.Elapsed.TotalSeconds;
        if (now - b.CondAt >= 0.25 || !ReferenceEquals(b.CondFrom, conds))
        {
            b.CondAt = now; b.CondFrom = conds;
            int bits = 0;
            for (int i = 0; i < CondJobs.Length; i++)
                if (!conds.TryGetValue(CondJobs[i], out var c) || c == null || !c.IsSet() || CondState(b, b.Grids, b.Main, c, now) == 1) bits |= 1 << i;
            b.CondBits = bits;
        }
        var g = b.CondProg ??= new MechProgram();
        g.Weapons = raw.Weapons; g.Tools = raw.Tools; g.Melee = raw.Melee; g.Flight = raw.Flight;
        g.Attack = raw.Attack && (b.CondBits & 1) != 0; g.Defend = raw.Defend && (b.CondBits & 2) != 0; g.Repair = raw.Repair && (b.CondBits & 4) != 0;
        g.Gather = raw.Gather && (b.CondBits & 8) != 0; g.Patrol = raw.Patrol && (b.CondBits & 16) != 0;
        g.Route = raw.Route; g.Site = raw.Site; g.Drop = raw.Drop; g.Slots = raw.Slots; g.Conds = raw.Conds;
        return g;
    }

    /// <summary>A custom state's condition (WHEN IT PLAYS): holds, or none set.</summary>
    static bool CustomCondOk(object owner, Entity[] grids, Entity main, CustomState c) =>
        c.Cond == null || !c.Cond.IsSet() || CondState(owner, grids, main, c.Cond, ServerClock.Elapsed.TotalSeconds) == 1;

    /// <summary>A regular grid's program job (attack, defend) with its saved program's condition for it.</summary>
    static bool MachineCondOk(Machine m, Dictionary<string, GridCondition> conds, string job) =>
        conds == null || !conds.TryGetValue(job, out var c) || c == null || !c.IsSet() || CondState(m, m.Grids, m.Main, c, ServerClock.Elapsed.TotalSeconds) == 1;

    /// <summary>A condition cleaned as the tabs send it (null: none).</summary>
    internal static GridCondition CondClean(GridCondition c)
    {
        if (c == null || string.IsNullOrWhiteSpace(c.Param)) return null;
        var x = c.Clone();
        x.Param = x.Param.Trim();
        x.Blocks = x.Blocks.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList();
        x.Mode = Math.Clamp(x.Mode, 0, 5);
        if (float.IsNaN(x.Value) || float.IsInfinity(x.Value)) x.Value = 0;
        return x;
    }

    /// <summary>A program's conditions copied (deep), for MechProgram.Clone and the saved programs.</summary>
    internal static Dictionary<string, GridCondition> CondsCopy(Dictionary<string, GridCondition> from) =>
        (from ?? new()).Where(kv => kv.Value != null && kv.Value.IsSet() && Array.IndexOf(CondJobs, kv.Key) >= 0).ToDictionary(kv => kv.Key, kv => kv.Value.Clone());

    /// <summary>The tab's job condition set on a body's program (null: none).</summary>
    internal static void ProgSetCond(int id, string job, GridCondition cond)
    {
        var b = ProgBody(id);
        if (b == null || Array.IndexOf(CondJobs, job) < 0) return;
        var c = CondClean(cond);
        var conds = new Dictionary<string, GridCondition>(b.Prog.Conds ?? new());   // (a new dictionary: CondJobsGate reads again)
        if (c == null) conds.Remove(job); else conds[job] = c;
        b.Prog.Conds = conds;
        ProgKeep(b);
        ModLog.Write($"grid npcs: '{b.Design.Name}''s program: {job} {(c == null ? "has no condition" : "runs while " + CondSaid(c))}");
    }

    /// <summary>A condition told in a line.</summary>
    public static string CondSaid(GridCondition c)
    {
        if (c == null || !c.IsSet()) return "always";
        var p = CondParamOf(c.Param);
        string label = p?.Label ?? c.Param.Split('.').Last();
        string test = p == null ? "" : p.Kind == 1 ? (((c.Mode == 1) != (c.Value >= 0.5f)) ? " is true" : " is false")
            : $" {CondModeShort(c.Mode)} {CondValueSaid(p, c.Value)}";
        string on = p != null && p.Grid ? "" : c.Blocks.Count == 0 ? " (no block picked)" : c.Blocks.Count == 1 ? $" of '{c.Blocks[0]}'" : $" of {(c.Or ? "any" : "all")} of {c.Blocks.Count} blocks";
        return $"{(c.WhenFalse ? "not: " : "")}{label}{on}{test}";
    }

    internal static string CondModeShort(int mode) => mode switch { 0 => "=", 1 => "!=", 2 => ">", 3 => ">=", 4 => "<", 5 => "<=", _ => "?" };

    /// <summary>Which parameters are ratios the tabs show as % (the game's value is 0..1).</summary>
    internal static bool CondPercent(CondParam p) =>
        p != null && (p.Short is "StoredResourceParameter" or "InventoryFillParameter" or "BuildProgressParameter" or "WeaponAmmoParameter");

    internal static string CondValueSaid(CondParam p, float v)
    {
        if (p == null) return v.ToString("0.##");
        if (p.Kind == 1) return v >= 0.5f ? "True" : "False";
        if (p.Kind == 2) return ((int)MathF.Round(v)).ToString();
        if (CondPercent(p)) return $"{v * 100f:0.#} %";
        string unit = p.Short switch
        {
            "HingeAngleParameter" => " deg", "PistonDistanceParameter" => " m", "LinearSpeedParameter" => " m/s", "GravityParameter" => " g", "MassParameter" => " kg",
            "AngularSpeedParameter" => " rad/s", "VelocityParameterForward" or "VelocityParameterRight" or "VelocityParameterUp" => " m/s", _ => "",
        };
        return $"{v:0.##}{unit}";
    }
}
