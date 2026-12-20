using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A mech's or robot's program. What it may use (its weapons, its tools) and its jobs, each on or off, with the places its
/// jobs need (a patrol's points, where it gathers, where it drops off). As new, a body does what every one did before: it
/// uses its weapons and tools, follows the player and fights what comes near.
/// </summary>
public sealed class MechProgram
{
    public bool Weapons = true, Tools = true;
    // Off: it never swings its Energy Blades (its tools go by Tools)
    public bool Melee = true;
    // Off: it never takes off by itself, and comes down if it is up; its pilot still flies it
    public bool Flight = true;
    public bool Attack, Defend = true, Repair, Gather, Patrol;
    public List<double[]> Route = new();   // a patrol's points (the world's)
    public double[] Site, Drop;            // where it gathers; where it drops off what it gathered
    public List<BrainSlot> Slots = new();  // what each of its Mecha Brains runs: this program, or a script of its own (GridNpcScripts.cs)
    // A job's condition, as the game's Event Controller has one: the job runs only while it holds (GridNpcConditions.cs)
    public Dictionary<string, GridCondition> Conds = new();

    public MechProgram Clone() => new()
    {
        Weapons = Weapons, Tools = Tools, Melee = Melee, Flight = Flight, Attack = Attack, Defend = Defend, Repair = Repair, Gather = Gather, Patrol = Patrol,
        Route = (Route ?? new()).Select(p => (double[])p.Clone()).ToList(), Site = (double[])Site?.Clone(), Drop = (double[])Drop?.Clone(),
        Slots = (Slots ?? new()).Select(x => (x ?? new BrainSlot()).Clone()).ToList(), Conds = GridNpc.CondsCopy(Conds),
    };
}

/// <summary>
/// The programs' simulation side. A body's program is its own: kept under "&lt;design&gt; [job N]" once it differs from its
/// design's (the tag rides in its powered-down grid's name, as its own animations' does), a design's own default under the
/// design's name (new bodies of it begin with that).
///
/// What it does, every quarter second (Humanoids.LeadAllies): the first of these with work: attack (a hostile within its
/// hunting range), defend (hostiles near the player: to the player's side), repair (a damaged block of the player's within
/// range: it walks up, its welder mends it), gather (to its gathering place, its drill on the ground there till it is full,
/// then to its drop-off, where what it mined goes into the containers there), patrol (its points, round again). With none:
/// it follows the player if it defends them, else it stays where it is. How it fights follows from the same switches:
/// attack: it hunts; defend: it fires at what comes near; neither, or nothing it may fight with: it holds fire.
/// </summary>
public static partial class GridNpc
{
    enum GatherPhase { Out, Back }

    sealed partial class Body
    {
        public MechProgram Prog = new();
        public int JobTag;                      // its own program ("<design> [job N]"); 0: its design's, or none kept
        public string Doing = "";               // what it is doing (told in the Grid Programming tab)
        // repair: the block it goes to
        public Entity MendBlock; public double MendPickAt = -100, MendSince = -100, MendLoggedAt = -100; public float MendHealth;
        public readonly Dictionary<Entity, double> MendSkip = new();
        // gather
        public GatherPhase Hauling; public Vector3D? DigAt; public double DigSetAt = -100; public int DigStep;   // (DigAt: where its drill works now, set afresh every quarter second while it gathers)
        public double DigStepAt = -100, DigGainAt = -100, CargoAt = -100, UnloadAt = -100, UnloadStuckAt = -100, GatherLoggedAt = -100;
        public float CargoFill = -1, CargoSeen; public string GatherWhy;
        public readonly HashSet<ItemDefinition> Mined = new();
        // patrol
        public int RouteAt; public double RouteLegAt = -100, RouteWaitUntil = -100;
    }

    static readonly ConcurrentDictionary<string, MechProgram> Programs = new(StringComparer.OrdinalIgnoreCase);
    static string JobFile(string name) => Path.Combine(Dir, SafeName(name) + ".jobs");
    static string JobNameOf(Body b) => b.JobTag > 0 ? $"{b.Design.Name} [job {b.JobTag}]" : b.Design.Name;
    static string JobSuffix(Body b) => b.JobTag > 0 ? $" [job {b.JobTag}]" : "";

    static float MendRange => Tuning.F("program_repair_range", 150f);
    static float DefendNear => Tuning.F("program_defend_near", 60f);
    internal static float DefendNearM => DefendNear;

    /// <summary>The tab's Stay switch: the pad's own Stay (it parks where it is) or Follow (it moves again).</summary>
    internal static void ProgStay(int id, bool stay)
    {
        var b = ProgBody(id);
        if (b == null) return;
        Humanoids.StayNpc(b.Npc, stay);
        ModLog.Write($"grid npcs: '{b.Design.Name}' is told to {(stay ? "stay where it is" : "move again")} (the Grid Programming tab)");
    }

