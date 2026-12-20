using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A custom state: a state of the player's own on a mech or robot, beside the ones it has by itself (idle, walk, ...).
/// It has a name, a clip (its own, made in Grid Rigging under that name, or another clip of the mech's), the conditions
/// under which it plays (all that are set must hold), and the jobs it switches on or off while it plays (its program's
/// switches, as the Grid Programming tab has them; one left alone stays as the program has it). It may act as one of
/// the mech's own states: while it plays the mech moves as that state does (walks, runs, backs, strafes, turns, lifts
/// off to hover), and is animated as that state unless it has a clip of its own. A regular grid (no NPC) has custom
/// states too, kept with its clips (RigMachines.cs): its own state is read from how it moves (idle, walk, run, back,
/// the strafes, the turns, fly), and a custom state whose conditions hold plays its clip on the grid's own motors,
/// looping, as a clip of its state's name does; it never becomes an NPC for that.
/// </summary>
public sealed class CustomState
{
    public string Name = "";
    public bool On = true;
    public string Clip = "";            // another clip of the rig it plays ("": its own, kept under its name)
    public float Speed = 1f;            // how fast its clip plays (1: as made)
    public string As = "";              // the mech's own state it acts as while it plays ("": none): walk, run, fly, ... (CustomActs)
    // when it plays (every one that is set must hold)
    public string Base = "";            // while the mech is in this state of its own ("": any)
    public string Job = "";             // while its job is ("": any): attack, defend, follow, repair, gather, patrol, stay, standby
    public float Damage;                // it has taken at least this much damage (%; 0: any)
    public float SpeedMin, SpeedMax;    // it moves at least / at most this fast (m/s; 0: no bound)
    public int Target;                  // 0 any, 1 it has a target, 2 it has none
    public float Near;                  // its target is within this far (m; 0: any distance)
    public int Pilot;                   // 0 any, 1 a pilot aboard, 2 none
    public float Hold;                  // once begun, it plays at least this long (s)
    // its jobs while it plays: a switch (weapons, tools, flight, attack, defend, repair, gather, patrol) -> on or off
    public Dictionary<string, bool> Jobs = new();
    // A saved program (Grid Programming) it runs while it plays ("": none: a mech's own program; a regular grid nothing
    // but its own switches): its switches in place of the program's, the state's own Jobs set over them
    public string Program = "";
    // A condition as the game's Event Controller has one (GridNpcConditions.cs): it plays only while it holds
    public GridCondition Cond;

    public CustomState Clone() => new()
    {
        Name = Name ?? "", On = On, Clip = Clip ?? "", Speed = Speed, As = As ?? "", Base = Base ?? "", Job = Job ?? "", Damage = Damage, SpeedMin = SpeedMin, SpeedMax = SpeedMax,
        Target = Target, Near = Near, Pilot = Pilot, Hold = Hold, Jobs = new(Jobs ?? new()), Program = Program ?? "", Cond = Cond?.Clone(),
    };
}

public static partial class GridNpc
{
    /// <summary>The switches a custom state may set, the jobs it may wait on, and the states of its own a mech may be in.</summary>
    public static readonly string[] CustomSwitches = { "weapons", "flight", "tools", "melee", "attack", "defend", "repair", "gather", "patrol" };
    public static readonly string[] CustomJobs = { "attack", "defend", "follow", "repair", "gather", "patrol", "stay", "standby" };
    public static readonly string[] CustomBases = { "idle", "walk", "run", "back", "strafe_left", "strafe_right", "turn_left", "turn_right", "fly", "parked" };
    /// <summary>The states a custom state may act as (it moves the mech as that state does).</summary>
    public static readonly string[] CustomActs = { "idle", "walk", "run", "back", "strafe_left", "strafe_right", "turn_left", "turn_right", "fly", "parked" };
    /// <summary>The switches a regular grid's custom state may set: what a grid with no NPC can do of a program (GridNpcMachineProg.cs).</summary>
    public static readonly string[] MachineSwitches = { "weapons", "tools", "attack", "defend" };
    public const int CustomMax = 24;

    sealed partial class Body
    {
        public CustomState CustomNow;           // the custom state that plays now (null: none)
        public double CustomSince = -100;
        public MechProgram CustomProg;          // its program with that state's jobs set (null: its program as it is)
        public string CustomLogged, CustomNoBrainLogged, CustomProgMissing;
        public bool CustomDriving, CustomFly;   // a custom state acting as a state moves it now (its AI resting); as fly (UpdateFlight)
        public Vector3D? CustomFlyAt;           // where it hovers for that
    }

