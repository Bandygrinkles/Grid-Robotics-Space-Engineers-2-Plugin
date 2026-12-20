using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>One step of a Mecha Brain's script (picked from menus in the Grid Programming tab).</summary>
public sealed class ScriptStep
{
    // "wait" N s; "set" Arg = a switch (weapons, tools, flight, attack, defend, repair, gather, patrol), N 1 on / 0 off;
    // "stay" N 1 / 0; "play" Arg = a state, N s; "near" wait until a hostile is within N m; "clear" wait until it has no
    // target; "damage" wait until it has taken N % damage
    public string Op = "wait", Arg = ""; public float N = 1f;
    public ScriptStep Clone() => (ScriptStep)MemberwiseClone();
}

/// <summary>A Mecha Brain's script: its steps, run from the top, round again if it loops.</summary>
public sealed class MechScript
{
    public string Name = ""; public bool Loop = true;
    public List<ScriptStep> Steps = new();
    public MechScript Clone() => new() { Name = Name, Loop = Loop, Steps = (Steps ?? new()).Where(s => s != null).Select(s => s.Clone()).ToList() };
}

/// <summary>What one Mecha Brain on a mech runs: the mech's program (its switches), or a script of its own.</summary>
public sealed class BrainSlot
{
    public bool Script; public MechScript Code = new();
    public BrainSlot Clone() => new() { Script = Script, Code = (Code ?? new()).Clone() };
}