    static void LoadPrograms()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "*.jobs"))
            {
                try
                {
                    var p = JsonSerializer.Deserialize<MechProgram>(File.ReadAllText(f), Json);
                    if (p != null) { p.Route ??= new(); p.Conds ??= new(); Programs[Path.GetFileNameWithoutExtension(f)] = p; }
                }
                catch (Exception e) { ModLog.Error($"grid npcs: reading the program {Path.GetFileName(f)}", e); }
            }
            if (!Programs.IsEmpty) ModLog.Write($"grid npcs: {Programs.Count} program(s) kept: {string.Join(", ", Programs.Keys)}");
        }
        catch (Exception e) { ModLog.Error("grid npcs: reading the programs", e); }
    }

    /// <summary>"Name [job 2]": the tag, taken off the name (0: none).</summary>
    static int JobTagOf(ref string name)
    {
        int at = name.LastIndexOf(" [job ", StringComparison.Ordinal);
        if (at <= 0 || !name.EndsWith("]", StringComparison.Ordinal)) return 0;
        if (!int.TryParse(name.AsSpan(at + 6, name.Length - at - 7), out int tag) || tag <= 0) return 0;
        name = name[..at].TrimEnd();
        return tag;
    }

    /// <summary>A new body's program: its own from before (a power cycle), else the one kept under its tag, else its
    /// design's default, else as new.</summary>
    static MechProgram ProgramFor(string design, int tag, MechProgram had)
    {
        if (had != null) return had;
        if (tag > 0 && Programs.TryGetValue(SafeName($"{design} [job {tag}]"), out var own)) return own.Clone();
        if (Programs.TryGetValue(SafeName(design), out var def)) { var c = def.Clone(); c.Route = new(); c.Site = null; c.Drop = null; return c; }   // (a design's default has no places: they are one body's, in one world)
        return new MechProgram();
    }

    /// <summary>Its program changed: kept under its own tag (given one now if it had none).</summary>
    static void ProgKeep(Body b)
    {
        try
        {
            if (b.JobTag == 0)
            {
                int tag = 1;
                while (Programs.ContainsKey(SafeName($"{b.Design.Name} [job {tag}]")) || Bodies.Any(x => x != b && x.JobTag == tag && x.Design.Name.Equals(b.Design.Name, StringComparison.OrdinalIgnoreCase))) tag++;
                b.JobTag = tag;
            }
            var copy = b.Prog.Clone();
            Programs[SafeName(JobNameOf(b))] = copy;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(JobFile(JobNameOf(b)), JsonSerializer.Serialize(copy, Json));
        }
        catch (Exception e) { ModLog.Error($"grid npcs: keeping '{b.Design.Name}''s program", e); }
    }

    static Body ProgBody(int id) => Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released && x.Ally);
    static Vector3D P(double[] p) => new(p[0], p[1], p[2]);
    static double[] D(Vector3D p) => new[] { p.X, p.Y, p.Z };

    // ================= the tab's commands (simulation thread) =================
    /// <summary>The tab is open (each few frames while it is): the bodies' programs are published for it.</summary>
    internal static void ProgPing() { RigLink.OpenAt = ServerClock.Elapsed.TotalSeconds; CondCatalogueBuild(); }   // (the Event Controller's parameters read here first: GridNpcConditions.cs)

    /// <summary>A switch of a body's program set.</summary>
    internal static void ProgSet(int id, string what, bool on)
    {
        var b = ProgBody(id);
        if (b == null) return;
        var p = b.Prog;
        switch (what)
        {
            case "weapons": p.Weapons = on; break;
            case "flight": p.Flight = on; break;
            case "tools": p.Tools = on; if (!on) { ToolsOff(b); b.DigAt = null; } break;
            case "melee": p.Melee = on; break;   // (its blades are let go by themselves: GridNpcMelee.cs)
            case "attack": p.Attack = on; break;
            case "defend": p.Defend = on; break;
            case "repair": p.Repair = on; if (!on) b.MendBlock = null; break;
            case "gather": p.Gather = on; if (!on) { b.DigAt = null; b.Hauling = GatherPhase.Out; } break;
            case "patrol": p.Patrol = on; b.RouteLegAt = -100; break;
            default: return;
        }
        ProgKeep(b);
        ModLog.Write($"grid npcs: '{b.Design.Name}''s program: {what} {(on ? "on" : "off")} ({ProgSaid(p)})");
    }

    static string ProgSaid(MechProgram p) =>
        $"weapons {(p.Weapons ? "on" : "off")}, tools {(p.Tools ? "on" : "off")}, melee {(p.Melee ? "on" : "off")}, flight {(p.Flight ? "on" : "off")}; jobs: {string.Join(", ", new[] { p.Attack ? "attack" : null, p.Defend ? "defend" : null, p.Repair ? "repair" : null, p.Gather ? "gather" : null, p.Patrol ? "patrol" : null }.Where(x => x != null).DefaultIfEmpty("none"))}";

    /// <summary>A body's patrol points, or its gathering place or drop-off, cleared.</summary>
    internal static void ProgClear(int id, string what)
    {
        var b = ProgBody(id);
        if (b == null) return;
        if (what == "route") { b.Prog.Route.Clear(); b.RouteAt = 0; }
        else if (what == "site") { b.Prog.Site = null; b.DigAt = null; b.DigStep = 0; }
        else if (what == "drop") b.Prog.Drop = null;
        else return;
        ProgKeep(b);
    }

    /// <summary>Its switches kept as its design's default: new bodies of the design begin with them (not its places).</summary>
    internal static void ProgSaveDefault(int id)
    {
        var b = ProgBody(id);
        if (b == null) return;
        try
        {
            var copy = b.Prog.Clone(); copy.Route = new(); copy.Site = null; copy.Drop = null;
            Programs[SafeName(b.Design.Name)] = copy;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(JobFile(b.Design.Name), JsonSerializer.Serialize(copy, Json));
            RigNote($"New '{b.Design.Name}'s begin with these switches from now on.");
            ModLog.Write($"grid npcs: the design '{b.Design.Name}''s default program: {ProgSaid(copy)}");
        }
        catch (Exception e) { ModLog.Error($"grid npcs: keeping '{b.Design.Name}''s default program", e); }
    }

    /// <summary>A saved program's switches kept as a design's default (Grid Programming, the program picked on its own:
    /// no mech of the design needed): new ones of it begin with them.</summary>
    internal static void ProgDesignDefault(string design, MechProgram from)
    {
        if (string.IsNullOrWhiteSpace(design) || from == null) return;
        try
        {
            var copy = from.Clone(); copy.Route = new(); copy.Site = null; copy.Drop = null;
            Programs[SafeName(design)] = copy;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(JobFile(design), JsonSerializer.Serialize(copy, Json));
            RigNote($"New '{design}'s begin with these switches from now on.");
            ModLog.Write($"grid npcs: the design '{design}''s default program: {ProgSaid(copy)} (from a saved program)");
        }
        catch (Exception e) { ModLog.Error($"grid npcs: keeping '{design}''s default program", e); }
    }

    /// <summary>
    /// A place picked in the world for a body's program (the player looked along dir from from and clicked): the first
    /// thing on that line that isn't a character or the body itself (the ground, a grid). what: "route" (a patrol point
    /// more), "site" (where it gathers), "drop" (where it drops off).
    /// </summary>
    internal static void ProgPickPlace(Session server, int id, string what, Vector3D from, Vector3 dir)
    {
        var b = ProgBody(id);
        if (b == null) { Hud.Post("That mech is gone", Hud.Kind.Warning); return; }
        Vector3D? spot = null;
        try
        {
            foreach (var (p, top) in RayHits(server, from, Vector3.Normalize(dir) * 600f))
            {
                if (top != null && (top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>() != null || b.Grids.Contains(top))) continue;
                if ((p - from).LengthSquared() < 0.5 * 0.5) continue;
                spot = p; break;
            }
        }
        catch (Exception e) { ModLog.Error("grid npcs: picking a place for a program", e); }
        if (!spot.HasValue) { Hud.Post("Nothing there within 600 m: look at the ground or a grid", Hud.Kind.Warning); return; }
        string name = Hud.Name(b.Design.Name, 14);
        double far = (spot.Value - from).Length();
        if (what == "route")
        {
            if (b.Prog.Route.Count >= 24) { Hud.Post("A patrol has 24 points at most", Hud.Kind.Warning); return; }
            b.Prog.Route.Add(D(spot.Value));
            Hud.Post($"'{name}': patrol point {b.Prog.Route.Count} set ({far:0} m off)", Hud.Kind.Done);
        }
        else if (what == "site") { b.Prog.Site = D(spot.Value); b.DigStep = 0; b.Hauling = GatherPhase.Out; Hud.Post($"'{name}' gathers there ({far:0} m off)", Hud.Kind.Done); }
        else if (what == "drop") { b.Prog.Drop = D(spot.Value); Hud.Post($"'{name}' drops off there ({far:0} m off)", Hud.Kind.Done); }
        else return;
        ProgKeep(b);
        ModLog.Write($"grid npcs: '{b.Design.Name}''s program: {what} at {spot.Value} ({far:0} m from the player)");
    }

    /// <summary>The Mech Command Pad's orders are its program's switches too (Stay is the pad's own: it parks).</summary>
    internal static void ProgFromPad(Entity npc, Humanoids.PadOrder order)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc && x.Ready && !x.Released);
        if (b == null) return;
        var p = b.Prog;
        switch (order)
        {
            case Humanoids.PadOrder.Follow: if (p.Defend) return; p.Defend = true; break;
            case Humanoids.PadOrder.Passive: if (!p.Weapons && !p.Attack) return; p.Weapons = false; p.Attack = false; break;
            case Humanoids.PadOrder.Defensive: if (p.Weapons && !p.Attack && p.Defend) return; p.Weapons = true; p.Attack = false; p.Defend = true; break;
            case Humanoids.PadOrder.Aggressive: if (p.Weapons && p.Attack) return; p.Weapons = true; p.Attack = true; break;
            default: return;
        }
        ProgKeep(b);
    }

    // ================= what the tab shows =================
    public sealed class ProgView
    {
        public int Id, JobTag; public string Name = "", Kind = "", Doing = "", Has = ""; public MechProgram Prog = new();
        public bool Brain, Piloted, Stays, Moves, Guns, Melee, Welder, Drill, Blades; public float Cargo = -1; public string BrainWhy;   // (Melee: a grinder; Blades: an Energy Blade)
        // its custom states (GridNpcCustom.cs), which of them plays now, its rig's clips by name, and its state of its own
        public CustomState[] Custom = Array.Empty<CustomState>(); public string CustomNow = "", State = "", Job = ""; public string[] Clips = Array.Empty<string>(); public string[] CustomClips = Array.Empty<string>();
        public bool Machine;   // a regular grid's (no NPC: its custom states play clips on its own motors; RigMachines.cs)
        public bool[] BrainOk = Array.Empty<bool>(); public int[] ScriptAt = Array.Empty<int>(); public bool[] ScriptDone = Array.Empty<bool>(); public bool ScriptOnly;   // its Mecha Brains: which work, each script's step
        // its blocks by name for conditions, its jobs' conditions now (1 holds, 0 not, -1 nothing to read, -2 unknown), its custom states' (GridNpcConditions.cs)
        public CondBlock[] CondBlocks = Array.Empty<CondBlock>(); public Dictionary<string, int> CondNow = new(); public int[] CustomCondNow = Array.Empty<int>();
        public PanelGrid[] Panel = Array.Empty<PanelGrid>();   // (its grids' blocks, for the tab's block list: GridNpcConditions.PanelOf)
    }

    static ProgView ProgViewOf(Body b)
    {
        var tools = b.GunArms.Concat(b.ToolArms).Where(a => !b.Detached[a.Shoulder]).SelectMany(a => a.Tools).Where(t => !b.Detached[t.Part] && Live(t.Block)).ToList();
        int guns = 0;
        try { guns = b.GunArms.Where(a => !b.Detached[a.Shoulder]).Sum(a => a.Weapons.Count) + b.BodyGuns.Count + b.Turrets.Count; } catch { }
        var has = new List<string>();
        if (guns > 0) has.Add($"{guns} gun(s)");
        foreach (var k in tools.Select(t => t.Kind).Distinct()) has.Add(k.ToString().ToLowerInvariant());
        if (b.GravityGuns.Count > 0) has.Add("gravity gun");
        if (HasBlade(b)) has.Add("energy blade");
        var view = new ProgView
        {
            Id = b.RigId, JobTag = b.JobTag, Name = b.Design.Name, Kind = KindOf(b), Prog = b.Prog.Clone(),
            Doing = b.Piloted ? "piloted" : NoBrain(b) ? "standing by (no working Mecha Brain)" : IsParked(b.Npc) ? "parked (told to stay)" : b.Doing,
            Has = has.Count > 0 ? string.Join(", ", has) : "no weapons or tools",
            Brain = !NoBrain(b), BrainWhy = b.BrainWhy, Piloted = b.Piloted, Stays = IsParked(b.Npc), Moves = !b.Static && !b.Legless,
            Guns = guns > 0, Melee = tools.Any(t => t.Kind == ArmToolKind.Grinder), Welder = tools.Any(t => t.Kind == ArmToolKind.Welder), Drill = tools.Any(t => t.Kind == ArmToolKind.Drill), Blades = HasBlade(b),
            Cargo = b.CargoFill,
            BrainOk = (bool[])b.BrainOk.Clone(), ScriptAt = (int[])b.ScriptAt.Clone(), ScriptDone = (bool[])b.ScriptDone.Clone(), ScriptOnly = b.ScriptOnly,
        };
        CustomViewOf(b, view);   // (its custom states: GridNpcCustom.cs)
        try
        {
            double now = ServerClock.Elapsed.TotalSeconds;
            view.CondBlocks = CondBlocksOf(b, b.Grids, now);
            view.Panel = PanelOf(b, b.Grids, now);
            foreach (var (job, c) in b.Prog.Conds ?? new()) if (c != null && c.IsSet()) view.CondNow[job] = CondState(b, b.Grids, b.Main, c, now);
            view.CustomCondNow = view.Custom.Select(c => c.Cond != null && c.Cond.IsSet() ? CondState(b, b.Grids, b.Main, c.Cond, now) : 1).ToArray();
        }
        catch { }
        return view;
    }

    // ================= what Humanoids.LeadAllies asks =================
    /// <summary>Any body's program by its NPC (null: no body: a soldier).</summary>
    internal static MechProgram ProgramOf(Entity npc) => Bodies.FirstOrDefault(x => x.Npc == npc && x.Ready && !x.Released)?.Act;

    /// <summary>May it fight, and has it what to fight with: its guns (weapon use), a grinder (tool use), an Energy Blade (melee)?</summary>
    internal static bool ProgFights(Entity npc)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc && x.Ready && !x.Released);
        if (b == null) return true;
        try { return (b.Act.Weapons && (b.GunArms.Count > 0 || b.BodyGuns.Count > 0 || b.Turrets.Count > 0)) || (b.Act.Tools && CanTool(b)) || (b.Act.Melee && HasBlade(b)); }
        catch { return b.Act.Weapons; }
    }

    internal static void NoteDoing(Entity npc, string doing)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc);
        if (b != null) { b.Doing = doing; b.DigAt = null; }   // (not at its gathering: its drill rests)
    }

    /// <summary>Is it at its gathering place with its drill to work now (told within the last second)?</summary>
    static bool Digging(Body b, double now) => b.DigAt.HasValue && now - b.DigSetAt < 1.0 && b.Act.Tools && !b.Parked && !b.Piloted;

    /// <summary>
    /// Has one of its jobs work for it now (repair, gather, patrol, in that order)? Then where it goes (goal), or that it
    /// stands where it is (stand), and whether it walks there (a patrol) or may run. False: none (it follows, or stays).
    /// </summary>
    internal static bool ProgramErrand(Session server, Entity npc, Vector3D pos, out Vector3D goal, out bool stand, out bool walk)
    {
        goal = pos; stand = false; walk = false;
        var b = Bodies.FirstOrDefault(x => x.Npc == npc && x.Ready && !x.Released);
        if (b == null) return false;
        var p = b.Act; double now = ServerClock.Elapsed.TotalSeconds;
        if (NoBrain(b) || b.Piloted) { b.DigAt = null; return false; }
        try
        {
            if (p.Repair && p.Tools && MendErrand(server, b, pos, now, out goal, out stand)) { b.DigAt = null; return true; }
            if (p.Gather && p.Tools && GatherErrand(server, b, pos, now, out goal, out stand)) return true;
            b.DigAt = null;
            if (p.Patrol && PatrolErrand(b, pos, now, out goal, out stand)) { walk = true; return true; }
        }
        catch (Exception e) { b.DigAt = null; if (!_progErrLogged) { _progErrLogged = true; ModLog.Error("grid npcs: a program's job", e); } }
        return false;
    }
    static bool _progErrLogged;

    /// <summary>Level distance (across the body's own up) between two places.</summary>
    static double Level(Body b, Vector3D a, Vector3D c)
    {
        var up = Vector3.Transform(Vector3.Up, b.Npc.Data.GetWorldTransform().Orientation);
        var d = (Vector3)(c - a);
        d -= up * Vector3.Dot(d, up);
        return d.Length();
    }

    // ---- repair ----
    static GunArm WelderArm(Body b) =>
        b.ToolArms.Concat(b.GunArms).FirstOrDefault(a => !b.Detached[a.Shoulder] && a.Tools.Any(t => t.Kind == ArmToolKind.Welder && !b.Detached[t.Part] && Live(t.Block)));

    /// <summary>
    /// Repair: the nearest damaged (or unfinished) block of a friendly grid within range is gone to (looked for every 4 s
    /// while it has none); within its welding arm's reach it stands, and its welder mends what is in its ball (ToolArmsTick).
    /// A block that isn't getting better for 45 s (out of reach, nothing in its conveyors to mend with) is passed over for
    /// two minutes.
    /// </summary>
    static bool MendErrand(Session server, Body b, Vector3D pos, double now, out Vector3D goal, out bool stand)
    {
        goal = pos; stand = false;
        var arm = WelderArm(b);
        if (arm == null) return false;
        if (b.MendBlock != null && (!Live(b.MendBlock) || !Damaged(b.MendBlock))) b.MendBlock = null;
        if (b.MendBlock == null)
        {
            if (now - b.MendPickAt < 4) return false;
            b.MendPickAt = now;
            foreach (var gone in b.MendSkip.Where(k => k.Value < now || !Live(k.Key)).Select(k => k.Key).ToList()) b.MendSkip.Remove(gone);
            b.MendBlock = FindDamaged(server, b, pos, MendRange);
            if (b.MendBlock == null) return false;
            b.MendSince = now; b.MendHealth = HealthOf(b.MendBlock);
            if (now - b.MendLoggedAt > 20)
            {
                b.MendLoggedAt = now;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' (repair) goes to a damaged block {(b.MendBlock.Data.GetWorldTransform().Position - pos).Length():0} m off to mend it with the welder on its {arm.Name}");
            }
        }
        Vector3D at;
        try { at = b.MendBlock.Data.GetWorldTransform().Position; } catch { b.MendBlock = null; return false; }
        float h = HealthOf(b.MendBlock);
        if (h > b.MendHealth + 1e-3f) { b.MendHealth = h; b.MendSince = now; }
        if (now - b.MendSince > 45) { b.MendSkip[b.MendBlock] = now + 120; b.MendBlock = null; return false; }
        b.Doing = "repairing";
        double d = (at - pos).Length();
        if (d <= MathF.Max(2.5f, arm.Reach * 0.8f)) { stand = true; return true; }
        goal = at;
        return true;
    }

    static float HealthOf(Entity blk)
    {
        var c = blk?.TryGet<CubeBlockComponent>();
        return c == null ? 0f : c.HealthIntegrity + c.BuildProgress;
    }

    static Entity FindDamaged(Session server, Body b, Vector3D pos, float range)
    {
        Entity best = null; double bd = range * (double)range;
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!Live(gr) || BodyGrids.Contains(gr) || GkGrids.Contains(gr)) continue;   // (GK's copy on the editor's stage: never)
            if ((gr.Data.GetWorldTransform().Position - pos).LengthSquared() > (range + 600.0) * (range + 600.0)) continue;
            if (!FriendlyGrid(server, b, gr)) continue;
            foreach (var blk in BlocksOf(gr))
            {
                if (!Damaged(blk) || b.MendSkip.ContainsKey(blk)) continue;
                double d = (blk.Data.GetWorldTransform().Position - pos).LengthSquared();
                if (d < bd) { bd = d; best = blk; }
            }
        }
        return best;
    }

    // ---- patrol ----
    /// <summary>Patrol: its points one after the other, round again (one point: its post, where it stands); a moment at
    /// each; a point it can't get to in two minutes is passed over.</summary>
    static bool PatrolErrand(Body b, Vector3D pos, double now, out Vector3D goal, out bool stand)
    {
        goal = pos; stand = false;
        var route = b.Act.Route;
        if (route == null || route.Count == 0) return false;
        if (b.RouteAt >= route.Count) b.RouteAt = 0;
        if (b.RouteLegAt < 0) b.RouteLegAt = now;
        var to = P(route[b.RouteAt]);
        float near = MathF.Max(4f, b.Design.Height * 0.5f);
        bool there = Level(b, pos, to) < near && Math.Abs((to - pos).Length()) < near + b.Design.Height + 6;
        if (there || now - b.RouteLegAt > 120)
        {
            if (route.Count == 1) { stand = there; goal = to; b.RouteLegAt = now; b.Doing = there ? "at its post" : "going to its post"; return true; }
            if (there && b.RouteWaitUntil < 0) b.RouteWaitUntil = now + 2.5;
            if (!there || now >= b.RouteWaitUntil)
            {
                b.RouteAt = (b.RouteAt + 1) % route.Count; b.RouteLegAt = now; b.RouteWaitUntil = -100;
                to = P(route[b.RouteAt]);
            }
            else { stand = true; b.Doing = $"patrolling (at point {b.RouteAt + 1} of {route.Count})"; return true; }
        }
        goal = to;
        b.Doing = $"patrolling (to point {b.RouteAt + 1} of {route.Count})";
        return true;
    }

    // ---- gather ----
    static (GunArm Arm, ArmTool Drill) DrillArm(Body b)
    {
        foreach (var a in b.ToolArms.Concat(b.GunArms))
        {
            if (b.Detached[a.Shoulder]) continue;
            var t = a.Tools.FirstOrDefault(x => x.Kind == ArmToolKind.Drill && !b.Detached[x.Part] && Live(x.Block));
            if (t != null) return (a, t);
        }
        return (null, null);
    }

    /// <summary>The inventories what its drill mines goes to: the drill's own and what its conveyors join it to.</summary>
    static List<InventoryComponent> DrillStores(ArmTool drill)
    {
        var list = new List<InventoryComponent>();
        foreach (var inv in BlockFill.AllComponents<InventoryComponent>(drill.Block))
        {
            if (!list.Contains(inv)) list.Add(inv);
            try { foreach (var rel in inv.GetAllRelatedInventories()) if (rel != null && !list.Contains(rel)) list.Add(rel); } catch { }
        }
        return list;
    }

    /// <summary>How full the drill's own inventories are (0..1; -1: none), and what is in them is noted as mined.</summary>
    static float CargoOf(Body b, ArmTool drill)
    {
        float max = 0, cur = 0; bool any = false;
        foreach (var inv in BlockFill.AllComponents<InventoryComponent>(drill.Block))
        {
            any = true;
            var m = inv.Mass;
            max += (float)m.Max; cur += (float)m.Current;
            var items = inv.Items;
            for (int i = 0; i < items.Length; i++) { try { var def = inv.GetItemDefinition(i); if (def != null) b.Mined.Add(def); } catch { } }
        }
        return !any || max <= 0 ? -1f : Math.Clamp(cur / max, 0f, 1f);
    }

    /// <summary>What it mined (in its drill's inventories and what they are joined to) moved into the inventories of the
    /// friendly grids' blocks within 15 m of its drop-off. How many stacks went; why none (null: some did).</summary>
    static int Unload(Session server, Body b, ArmTool drill, Vector3D dropAt, out string why)
    {
        why = null;
        // (its own only: docked, its conveyors are joined to the other grid's, whose containers are no part of what it carries)
        var from = DrillStores(drill).Where(inv => { try { var top = GearTop(inv.Entity); return top == null || BodyGrids.Contains(top); } catch { return true; } }).ToList();
        var to = new List<InventoryComponent>();
        // docked by a connector: the containers of what it is connected to, wherever they are on it (GridNpcConnectors.cs)
        bool docked = false;
        foreach (var c in b.Connectors)
        {
            if (!Live(c.Block) || !Connected(c.Comp)) continue;
            Entity root = null;
            try { root = c.Comp.GetConnectedRoot(); } catch { }
            if (root == null || !Live(root) || BodyGrids.Contains(root)) continue;
            docked = true;
            foreach (var blk in BlocksOf(root))
                foreach (var inv in BlockFill.AllComponents<InventoryComponent>(blk)) if (!to.Contains(inv) && !from.Contains(inv)) to.Add(inv);
        }
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!Live(gr) || BodyGrids.Contains(gr) || GkGrids.Contains(gr)) continue;   // (GK's copy on the editor's stage: never)
            if ((gr.Data.GetWorldTransform().Position - dropAt).LengthSquared() > 700.0 * 700.0 || !FriendlyGrid(server, b, gr)) continue;
            foreach (var blk in BlocksOf(gr))
            {
                if ((blk.Data.GetWorldTransform().Position - dropAt).LengthSquared() > 15.0 * 15.0) continue;
                foreach (var inv in BlockFill.AllComponents<InventoryComponent>(blk)) if (!to.Contains(inv) && !from.Contains(inv)) to.Add(inv);
            }
        }
        if (to.Count == 0) { why = docked ? "what it is docked to has no container" : "no container of yours within 15 m of its drop-off"; return 0; }
        // (the roomiest first: cargo containers before a block's small own inventory)
        to = to.OrderByDescending(i => (float)i.Mass.Max - (float)i.Mass.Current).ToList();
        int moved = 0;
        foreach (var src in from)
        {
            for (int i = src.Items.Length - 1; i >= 0; i--)
            {
                ItemDefinition def;
                try { def = src.GetItemDefinition(i); } catch { continue; }
                if (def == null || !b.Mined.Contains(def)) continue;   // (only what its drill brought in: not its ammo, not what it mends with)
                foreach (var dst in to)
                {
                    try { if (src.TransferByIdx(dst, i, null, null, true) > FixedPoint.Zero) { moved++; break; } } catch { }
                }
            }
        }
        if (moved == 0) why = docked ? "the containers of what it is docked to have no room for it (or take none of it)" : "the containers at its drop-off have no room for it (or take none of it)";
        return moved;
    }

    /// <summary>
    /// Gather (a drill on an arm, tool use on): out to its gathering place, where it stands off a little and its drill arm
    /// works the ground at a point that goes round the place and down (DigAt: ToolArmsTick aims the arm, DriveTool runs
    /// the drill); full (or nothing more coming for a minute and a half, with something aboard), back to its drop-off,
    /// where what it mined goes into the containers there; then out again.
    /// </summary>
    static bool GatherErrand(Session server, Body b, Vector3D pos, double now, out Vector3D goal, out bool stand)
    {
        goal = pos; stand = false;
        var p = b.Act;
        var (arm, drill) = DrillArm(b);
        if (drill == null) { b.DigAt = null; b.GatherWhy = "no drill on an arm"; return false; }
        if (p.Site == null) { b.DigAt = null; b.GatherWhy = "no gathering place set"; return false; }
        b.GatherWhy = null;
        if (now - b.CargoAt > 1)
        {
            b.CargoAt = now;
            float fill = CargoOf(b, drill);
            if (fill > b.CargoSeen + 0.002f) b.DigGainAt = now;
            b.CargoSeen = fill; b.CargoFill = fill;
        }
        var site = P(p.Site);
        if (b.Hauling == GatherPhase.Back)
        {
            b.DigAt = null;
            if (p.Drop == null) { stand = true; b.Doing = "full: no drop-off set"; return true; }
            var dropAt = P(p.Drop);
            // a connector on it, and a free one of yours by its drop-off: it lines up with it and docks there first, and what
            // it mined goes through the connection (GridNpcConnectors.cs); else the containers within 15 m of its drop-off
            var dock = DropDockStep(server, b, pos, dropAt, now, out var dockGoal);
            if (dock == DockStep.Walk) { goal = dockGoal; b.Doing = "going to dock at its drop-off"; return true; }
            if (dock == DockStep.Line) { stand = true; b.Doing = "docking at its drop-off"; return true; }
            if (dock == DockStep.None && Level(b, pos, dropAt) > MathF.Max(5f, b.Design.Height * 0.6f)) { goal = dropAt; b.Doing = "bringing what it gathered to its drop-off"; return true; }
            stand = true;
            if (now - b.UnloadAt > 1.5)
            {
                b.UnloadAt = now;
                int moved = Unload(server, b, drill, dropAt, out string why);
                float left = CargoOf(b, drill);
                b.CargoSeen = left; b.CargoFill = left;
                if (moved > 0) { b.UnloadStuckAt = -100; b.Doing = dock == DockStep.Docked ? "unloading through its connector" : "unloading at its drop-off"; }
                else
                {
                    if (b.UnloadStuckAt < 0) b.UnloadStuckAt = now;
                    b.Doing = left > 0.05f ? $"at its drop-off: {why}" : "unloaded";
                }
                if (left <= 0.05f || (moved == 0 && now - b.UnloadStuckAt > 20 && left < 0.9f))
                {
                    b.Hauling = GatherPhase.Out; b.DigGainAt = now; b.UnloadStuckAt = -100;
                    DropDockEnd(b);   // (docked: it undocks, and goes out once nothing holds it)
                    if (now - b.GatherLoggedAt > 20) { b.GatherLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' (gather) has unloaded at its drop-off ({left * 100:0}% left aboard{(why != null ? ": " + why : "")}): back to its gathering place"); }
                }
            }
            return true;
        }
        // out: full, or dug out with something aboard: back
        bool dugOut = b.DigAt.HasValue && now - b.DigGainAt > 90;
        if (b.CargoFill >= 0.92f || (dugOut && b.CargoFill > 0.05f))
        {
            b.Hauling = GatherPhase.Back; b.DigAt = null; b.UnloadStuckAt = -100;
            if (now - b.GatherLoggedAt > 20) { b.GatherLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' (gather) is {(b.CargoFill >= 0.92f ? "full" : "getting no more there")} ({b.CargoFill * 100:0}% aboard): to its drop-off"); }
            return true;
        }
        float off = MathF.Max(2f, arm.Reach * 0.6f);
        double d = Level(b, pos, site);
        if (d > off + 2.5 || (site - pos).Length() > off + b.Design.Height + 8)
        {
            b.DigAt = null; b.DigGainAt = now;
            var to = (Vector3)(site - pos);
            goal = d > 0.5 ? site - (Vector3D)(Vector3.Normalize(to) * off) : site;
            b.Doing = "going to its gathering place";
            return true;
        }
        // there: its drill works the ground, the point going round the place and down a step every 3 s
        stand = true;
        if (!b.DigAt.HasValue) { b.DigGainAt = now; b.DigStepAt = now; }
        if (now - b.DigStepAt > 3) { b.DigStepAt = now; b.DigStep = (b.DigStep + 1) % 80; }
        var up = Vector3.Transform(Vector3.Up, b.Npc.Data.GetWorldTransform().Orientation);
        var side = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var fwd = Vector3.Cross(side, up);
        float ang = b.DigStep * 2.39996f, rad = MathF.Min(1.6f, 0.35f * MathF.Sqrt(b.DigStep)), deep = MathF.Min(2.5f, 0.12f * b.DigStep);
        b.DigAt = site + (Vector3D)((side * MathF.Cos(ang) + fwd * MathF.Sin(ang)) * rad - up * deep);
        b.DigSetAt = now;
        b.Doing = dugOut ? "gathering (nothing more comes up here: set a new place)" : $"gathering ({MathF.Max(0, b.CargoFill) * 100:0}% full)";
        return true;
    }
}