    /// <summary>
    /// Each body tick, after its pilot: a custom state acting as one of its own states moves it as that state would:
    /// walk, run, back and the strafes steer its legs as a pilot's keys do (its AI resting meanwhile), the turns turn it
    /// on the spot, fly lifts it to hover 4 m up, idle and parked hold it still. Not while a pilot drives it, and only
    /// with a working Mecha Brain (the player's mechs act on their own only with one). Over, its AI takes over again.
    /// </summary>
    static void CustomDrive(Session server, Body b, double now)
    {
        string act = b.CustomNow?.As ?? "";
        bool want = act.Length > 0 && !b.Piloted && b.Ready && !b.Released && !b.Held && !b.RigHold && !b.Legless;
        if (want && NoBrain(b))
        {
            if (b.CustomNoBrainLogged != b.CustomNow.Name)
            {
                b.CustomNoBrainLogged = b.CustomNow.Name;
                ModLog.Write($"grid npcs: a '{b.Design.Name}''s custom state '{b.CustomNow.Name}' would act as {act}, but it has no working Mecha Brain: it only plays its animation");
                Notices.Enqueue($"'{Hud.Name(b.Design.Name)}': '{Hud.Name(b.CustomNow.Name)}' needs a Mecha Brain to move it");
            }
            want = false;
        }
        if (!want) { if (b.CustomDriving) CustomDriveEnd(b, "its custom state is over"); return; }
        if (!b.CustomDriving)
        {
            b.CustomDriving = true;
            try { Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc)?.Stop(); } catch { }
            try { b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>()?.Stop(); } catch { }
            b.Target = null; b.TargetBlock = null;
            ModLog.Write($"grid npcs: a '{b.Design.Name}''s custom state '{b.CustomNow.Name}' acts as {act}: it moves as that state does (its own AI rests meanwhile)");
        }
        var at = b.Npc.Data.GetWorldTransform();
        b.Target = null; b.TargetBlock = null;   // (it makes its state's moves: nothing it was fighting steers it meanwhile)
        if (b.BackingOff) EndBackOff(b, now, "a custom state moves it", 1.0);
        if (b.ClosingIn) EndCloseIn(b, now, "a custom state moves it", 1.0);
        b.CustomFly = act == "fly";
        if (b.CustomFly)
        {
            if (!b.CustomFlyAt.HasValue)
            {
                var pg = FeltGravity(server, b, at.Position);
                var up = pg.LengthSquared() > 0.0025f ? -Vector3.Normalize(pg) : Vector3.Transform(Vector3.Up, at.Orientation);
                b.CustomFlyAt = (b.Flying ? b.FlyPos : at.Position) + (Vector3D)(up * 1.5f);   // (it hovers 2.5 m over its goal: about 4 m up)
            }
            b.FlyGoal = b.CustomFlyAt; b.FlyGoalT = now; b.FlyGoalLand = false;   // (it takes off and hovers there: UpdateFlight)
            return;
        }
        b.CustomFlyAt = null;
        if (b.Flying) return;   // (it comes down first: in the air with nowhere to go it lands, UpdateFlight)
        var stick = Vector3.Zero; float yaw = 0f;
        float size = Math.Max(1f, b.Design.Height / 1.8f);
        float perTick = MathF.Max(0.5f, 1.4f / MathF.Sqrt(size)) / 60f;   // (as a pilot turns it: ~35 degrees a second for a 9 m body)
        switch (act)
        {
            case "walk": stick = new Vector3(0, 0, -b.WalkStick); break;
            case "run": stick = new Vector3(0, 0, -b.SprintStick); break;
            case "back": stick = new Vector3(0, 0, b.WalkStick); break;
            case "strafe_left": stick = new Vector3(-b.WalkStick, 0, 0); break;
            case "strafe_right": stick = new Vector3(b.WalkStick, 0, 0); break;
            case "turn_left": yaw = -perTick; break;
            case "turn_right": yaw = perTick; break;
        }
        b.PilotRun = act == "run";
        try { b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData { Movement = stick, Rotation = new Vector3(0, yaw, 0) }); } catch { }
    }

    static void CustomDriveEnd(Body b, string why)
    {
        b.CustomDriving = false; b.CustomFly = false; b.CustomFlyAt = null; b.PilotRun = false;
        try { b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData()); } catch { }
        try { b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>()?.Stop(); } catch { }
        if (b.Piloted) return;   // (its pilot has it: the pilot leaving wakes its AI)
        if (b.Flying) b.AiStoppedForFlight = true;
        else if (!b.Held && !NoBrain(b)) try { var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc); if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI after a custom state", e); }
        b.TargetFrame = -1000;
        ModLog.Write($"grid npcs: a '{b.Design.Name}' moved by its custom state no more ({why}): {(b.Flying ? "it comes down, then its own AI takes over again" : "its own AI takes over again")}");
    }

    /// <summary>What a body is doing, as one of CustomJobs ("": none of them).</summary>
    static string CustomJobOf(Body b)
    {
        string d = b.Doing ?? "";
        if (d.Length == 0) return "";
        if (d.StartsWith("attacking", StringComparison.Ordinal)) return "attack";
        if (d.StartsWith("defending", StringComparison.Ordinal)) return "defend";
        if (d.StartsWith("following", StringComparison.Ordinal)) return "follow";
        if (d.StartsWith("repairing", StringComparison.Ordinal)) return "repair";
        if (d.StartsWith("staying", StringComparison.Ordinal)) return "stay";
        if (d.StartsWith("standing by", StringComparison.Ordinal)) return "standby";
        if (d.StartsWith("patrolling", StringComparison.Ordinal) || d.Contains("its post", StringComparison.Ordinal)) return "patrol";
        if (d.Contains("gather", StringComparison.Ordinal) || d.Contains("drop-off", StringComparison.Ordinal) || d.StartsWith("unload", StringComparison.Ordinal) || d.StartsWith("full", StringComparison.Ordinal)) return "gather";
        return "";
    }

    static bool CustomHolds(Body b, CustomState c, string state, double now)
    {
        if (!c.On) return false;
        // (one acting as a state, and playing: its own state and speed are what its moves make them, so those two
        // conditions are the trigger it began on, not read again: "while idle, walk" would end itself at its first step)
        bool acting = !string.IsNullOrEmpty(c.As) && ReferenceEquals(c, b.CustomNow);
        if (!string.IsNullOrEmpty(c.Base) && !acting)
        {
            // (fly: any of its flight states; run falls under run only)
            bool same = c.Base == state || (c.Base == "fly" && (state == "fly" || RigIsFlySub(state)));
            if (!same) return false;
        }
        if (!string.IsNullOrEmpty(c.Job) && CustomJobOf(b) != c.Job) return false;
        if (c.Damage > 0f && RigDamageOf(b) < c.Damage) return false;
        float speed = (float)b.Speed;
        if (c.SpeedMin > 0f && speed < c.SpeedMin && !acting) return false;
        if (c.SpeedMax > 0f && speed > c.SpeedMax && !acting) return false;
        bool target = b.Target != null && Live(b.Target);
        if (c.Target == 1 && !target) return false;
        if (c.Target == 2 && target) return false;
        if (c.Near > 0f)
        {
            if (!target) return false;
            try { if ((b.Target.Data.GetWorldTransform().Position - b.LastAt.Position).Length() > c.Near) return false; } catch { return false; }
        }
        if (c.Pilot == 1 && !b.Piloted) return false;
        if (c.Pilot == 2 && b.Piloted) return false;
        if (!CustomCondOk(b, b.Grids, b.Main, c)) return false;
        return true;
    }

    /// <summary>
    /// Each body tick (UpdateRig): the custom state that plays now, the first in its rig's list whose conditions hold
    /// (the one playing stays for its own least time), and its program with that state's jobs set. None while the editor
    /// plays a state on it or holds it, or a script plays one.
    /// </summary>
    static CustomState CustomTick(Body b, Rig rig, string state, double now)
    {
        CustomState pick = null;
        var list = rig?.Custom;
        bool may = b.RigDemo == null && b.RigEdit == null && !(b.ScriptAnim != null && !b.Piloted) && !b.Legless;
        // (a Mecha Relay on it detecting something: the state it names plays, whatever that state's own conditions say:
        // GridNpcRelay.cs)
        var relayed = may && b.RelayState != null ? CustomNamed(rig, b.RelayState) : null;
        if (may && b.RelayState != null && relayed == null && b.RelayMissing != b.RelayState)
        {
            b.RelayMissing = b.RelayState;
            ModLog.Write($"mecha relay: '{b.RelayFrom}' names the custom state '{b.RelayState}', which '{b.Design.Name}' hasn't: its own states play");
        }
        if (relayed != null) pick = relayed;
        else if (list != null && list.Count > 0 && may)
        {
            var had = b.CustomNow;
            // (the one playing: for its least time, while it is still in the list and on)
            if (had != null && had.Hold > 0f && now - b.CustomSince < had.Hold && list.Contains(had) && had.On) pick = had;
            else
                foreach (var c in list)
                    if (c != null && CustomHolds(b, c, state, now)) { pick = c; break; }
        }
        if (!ReferenceEquals(pick, b.CustomNow))
        {
            // (the same state, its rig stored anew: it plays on)
            if (pick == null || b.CustomNow == null || pick.Name != b.CustomNow.Name) b.CustomSince = now;
            b.CustomNow = pick;
            if (pick != null && b.CustomLogged != pick.Name)
            {
                b.CustomLogged = pick.Name;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' plays its custom state '{pick.Name}' ({CustomSaid(pick)})");
            }
        }
        // its jobs while it plays: its program's switches (or those of the saved program it runs: Grid Programming) with
        // the state's own set over them; its places and Mecha Brain scripts stay its program's
        // (a relay's program in place of the state's: the state's own jobs still set over it)
        var relayRuns = may ? RelaySaved(b) : null;
        var runs = relayRuns ?? (pick != null && !string.IsNullOrEmpty(pick.Program) ? SavedProgram(pick.Program) : null);
        if (pick != null && runs == null && !string.IsNullOrEmpty(pick.Program) && b.CustomProgMissing != pick.Program)
        {
            b.CustomProgMissing = pick.Program;
            ModLog.Write($"grid npcs: a '{b.Design.Name}''s custom state '{pick.Name}' runs '{pick.Program}', which is no saved program now: its own program runs");
        }
        if ((pick != null && pick.Jobs != null && pick.Jobs.Count > 0) || runs != null)
        {
            var from = b.ScriptOnly && b.ScriptProg != null ? b.ScriptProg : b.Prog;
            var p = b.CustomProg ??= new MechProgram();
            if (runs != null) { p.Weapons = runs.Weapons; p.Tools = runs.Tools; p.Melee = runs.Melee; p.Flight = runs.Flight; p.Attack = runs.Attack; p.Defend = runs.Defend; p.Repair = runs.Repair; p.Gather = runs.Gather; p.Patrol = runs.Patrol; }
            else { p.Weapons = from.Weapons; p.Tools = from.Tools; p.Melee = from.Melee; p.Flight = from.Flight; p.Attack = from.Attack; p.Defend = from.Defend; p.Repair = from.Repair; p.Gather = from.Gather; p.Patrol = from.Patrol; }
            p.Route = from.Route; p.Site = from.Site; p.Drop = from.Drop; p.Slots = from.Slots;
            p.Conds = runs != null ? runs.Conds ?? new() : from.Conds;   // (its jobs' conditions: the program's it runs)
            foreach (var (what, on) in pick?.Jobs ?? new Dictionary<string, bool>())
                switch (what)
                {
                    case "weapons": p.Weapons = on; break;
                    case "flight": p.Flight = on; break;
                    case "tools": p.Tools = on; break;
                    case "melee": p.Melee = on; break;
                    case "attack": p.Attack = on; break;
                    case "defend": p.Defend = on; break;
                    case "repair": p.Repair = on; break;
                    case "gather": p.Gather = on; break;
                    case "patrol": p.Patrol = on; break;
                }
        }
        else b.CustomProg = null;
        return pick;
    }

    /// <summary>A custom state's clip in a rig: the other clip it names, else its own (kept under its name).</summary>
    static RigClip CustomClip(Rig rig, CustomState c, out string name)
    {
        name = "";
        if (rig == null || c == null) return null;
        if (!string.IsNullOrEmpty(c.Clip) && rig.Clips.TryGetValue(c.Clip, out var other) && other.T.Count > 0) { name = c.Clip; return other; }
        if (rig.States.TryGetValue(c.Name, out var n) && !string.IsNullOrEmpty(n) && rig.Clips.TryGetValue(n, out var own) && own.T.Count > 0) { name = n; return own; }
        return null;
    }

    static CustomState CustomNamed(Rig rig, string name) =>
        rig?.Custom == null || string.IsNullOrEmpty(name) ? null : rig.Custom.FirstOrDefault(c => c != null && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A custom state told in a line: when it plays, and its jobs.</summary>
    public static string CustomSaid(CustomState c)
    {
        var when = new List<string>();
        if (!string.IsNullOrEmpty(c.As)) when.Add($"acts as {c.As.Replace('_', ' ')}");
        if (!string.IsNullOrEmpty(c.Base)) when.Add($"while {c.Base.Replace('_', ' ')}");
        if (!string.IsNullOrEmpty(c.Job)) when.Add($"job {c.Job}");
        if (c.Damage > 0f) when.Add($"damage {c.Damage:0}%+");
        if (c.SpeedMin > 0f) when.Add($"speed {c.SpeedMin:0.#}+ m/s");
        if (c.SpeedMax > 0f) when.Add($"speed up to {c.SpeedMax:0.#} m/s");
        if (c.Target == 1) when.Add("a target"); else if (c.Target == 2) when.Add("no target");
        if (c.Near > 0f) when.Add($"target within {c.Near:0} m");
        if (c.Pilot == 1) when.Add("piloted"); else if (c.Pilot == 2) when.Add("no pilot");
        if (c.Cond != null && c.Cond.IsSet()) when.Add(CondSaid(c.Cond));
        string jobs = c.Jobs == null || c.Jobs.Count == 0 ? "" : "; jobs: " + string.Join(", ", c.Jobs.Select(kv => $"{kv.Key} {(kv.Value ? "on" : "off")}"));
        string runs = string.IsNullOrEmpty(c.Program) ? "" : $"; runs '{c.Program}'";
        return (when.Count == 0 ? "always" : string.Join(", ", when)) + runs + jobs;
    }

    internal static bool CustomNameOk(string name) =>   // (the editor's Add State asks it too: RigViewMStates.cs)
        !string.IsNullOrWhiteSpace(name) && name.Length <= 24 && Array.IndexOf(RigStates, name.Trim().ToLowerInvariant().Replace(' ', '_')) < 0
        && name.All(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-');

    /// <summary>
    /// A copy of a rig that is behind on its custom states (the editor's, made before the Custom States tab changed them)
    /// brought up to another's: the list is the other's; a state gone from the list loses its place and its own clip, one
    /// new to the copy (made or renamed in the tab) gets its place and its own clip as the other has them.
    /// </summary>
    internal static void CustomMerge(Rig into, Rig from, bool clone = false)
    {
        if (into == null || from == null) return;
        into.States ??= new(); into.Clips ??= new();
        var cur = (from.Custom ?? new()).Where(c => c != null).ToList();
        var names = new HashSet<string>(cur.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var had = new HashSet<string>((into.Custom ?? new()).Where(c => c != null).Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var gone in (into.Custom ?? new()).Where(c => c != null && !names.Contains(c.Name)).Select(c => c.Name).ToList())
        {
            if (Array.IndexOf(RigStates, gone) >= 0 || !into.States.TryGetValue(gone, out var cn)) continue;
            into.States.Remove(gone);
            bool used = cn == null || into.States.Values.Contains(cn) || cur.Any(c => c.Clip == cn)
                || (into.Rules != null && into.Rules.Values.Any(rs => rs != null && rs.Any(r => r != null && r.Clip == cn)));
            if (!used) into.Clips.Remove(cn);
        }
        foreach (var c in cur)
        {
            // (one the copy knew already: its place and clip are as the copy has them, taken off it there too)
            if (had.Contains(c.Name) || into.States.ContainsKey(c.Name) || from.States == null || !from.States.TryGetValue(c.Name, out var cn) || cn == null) continue;
            into.States[c.Name] = cn;
            if (!into.Clips.ContainsKey(cn) && from.Clips != null && from.Clips.TryGetValue(cn, out var clip)) into.Clips[cn] = clone ? clip.Clone() : clip;
        }
        into.Custom = clone ? cur.Select(c => c.Clone()).ToList() : cur;
        into.CustomRev = from.CustomRev;
    }

    /// <summary>The Custom States tab's view of a regular grid (RigMachines.cs): its custom states, its clips, its
    /// state read from how it moves.</summary>
    static ProgView MachineProgViewOf(Machine m)
    {
        var v = new ProgView { Id = m.Id, Name = m.Name, Kind = "regular grid", Machine = true, State = m.State ?? "idle", CustomNow = m.CustomNow?.Name ?? "" };
        try { if (m.ArmsAt < 0) MachineArms(m, ServerClock.Elapsed.TotalSeconds); v.Has = MachineHas(m); } catch { }   // (its guns and tools: GridNpcMachineProg.cs)
        try
        {
            var rig = MachineRigOf(m.Name);
            if (rig == null) return v;
            v.Custom = (rig.Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToArray();
            v.Clips = rig.Clips.Where(k => k.Value != null && k.Value.T.Count > 0).Select(k => k.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
            v.CustomClips = v.Custom.Select(c => rig.States.TryGetValue(c.Name, out var n) && n != null && rig.Clips.TryGetValue(n, out var own) && own.T.Count > 0 ? $"{own.T.Count} key(s), {own.Length:0.##} s" : "").ToArray();
            double now = ServerClock.Elapsed.TotalSeconds;
            v.CondBlocks = CondBlocksOf(m, m.Grids, now);
            v.Panel = PanelOf(m, m.Grids, now);
            v.CustomCondNow = v.Custom.Select(c => c.Cond != null && c.Cond.IsSet() ? CondState(m, m.Grids, m.Main, c.Cond, now) : 1).ToArray();
        }
        catch { }
        return v;
    }

    /// <summary>The Custom States tab's view of a body (with its program's: ProgViewOf).</summary>
    static void CustomViewOf(Body b, ProgView v)
    {
        try
        {
            var rig = RigOf(b);
            v.State = RigStateOf(b); v.Job = CustomJobOf(b); v.CustomNow = b.CustomNow?.Name ?? "";
            if (rig == null) return;
            v.Custom = (rig.Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToArray();
            v.Clips = rig.Clips.Where(k => k.Value != null && k.Value.T.Count > 0).Select(k => k.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
            // (each custom state's own clip, by its place in the list: "" none yet)
            v.CustomClips = v.Custom.Select(c => rig.States.TryGetValue(c.Name, out var n) && n != null && rig.Clips.TryGetValue(n, out var own) && own.T.Count > 0 ? $"{own.T.Count} key(s), {own.Length:0.##} s" : "").ToArray();
        }
        catch { }
    }

    // ================= the tab's commands (simulation thread) =================
    /// <summary>A saved program renamed in Grid Programming: the custom states that run it (every mech's, robot's and
    /// regular grid's) run it under its new name.</summary>
    internal static void ProgRenamedInStates(string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return;
        int n = 0;
        static bool Runs(CustomState c, string name) => c != null && name.Equals(c.Program, StringComparison.OrdinalIgnoreCase);
        foreach (var (key, rig) in Rigs.ToArray())
        {
            if (rig?.Custom == null || !rig.Custom.Any(c => Runs(c, from))) continue;
            var copy = rig.Clone();
            foreach (var c in copy.Custom) if (Runs(c, from)) { c.Program = to; n++; }
            copy.CustomRev++;
            RigStore(key, copy);
        }
        foreach (var (key, rig) in MachineRigs.ToArray())
        {
            if (rig?.Custom == null || !rig.Custom.Any(c => Runs(c, from))) continue;
            var copy = rig.Clone();
            foreach (var c in copy.Custom) if (Runs(c, from)) { c.Program = to; n++; }
            copy.CustomRev++;
            MachineStore(key, copy);
        }
        SavedProgCache.Clear();
        if (n > 0) ModLog.Write($"grid npcs: {n} custom state(s) run the saved program '{from}' under its new name '{to}'");
    }

    /// <summary>
    /// A body's custom states replaced by the tab's list (its rig stored anew, never changed where it is: the editor may
    /// be reading it). One taken out of the list loses its own clip with it; renamed (from -> to), its own clip goes with it.
    /// </summary>
    internal static void CustomPut(int id, List<CustomState> list, string renamedFrom = null, string renamedTo = null)
    {
        if (list == null) return;
        var b = ProgBody(id);
        var m = b == null ? Machines.FirstOrDefault(x => x.Id == id) : null;
        if (b == null && m == null) return;
        string name = b != null ? RigNameOf(b) : m.Name;
        try
        {
            var rig = (b != null ? RigOf(name) ?? RigOf(b) : MachineRigOf(name))?.Clone() ?? new Rig();
            rig.Clips ??= new(); rig.States ??= new(); rig.Speeds ??= new();
            var clean = CustomApply(rig, list, renamedFrom, renamedTo, machine: m != null);
            if (b != null) { RigStore(name, rig); RigNows.Remove(b.RestM); }
            else MachineStore(name, rig);
            ModLog.Write($"grid npcs: '{name}'{(m != null ? " (a regular grid)" : "")} has {clean.Count} custom state(s): {string.Join("; ", clean.Select(c => $"{c.Name}{(c.On ? "" : " (off)")}: {CustomSaid(c)}"))}");
        }
        catch (Exception e) { ModLog.Error($"grid npcs: keeping '{name}''s custom states", e); }
    }

    /// <summary>A saved clip (the editor's library, RigClips.cs) put on a mech or regular grid as one of its custom
    /// states' own clip: its channels under this one's names for the same parts (the same name, else the same last
    /// name), the rest left out. Done from the Custom States tab.</summary>
    internal static void CustomTakeSaved(int id, string state, RigClip clip)
    {
        var b = ProgBody(id);
        var m = b == null ? Machines.FirstOrDefault(x => x.Id == id) : null;
        if ((b == null && m == null) || clip == null || clip.T == null || clip.T.Count == 0 || string.IsNullOrEmpty(state)) return;
        string name = b != null ? RigNameOf(b) : m.Name;
        try
        {
            var rig = (b != null ? RigOf(name) ?? RigOf(b) : MachineRigOf(name))?.Clone() ?? new Rig();
            rig.Clips ??= new(); rig.States ??= new(); rig.Speeds ??= new();
            if (rig.Custom == null || !rig.Custom.Any(c => c != null && c.Name == state)) { ModLog.Write($"grid npcs: '{name}' has no custom state '{state}' to give a saved clip to"); return; }
            string[] keys = b != null ? RigKeys(b.Parts) : m.Keys;
            var byTail = keys.Where(k => !string.IsNullOrEmpty(k)).GroupBy(k => k.Split('/').Last()).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
            var fitted = new RigClip { Length = clip.Length, Loop = clip.Loop, LoopFrom = clip.LoopFrom, LoopTo = clip.LoopTo, T = new List<float>(clip.T), Loose = new List<bool>(clip.Loose ?? new()) };
            int matched = 0, total = 0;
            foreach (var (key, vals) in clip.Ch)
            {
                if (Array.IndexOf(RigRoot, key) >= 0) { if (b != null) fitted.Ch[key] = new List<float>(vals); continue; }
                total++;
                string to = keys.Contains(key) ? key : byTail.TryGetValue(key.Split('/').Last(), out var t) ? t : null;
                if (to == null || fitted.Ch.ContainsKey(to)) continue;
                fitted.Ch[to] = new List<float>(vals); matched++;
            }
            if (matched == 0 && total > 0)
            {
                ModLog.Write($"grid npcs: a saved clip fits none of '{name}''s parts (its parts are named differently): not put on '{state}'");
                Notices.Enqueue($"That saved clip fits none of '{Hud.Name(name)}''s parts");
                return;
            }
            rig.Clips[state] = fitted; rig.States[state] = state; rig.CustomRev++;
            if (b != null) { RigStore(name, rig); RigNows.Remove(b.RestM); }
            else MachineStore(name, rig);
            ModLog.Write($"grid npcs: a saved clip is '{name}''s custom state '{state}''s own now ({matched} of {total} part(s) matched, {fitted.T.Count} key(s), {fitted.Length:0.##} s)");
            Notices.Enqueue($"'{Hud.Name(state)}' has its clip ({matched} part(s) matched)");
        }
        catch (Exception e) { ModLog.Error($"grid npcs: giving '{name}''s custom state '{state}' a saved clip", e); }
    }

    /// <summary>The tab's list taken into a rig (a body's or a regular grid's): each state cleaned, one renamed keeping
    /// its own clip, one gone losing it. The clean list (set on the rig).</summary>
    static List<CustomState> CustomApply(Rig rig, List<CustomState> list, string renamedFrom, string renamedTo, bool machine)
    {
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<CustomState>();
            foreach (var c0 in list)
            {
                if (c0 == null || clean.Count >= CustomMax) continue;
                var c = c0.Clone();
                c.Name = c.Name.Trim();
                if (!CustomNameOk(c.Name) || !seen.Add(c.Name)) continue;
                c.Speed = RigRate(c.Speed);
                c.Damage = Math.Clamp(c.Damage, 0f, 100f); c.SpeedMin = Math.Clamp(c.SpeedMin, 0f, 300f); c.SpeedMax = Math.Clamp(c.SpeedMax, 0f, 300f);
                c.Near = Math.Clamp(c.Near, 0f, 2000f); c.Hold = Math.Clamp(c.Hold, 0f, 600f); c.Target = Math.Clamp(c.Target, 0, 2); c.Pilot = Math.Clamp(c.Pilot, 0, 2);
                if (Array.IndexOf(CustomBases, c.Base) < 0) c.Base = "";
                if (Array.IndexOf(CustomJobs, c.Job) < 0) c.Job = "";
                if (Array.IndexOf(CustomActs, c.As) < 0) c.As = "";
                c.Jobs = (c.Jobs ?? new()).Where(kv => Array.IndexOf(CustomSwitches, kv.Key) >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                c.Program = (c.Program ?? "").Trim();
                c.Cond = CondClean(c.Cond);
                if (c.Program.Length > 64) c.Program = c.Program[..64];
                // (a regular grid has no NPC: no job to wait on, no target or damage count, nothing to act as; of a program's
                // switches it has weapon use, tool use, attack and defend: GridNpcMachineProg.cs)
                if (machine)
                {
                    c.Job = ""; c.Target = 0; c.Near = 0; c.Damage = 0; c.As = "";
                    c.Jobs = c.Jobs.Where(kv => Array.IndexOf(MachineSwitches, kv.Key) >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                }
                clean.Add(c);
            }
            // renamed: its own clip, and the state's place in the rig, under the new name
            if (!string.IsNullOrEmpty(renamedFrom) && !string.IsNullOrEmpty(renamedTo) && seen.Contains(renamedTo) && !seen.Contains(renamedFrom))
            {
                if (rig.States.TryGetValue(renamedFrom, out var cn) && cn != null)
                {
                    rig.States.Remove(renamedFrom);
                    if (cn.Equals(renamedFrom, StringComparison.OrdinalIgnoreCase) && rig.Clips.TryGetValue(cn, out var clip) && !rig.Clips.ContainsKey(renamedTo))
                    { rig.Clips.Remove(cn); rig.Clips[renamedTo] = clip; cn = renamedTo; }
                    rig.States[renamedTo] = cn;
                }
            }
            // taken out of the list: its place in the rig goes, and its own clip if nothing else plays it
            foreach (var gone in (rig.Custom ?? new()).Where(c => c != null && !seen.Contains(c.Name)).Select(c => c.Name).ToList())
            {
                if (!rig.States.TryGetValue(gone, out var cn) || Array.IndexOf(RigStates, gone) >= 0) continue;
                rig.States.Remove(gone);
                bool used = cn == null || rig.States.Values.Contains(cn) || clean.Any(c => c.Clip == cn)
                    || (rig.Rules != null && rig.Rules.Values.Any(rs => rs != null && rs.Any(r => r != null && r.Clip == cn)));
                if (!used) rig.Clips.Remove(cn);
            }
            rig.Custom = clean;
            rig.CustomRev++;
            return clean;
        }
    }

    // ================= regular grids (RigMachines.cs) =================
    /// <summary>A regular grid's own state, read from how its main grid moves: still (idle), forward (walk under 4 m/s,
    /// else run), back, a strafe, a turn on the spot, or up against gravity (fly). A change counts once it has lasted
    /// a quarter second.</summary>
    static string MachineStateOf(Session server, Machine m, double now)
    {
        string want = "idle";
        try
        {
            if (Live(m.Main) && m.Main.Data.TryGet<RigidBodyData>(out var rb))
            {
                var w = m.Main.Data.GetWorldTransform();
                var v = rb.LinearVelocity; float spd = v.Length();
                var gv = GravityField.At(server, w.Position);
                var up = gv.LengthSquared() > 0.0025f ? -Vector3.Normalize(gv) : Vector3.Transform(Vector3.Up, w.Orientation);
                float vu = Vector3.Dot(v, up), yaw = Vector3.Dot(rb.AngularVelocity, up);
                var local = Vector3.Transform(v - up * vu, Quaternion.Inverse(w.Orientation));
                float fwd = -local.Z, side = local.X;
                m.SpeedNow = spd;
                if (vu > 2.5f && spd > 3f) want = "fly";
                else if (spd < 0.3f) want = MathF.Abs(yaw) > 0.3f ? (yaw > 0 ? "turn_left" : "turn_right") : "idle";
                else if (MathF.Abs(fwd) >= MathF.Abs(side)) want = fwd >= 0 ? (spd >= 4f ? "run" : "walk") : "back";
                else want = side < 0 ? "strafe_left" : "strafe_right";
            }
            else m.SpeedNow = 0f;
        }
        catch { }
        if (want != m.StateWant) { m.StateWant = want; m.StateWantAt = now; }
        if (want != m.State && now - m.StateWantAt >= 0.25) m.State = want;
        return m.State;
    }

    static bool MachineCustomHolds(Machine m, CustomState c, string state)
    {
        if (!c.On) return false;
        if (!string.IsNullOrEmpty(c.Base) && c.Base != state) return false;
        if (c.SpeedMin > 0f && m.SpeedNow < c.SpeedMin) return false;
        if (c.SpeedMax > 0f && m.SpeedNow > c.SpeedMax) return false;
        if (c.Pilot != 0)
        {
            double now = ServerClock.Elapsed.TotalSeconds;
            if (now - m.AboardAt > 0.25)
            {
                m.AboardAt = now; m.Aboard = false;
                try
                {
                    foreach (var g in m.Grids)
                    {
                        if (g == null || !Live(g)) continue;
                        foreach (var blk in BlocksOf(g)) if (Find<SeatComponent>(blk)?.Pilot != null) { m.Aboard = true; break; }
                        if (m.Aboard) break;
                    }
                }
                catch { }
            }
            if (c.Pilot == 1 && !m.Aboard) return false;
            if (c.Pilot == 2 && m.Aboard) return false;
        }
        if (!CustomCondOk(m, m.Grids, m.Main, c)) return false;
        return true;
    }

    /// <summary>Each machine tick with nothing else driving it: the custom state that plays now (the first whose
    /// conditions hold; the one playing stays for its own least time).</summary>
    static CustomState MachineCustomTick(Machine m, Rig rig, string state, double now)
    {
        CustomState pick = null;
        var list = rig?.Custom;
        // (a Mecha Relay on it detecting something: the state it names plays, whatever that state's own conditions say)
        var relayed = m.RelayState != null ? CustomNamed(rig, m.RelayState) : null;
        if (m.RelayState != null && relayed == null && m.RelayMissing != m.RelayState)
        {
            m.RelayMissing = m.RelayState;
            ModLog.Write($"mecha relay: '{m.RelayFrom}' names the custom state '{m.RelayState}', which '{m.Name}' hasn't: its own states play");
        }
        if (relayed != null) pick = relayed;
        else if (list != null && list.Count > 0)
        {
            var had = m.CustomNow;
            if (had != null && had.Hold > 0f && now - m.CustomSince < had.Hold && list.Contains(had) && had.On) pick = had;
            else foreach (var c in list) if (c != null && MachineCustomHolds(m, c, state)) { pick = c; break; }
        }
        if (!ReferenceEquals(pick, m.CustomNow))
        {
            if (pick == null || m.CustomNow == null || pick.Name != m.CustomNow.Name) m.CustomSince = now;
            m.CustomNow = pick;
            if (pick != null && m.CustomLogged != pick.Name) { m.CustomLogged = pick.Name; ModLog.Write($"machines: '{m.Name}' plays its custom state '{pick.Name}' ({CustomSaid(pick)})"); }
        }
        return pick;
    }

    /// <summary>
    /// A regular grid with no clip played on it and the editor not holding it: the clip its custom state (or the clip
    /// of its own state's name, "walk" say) has, looping while that holds, as the targets its joints are sent to by
    /// their own motors (TickMachines). Null: nothing to play.
    /// </summary>
    static Dictionary<string, float> MachineAuto(Session server, Machine m, double now, float dt)
    {
        var rig = MachineRigOf(m.Name);
        string state = MachineStateOf(server, m, now);
        if (rig == null) { m.CustomNow = null; m.AutoClip = null; return null; }
        var pick = MachineCustomTick(m, rig, state, now);
        RigClip clip = null; string name = "";
        if (pick != null) clip = CustomClip(rig, pick, out name);
        if (clip == null && rig.States != null && rig.States.TryGetValue(state, out var sn) && !string.IsNullOrEmpty(sn) && rig.Clips.TryGetValue(sn, out var own) && own.T.Count > 0) { clip = own; name = sn; }
        if (clip == null) { m.AutoClip = null; return null; }
        if (name != m.AutoClip)
        {
            m.AutoClip = name; m.AutoT = 0;
            ModLog.Write($"machines: '{m.Name}' plays '{name}' by itself ({(pick != null ? $"its custom state '{pick.Name}'" : $"its {state} state")}), looping while that holds");
        }
        m.AutoT += dt * (pick != null ? RigRate(pick.Speed) : 1f);
        var was = clip.Loop; clip.Loop = true;   // (played round and round while its state holds)
        float t = RigLoopT(clip, (float)m.AutoT);
        if (!RigLoopSpan(clip, out _, out _)) t = clip.Length > 1e-3f ? t % clip.Length : 0f;
        var targets = new Dictionary<string, float>(clip.Ch.Count);
        foreach (var ch in clip.Ch) targets[ch.Key] = RigSample(clip, ch.Value, t);
        clip.Loop = was;
        return targets;
    }
}