/// <summary>
/// Scripts on Mecha Brains. Each Mecha Brain on a mech is set to run the mech's program (the tab's switches) or a
/// script of its own: a list of steps run from the top.
///
/// They never work the same switches: with a working brain on "Program" the mech does what its program's switches say,
/// and a script's "set" steps are passed over; with working brains on "Script" only, the mech's switches are the
/// script's own (all its jobs off until a step turns one on; its patrol points and gathering places are the program's).
/// A script's other steps (wait, play a state's clip, stay, wait until ...) run either way.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public MechProgram ScriptProg;          // the switches its scripts work (in effect while only Script brains work)
        public bool ScriptOnly;                 // no working brain runs its program, one at least runs a script
        public string ScriptAnim;               // a state a script plays now (null: none)
        public bool[] BrainOk = Array.Empty<bool>(); public double BrainOkAt = -100;
        public int[] ScriptAt = Array.Empty<int>(); public double[] ScriptSince = Array.Empty<double>(); public bool[] ScriptDone = Array.Empty<bool>();
        public int ScriptAnimSlot = -1;
        /// <summary>The program in effect now.</summary>
        public MechProgram Act => CondJobsGate(this, CustomProg ?? (ScriptOnly && ScriptProg != null ? ScriptProg : Prog));   // (its jobs' conditions: GridNpcConditions.cs)   // (a custom state's jobs over them while it plays: GridNpcCustom.cs)
    }

    static bool _scriptErrLogged, _scriptLogged;

    static BrainSlot SlotOf(Body b, int i)
    {
        b.Prog.Slots ??= new();
        while (b.Prog.Slots.Count <= i) b.Prog.Slots.Add(new BrainSlot());
        return b.Prog.Slots[i] ??= new BrainSlot();
    }

    /// <summary>Server, each body tick (after its brains are read): which of its brains work, what is in charge of its
    /// switches, and each script's step.</summary>
    static void ScriptTick(Body b, double now)
    {
        try
        {
            int n = b.Brains.Count;
            if (!b.Ally || n == 0) { b.ScriptOnly = false; b.ScriptAnim = null; return; }
            if (b.BrainOk.Length != n) { b.BrainOk = new bool[n]; b.ScriptAt = new int[n]; b.ScriptSince = new double[n]; b.ScriptDone = new bool[n]; b.BrainOkAt = -100; for (int i = 0; i < n; i++) b.ScriptSince[i] = now; }
            if (now - b.BrainOkAt >= 0.5)
            {
                b.BrainOkAt = now;
                for (int i = 0; i < n; i++)
                {
                    var (blk, part) = b.Brains[i];
                    bool ok = false;
                    try { ok = Live(blk) && part < b.Detached.Length && !b.Detached[part] && OrbitalRelay.WhyNotWorking(blk) == null; } catch { }
                    b.BrainOk[i] = ok;
                }
            }
            bool program = false, script = false;
            for (int i = 0; i < n; i++)
            {
                if (!b.BrainOk[i]) continue;
                var slot = SlotOf(b, i);
                if (slot.Script && slot.Code.Steps.Count > 0) script = true; else if (!slot.Script) program = true;
            }
            bool only = script && !program;
            if (only && !b.ScriptOnly)
            {
                b.ScriptProg = new MechProgram { Defend = false };
                if (!_scriptLogged) { _scriptLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' is run by its Mecha Brain's script alone: its switches are the script's own from here (its program's wait)"); }
            }
            b.ScriptOnly = only;
            if (b.ScriptProg != null) { b.ScriptProg.Route = b.Prog.Route; b.ScriptProg.Site = b.Prog.Site; b.ScriptProg.Drop = b.Prog.Drop; }
            if (b.Piloted || b.RigHold) return;   // (a pilot, or the rig editor, has it: its scripts wait)
            for (int i = 0; i < n; i++)
            {
                var slot = SlotOf(b, i);
                if (!b.BrainOk[i] || !slot.Script || slot.Code.Steps.Count == 0 || b.ScriptDone[i]) { if (b.ScriptAnimSlot == i) { b.ScriptAnim = null; b.ScriptAnimSlot = -1; } continue; }
                RunScript(b, i, slot.Code, now, program);
            }
        }
        catch (Exception e) { if (!_scriptErrLogged) { _scriptErrLogged = true; ModLog.Error("grid npc: its Mecha Brain's script", e); } }
    }

    static void RunScript(Body b, int i, MechScript code, double now, bool programRuns)
    {
        for (int guard = 0; guard < 32; guard++)
        {
            if (b.ScriptAt[i] >= code.Steps.Count)
            {
                if (!code.Loop) { b.ScriptDone[i] = true; return; }
                b.ScriptAt[i] = 0; b.ScriptSince[i] = now;
                if (guard > 0) return;   // (round again next tick: a script of nothing but instant steps doesn't spin)
            }
            var s = code.Steps[b.ScriptAt[i]];
            double held = now - b.ScriptSince[i];
            bool done;
            switch (s.Op)
            {
                case "wait": done = held >= s.N; break;
                case "set":
                    if (!programRuns && b.ScriptProg != null) ScriptSwitch(b, b.ScriptProg, s.Arg, s.N > 0.5f);
                    done = true; break;
                case "stay": Humanoids.StayNpc(b.Npc, s.N > 0.5f); done = true; break;
                case "play":
                    if (held >= s.N) { if (b.ScriptAnimSlot == i) { b.ScriptAnim = null; b.ScriptAnimSlot = -1; } done = true; }
                    else { b.ScriptAnim = Array.IndexOf(RigStates, s.Arg) >= 0 ? s.Arg : null; b.ScriptAnimSlot = i; done = false; }
                    break;
                case "near":
                    {
                        bool near = false;
                        try { near = b.Target != null && Live(b.Target) && (b.Target.Data.GetWorldTransform().Position - b.LastAt.Position).Length() <= s.N; } catch { }
                        done = near; break;
                    }
                case "clear": done = b.Target == null || !Live(b.Target); break;
                case "damage": done = RigDamageOf(b) >= s.N; break;
                default: done = true; break;
            }
            if (!done) return;
            b.ScriptAt[i]++; b.ScriptSince[i] = now;
        }
    }

    static void ScriptSwitch(Body b, MechProgram p, string what, bool on)
    {
        switch (what)
        {
            case "weapons": p.Weapons = on; break;
            case "flight": p.Flight = on; break;
            case "tools": p.Tools = on; if (!on) { ToolsOff(b); b.DigAt = null; } break;
            case "melee": p.Melee = on; break;
            case "attack": p.Attack = on; break;
            case "defend": p.Defend = on; break;
            case "repair": p.Repair = on; if (!on) b.MendBlock = null; break;
            case "gather": p.Gather = on; if (!on) { b.DigAt = null; b.Hauling = GatherPhase.Out; } break;
            case "patrol": p.Patrol = on; b.RouteLegAt = -100; break;
        }
    }

    // ================= the tab's commands (simulation thread) =================
    /// <summary>A brain of a body set to run its program, or its own script.</summary>
    internal static void ProgBrainMode(int id, int slot, bool script)
    {
        var b = ProgBody(id);
        if (b == null || slot < 0 || slot >= 16) return;
        SlotOf(b, slot).Script = script;
        ScriptRestart(b, slot);
        ProgKeep(b);
        ModLog.Write($"grid npcs: '{b.Design.Name}''s Mecha Brain {slot + 1} runs {(script ? "its own script" : "the mech's program")}");
    }

    /// <summary>A brain's script replaced (it starts again from its top).</summary>
    internal static void ProgScriptSet(int id, int slot, MechScript code)
    {
        var b = ProgBody(id);
        if (b == null || slot < 0 || slot >= 16 || code == null) return;
        if (code.Steps.Count > 32) code.Steps.RemoveRange(32, code.Steps.Count - 32);
        SlotOf(b, slot).Code = code;
        ScriptRestart(b, slot);
        ProgKeep(b);
    }

    static void ScriptRestart(Body b, int slot)
    {
        if (slot < b.ScriptAt.Length) { b.ScriptAt[slot] = 0; b.ScriptSince[slot] = ServerClock.Elapsed.TotalSeconds; b.ScriptDone[slot] = false; }
        if (b.ScriptAnimSlot == slot) { b.ScriptAnim = null; b.ScriptAnimSlot = -1; }
        if (b.ScriptProg != null) b.ScriptProg = new MechProgram { Defend = false, Route = b.Prog.Route, Site = b.Prog.Site, Drop = b.Prog.Drop };   // (its switches begin again with it)
    }
}
