using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Regular grids animated by hand.
///
/// A machine is any grid that is no mech's or robot's (not named "NPC: ...", not one's body), with the grids joined to it
/// by hinges, rotors and pistons. It stays what it is: the game's own grid on the game's physics. Its clips (the rig
/// editor's, as a mech's: key poses over time) hold each joint's own value, as its block has it: a hinge's or rotor's angle,
/// a piston's length. Played (from the editor, or by a timer block on it named "Rig: play &lt;clip&gt;", "Rig: loop
/// &lt;clip&gt;" or "Rig: stop"), each joint is sent toward where the clip has it by its own motor: through its block's own
/// Velocity setting, never faster than the player set that (its speed; with none set, its fastest), with its own torque
/// (never touched) and inside its own limits (never touched). A joint too slow or too weak for a clip falls behind it, as
/// it would by hand. Let go (the clip over, the editor closed), each joint's velocity is 0: it holds where it is.
///
/// Nothing here acts on a mech's or robot's grids (BodyGrids), and the mech side never looks at a grid without the name.
/// Saved beside the designs: npcs\&lt;the main grid's name&gt;.machine (JSON: the clips, each joint's speed).
/// </summary>
public static partial class GridNpc
{
    sealed class Machine
    {
        public int Id; public string Name = ""; public Entity Main; public Entity[] Grids; public PartRec[] Parts; public Matrix[] RestM;
        public MechanicalBlockComponent[] Blocks;   // per part: the hinge, rotor or piston block joining it to the part it hangs from (the one with the settings)
        public string[] Keys; public RigPartView[] Views;
        public int[] Kind; public float[] Zero, Sign, Min, Max, Speed, Cmd, Now; public bool[] Wrap, Driving, SignSeen;
        public Dictionary<string, float> Edit; public double UiAt = -100;   // the editor's pose, held (null: none)
        public string Play; public double PlayT, PlayOverAt = -1; public bool PlayLoop;   // a clip playing
        public float Height = 2f; public Vector3 Centre;
        public bool SpeedsDirty; public double SpeedsAt;
        public int Shape; public long ShapeSig; public double ShapeAt = -100;   // its grids' blocks as the editor last saw them (MachineShapeCheck)
        // its own state read from how it moves, its custom state, the clip it plays by itself (GridNpcCustom.cs)
        public string State = "idle", StateWant = "idle"; public double StateWantAt = -100; public float SpeedNow;
        public CustomState CustomNow; public double CustomSince = -100; public string CustomLogged, AutoClip; public double AutoT;
        public bool Aboard; public double AboardAt = -100;   // someone seated on it (read four times a second when a custom state asks)
        // its custom state's program: its guns (each with its arm's joints) and tools, what it aims at (GridNpcMachineProg.cs)
        public List<MachineGun> Guns = new(); public List<ArmTool> Tools = new(); public int Turrets; public double ArmsAt = -100;
        public MechProgram Prog; public bool ProgOn, ToolsRun; public string ProgSaid, ProgMissing;
        public Entity Target, TargetBlock; public Vector3D TargetWas; public Vector3 TargetVel;
        // a Mecha Relay on it detecting: its saved program and custom state (null: none), its name (GridNpcRelay.cs)
        public string RelayProg, RelayState, RelayFrom, RelayMissing;
        public double TargetPickAt = -100, TargetSeenAt = -100, TargetSince = -100, TargetLoggedAt = -100, HoldLoggedAt = -100;
    }

    static readonly List<Machine> Machines = new();
    static readonly ConcurrentDictionary<string, Rig> MachineRigs = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentQueue<Entity> MachinePicks = new();   // grids to take as machines (a body made a regular grid)
    static string MachineFile(string name) => Path.Combine(Dir, SafeName(name) + ".machine");
    static float _hingeHand = 1f;   // which way a hinge's own angle turns its top about its axis, as the poses here turn (learned from the first joint seen moving)
    static double _machinesT = -1;
    static bool _machineErrLogged, _handLogged;
    static FieldInfo _hingeDef, _pistonDef;

    static void LoadMachineRigs()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "*.machine"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<Rig>(File.ReadAllText(f), Json);
                    if (r != null) { r.Clips ??= new(); r.States ??= new(); r.Speeds ??= new(); MachineRigs[Path.GetFileNameWithoutExtension(f)] = r; }
                }
                catch (Exception e) { ModLog.Error($"machines: reading {Path.GetFileName(f)}", e); }
            }
            string hand = Path.Combine(Dir, "hinge_hand.txt");
            if (File.Exists(hand) && File.ReadAllText(hand).Trim() == "-1") _hingeHand = -1f;
            if (!MachineRigs.IsEmpty) ModLog.Write($"machines: {MachineRigs.Count} regular grid(s) with clips of the player's own: {string.Join(", ", MachineRigs.Select(r => $"{r.Key} ({r.Value.Clips.Count})"))}");
        }
        catch (Exception e) { ModLog.Error("machines: reading their clips", e); }
    }

    static Rig MachineRigOf(string name) => name != null && MachineRigs.TryGetValue(SafeName(name), out var r) ? r : null;

    static void MachineStore(string name, Rig rig)
    {
        if (string.IsNullOrEmpty(name) || rig == null) return;
        MachineRigs[SafeName(name)] = rig;
        try { Directory.CreateDirectory(Dir); File.WriteAllText(MachineFile(name), JsonSerializer.Serialize(rig, Json)); }
        catch (Exception e) { ModLog.Error($"machines: saving '{name}''s clips", e); }
    }

    // ================= its joints' blocks =================
    static PistonComponent PistonOf(MechanicalBlockComponent m)
    {
        if (m == null) return null;
        if (m is PistonComponent p) return p;
        try { return m.IsConnected ? m.GetConnectedComponent() as PistonComponent : null; } catch { return null; }
    }

    static float VelocityOf(MechanicalBlockComponent b) => b is PistonComponent p ? p.Velocity : b is HingeComponent h ? h.Velocity : 0f;

    static void SetVelocityOf(MechanicalBlockComponent b, float v)
    {
        if (b is PistonComponent p) p.SetVelocity(v);
        else if (b is HingeComponent h) h.SetVelocity(v);
    }

    /// <summary>The fastest a joint's block may be set to go (its definition's; 1 if it can't be read).</summary>
    static float FastestOf(MechanicalBlockComponent b)
    {
        try
        {
            if (b is HingeComponent h)
            {
                _hingeDef ??= AccessTools.Field(typeof(HingeComponent), "_definition");
                if (_hingeDef?.GetValue(h) is HingeDefinition d) return MathF.Max(MathF.Abs(d.VelocityMax), MathF.Abs(d.VelocityMin));
            }
            else if (b is PistonComponent p)
            {
                _pistonDef ??= AccessTools.Field(typeof(PistonComponent), "_definition");
                if (_pistonDef?.GetValue(p) is PistonDefinition d) return MathF.Max(MathF.Abs(d.VelocityMax), MathF.Abs(d.VelocityMin));
            }
        }
        catch { }
        return 1f;
    }

    /// <summary>A joint's value as its block has it now: a hinge's or rotor's angle (radians), a piston's length (m).</summary>
    static bool MachineValue(Machine m, int i, out float v)
    {
        v = 0f;
        var blk = m.Blocks[i];
        if (blk == null || !LiveChain(blk.Entity)) return false;
        if (blk is PistonComponent p) { v = p.CurrentPosition; return true; }
        if (blk is HingeComponent && blk.Entity.Data.Has<HingeComponent.HingeData>()) { v = blk.Entity.Data.GetReadPtr<HingeComponent.HingeData>().CurrentAngle; return true; }
        return false;
    }

    static string WhyStill(MechanicalBlockComponent blk)
    {
        try
        {
            if (blk is HingeComponent h) return h.Locked ? "locked" : h.Force <= 1e-5f ? "no torque set" : null;
            if (blk is PistonComponent p) return p.Locked ? "locked" : p.Force <= 1e-5f ? "no force set" : null;
        }
        catch { }
        return null;
    }

    // ================= taking a grid as a machine =================
    /// <summary>The machine a grid is of (made, or read again, from the grids as they are now). Null: no machine there
    /// (why: a note for the editor).</summary>
    static Machine MachineFor(Session server, Entity grid, bool reread, out string why, bool keepRoot = false)
    {
        why = null;
        var have = Machines.FirstOrDefault(x => x.Grids.Contains(grid));
        if (have != null && !reread) return have;
        if (!Live(grid)) { why = "That grid is gone."; return null; }
        if (GkGrids.Contains(grid)) { why = "That is GK's copy on the editor's stage: pick the grid itself."; return null; }
        var (_, asm) = Analyze(server, grid, "machine", out _, quiet: true, raw: true);
        if (asm.Any(BodyGrids.Contains)) { why = "That is a mech's or robot's body: pick it in the list."; return null; }
        if (asm.Count < 2) { why = "No hinge, rotor or piston joins that grid to another: nothing to animate on it."; return null; }
        // its main grid: the one with the most blocks (what the others hang from); a mech or robot made a regular grid
        // keeps its own (a 'Sentry Bot' made regular came back as 'head', its head having the most blocks, and made a mech
        // again its head was its body)
        var root = keepRoot ? grid : have != null && asm.Contains(have.Main) ? have.Main : asm.OrderByDescending(g => BlocksOf(g).Count).First();
        var (design, order) = Analyze(server, root, "machine", out var joints, quiet: true, raw: true);
        string name = root.TryGet<CubeGridComponent>()?.DisplayName.ToString()?.Trim() ?? "";
        if (name.Length == 0) name = "Grid";
        int n = design.Parts.Count;
        var m = have ?? new Machine { Id = System.Threading.Interlocked.Increment(ref _rigIds) };
        if (have != null) MachineRelease(have);
        m.Name = name; m.Main = root; m.Grids = order.ToArray(); m.Parts = design.Parts.ToArray(); m.RestM = m.Parts.Select(Rest).ToArray();
        m.Blocks = new MechanicalBlockComponent[n]; m.Keys = new string[n]; m.Kind = new int[n];
        m.Zero = new float[n]; m.Sign = new float[n]; m.Min = new float[n]; m.Max = new float[n]; m.Speed = new float[n]; m.Cmd = new float[n]; m.Now = new float[n];
        m.Wrap = new bool[n]; m.Driving = new bool[n]; m.SignSeen = new bool[n];
        var rig = MachineRigOf(name);
        var names = new string[n];
        for (int i = 0; i < n; i++)
        {
            m.Sign[i] = 1f; m.Min[i] = -MathF.PI; m.Max[i] = MathF.PI; m.Keys[i] = "";
            var j = i < joints.Count ? joints[i] : null;
            MechanicalBlockComponent blk = (MechanicalBlockComponent)HingeOf(j) ?? PistonOf(j);
            if (i == 0 || blk == null) continue;
            m.Blocks[i] = blk;
            m.Kind[i] = blk is PistonComponent ? 1 : 0;
            names[i] = "";
            try { names[i] = Find<FunctionalBlockComponent>(blk.Entity)?.DisplayName.ToString()?.Trim() ?? ""; } catch { }
            if (names[i].Length == 0) names[i] = blk is PistonComponent ? "Piston" : "Hinge";
        }
        // each joint's name in its clips: its block's name under its parent joint's (same names side by side numbered by
        // where they sit on the grid they hang from, however the machine is posed)
        for (int i = 1; i < n; i++)
        {
            if (m.Blocks[i] == null) continue;
            int up = m.Parts[i].Parent;
            while (up > 0 && m.Blocks[up] == null) up = m.Parts[up].Parent;
            m.Keys[i] = (up > 0 ? m.Keys[up] + "/" : "") + names[i];
        }
        foreach (var dup in Enumerable.Range(1, n - 1).Where(i => m.Blocks[i] != null).GroupBy(i => m.Keys[i]).Where(g => g.Count() > 1).ToList())
        {
            int k = 0;
            foreach (int i in dup.OrderBy(i => Seat(m.Parts[i], 0)).ThenBy(i => Seat(m.Parts[i], 1)).ThenBy(i => Seat(m.Parts[i], 2)).ThenBy(i => i))
                m.Keys[i] += "#" + (++k);
        }
        static float Seat(PartRec p, int axis) => p.PivotParent.HasValue ? MathF.Round((axis == 0 ? p.PivotParent.Value.Translation.X : axis == 1 ? p.PivotParent.Value.Translation.Y : p.PivotParent.Value.Translation.Z) * 8f) : 0f;

        for (int i = 1; i < n; i++)
        {
            var blk = m.Blocks[i];
            if (blk == null) continue;
            MachineValue(m, i, out m.Zero[i]);
            m.Now[i] = m.Zero[i];
            MachineLimits(m, i, first: true);
            // which way its value moves the part in the poses here: its block's own axis (out of the block, toward its top)
            // against the pose's axis, and which side of the joint the part is on
            try
            {
                int at = Array.IndexOf(m.Grids, GridOf(blk.Entity));
                bool childIsTop = at == m.Parts[i].Parent;
                // (a hinge's axis is its pivot's Forward; a piston's top goes along its base pivot's +Z as it extends, the
                // game's CurrentPosition. Pistons were read along Forward, so every regular grid's piston slid the wrong
                // way in the editor's picture until it had really moved)
                var own = Vector3.TransformNormal(Vector3.Normalize(Vector3.TransformNormal(m.Kind[i] == 1 ? Vector3.Backward : Vector3.Forward, blk.GridSpaceUnitPivot)), m.RestM[Math.Max(0, at)]);
                float along = Vector3.Dot(Vec(m.Parts[i].Axis), own) >= 0 ? 1f : -1f;
                m.Sign[i] = (m.Kind[i] == 0 ? _hingeHand : 1f) * along * (childIsTop ? 1f : -1f);
                // (better: the way out its blocks say for this part (SlideOfPiston: top or base side), as a design's is read)
                var sp = m.Parts[i];
                if (m.Kind[i] == 1 && sp.SlideOut != null && sp.Axis != null && sp.Parent >= 0 && sp.Parent < n)
                {
                    float d = Vector3.Dot(Vector3.Normalize(Vec(sp.Axis)), Vector3.TransformNormal(Vec(sp.SlideOut), m.RestM[sp.Parent]));
                    if (MathF.Abs(d) > 0.5f) m.Sign[i] = d >= 0f ? 1f : -1f;
                }
            }
            catch { }
            float set = MathF.Abs(VelocityOf(blk));
            m.Speed[i] = set > 1e-4f ? set : rig != null && rig.Speeds.TryGetValue(m.Keys[i], out float kept) && kept > 1e-4f ? kept : FastestOf(blk);
        }
        // how it is shown
        Vector3 lo3 = new(float.MaxValue), hi3 = new(float.MinValue);
        m.Views = new RigPartView[n];
        for (int i = 0; i < n; i++)
        {
            var p = m.Parts[i];
            var (c, h) = BoundOf(PartBoxes(p));
            var blk = m.Blocks[i];
            bool posable = blk != null && p.Pivot != null && p.Axis != null && Vec(p.Axis).LengthSquared() > 1e-6f;
            m.Views[i] = new RigPartView
            {
                Key = m.Keys[i], Parent = p.Parent, Posable = posable,
                Label = i == 0 ? $"main grid  \u00b7  {p.Grid}" : blk == null ? $"(no joint)  \u00b7  {p.Grid}"
                      : $"{m.Keys[i].Split('/').Last()}  \u00b7  {(m.Kind[i] == 1 ? "piston" : m.Wrap[i] ? "rotor" : "hinge")}",
                Pivot = p.Pivot != null ? Vec(p.Pivot) : Vector3.Zero, Axis = posable ? Vector3.Normalize(Vec(p.Axis)) : Vector3.UnitX,
                BoxC = c, BoxH = h, Kind = m.Kind[i], Zero = m.Zero[i], Sign = m.Sign[i], Min = m.Min[i], Max = m.Max[i], Speed = m.Speed[i],
                Grab = posable && m.Kind[i] == 0 ? RigGrab(Vec(p.Pivot), Vector3.Normalize(Vec(p.Axis)), m.RestM[i], c, h) : c,   // (a piston's: its middle, pulled along its line)
                Warn = blk != null ? WhyStill(blk) : null,
            };
            try { float kg = MassOf(m.Grids[i]); if (kg > 1f && kg < 1e9f) m.Views[i].Mass = kg; } catch { }   // (its grid's own mass: the editor's gravity mode)
            // (a rotor's joint: grabbed by the ring round it)
            try { if (posable && blk is HingeComponent hc && IsRotor(hc)) { m.Views[i].Rotor = true; m.Views[i].Ring = RigRing(p, m.Parts[p.Parent], Vec(p.Pivot), Vector3.Normalize(Vec(p.Axis))); } } catch { }
            var w = Vector3.Transform(c, m.RestM[i]); float r = h.Length();
            lo3 = Vector3.Min(lo3, w - new Vector3(r)); hi3 = Vector3.Max(hi3, w + new Vector3(r));
        }
        m.Centre = (lo3 + hi3) * 0.5f; m.Height = MathF.Max(1f, hi3.Y - lo3.Y);
        if (have == null) Machines.Add(m);
        int jointsN = m.Blocks.Count(b => b != null);
        ModLog.Write($"machines: '{name}' is taken as a regular grid to animate by hand ({n} grid(s), {jointsN} joint(s): {string.Join(", ", Enumerable.Range(1, n - 1).Where(i => m.Blocks[i] != null).Take(12).Select(i => $"{m.Keys[i]} {(m.Kind[i] == 1 ? $"{m.Zero[i]:0.00} m" : $"{m.Zero[i] * 180 / MathF.PI:0} deg")}"))}{(jointsN > 12 ? ", ..." : "")}); its clips: {(rig == null ? "none yet" : string.Join(", ", rig.Clips.Keys))}");
        if (jointsN == 0) { why = "Its joints couldn't be read (no hinge, rotor or piston block found on them)."; }
        return m;
    }

    /// <summary>A joint's limits, as its block has them now: a piston's lengths, a hinge's angles; a rotor with none turns
    /// right round (its own angle runs on past a turn, -600 deg say: read within one). first: as the grid is taken (its
    /// value then is its pose's).</summary>
    static void MachineLimits(Machine m, int i, bool first = false)
    {
        var blk = m.Blocks[i];
        if (blk == null) return;
        bool wrap = false;
        if (blk is PistonComponent p)
        {
            float lo = p.LocalDistanceMin, hi = p.LocalDistanceMax;
            if (!(hi > lo) || !(lo > -1e6f) || !(hi < 1e6f)) { lo = p.DistanceMin; hi = p.DistanceMax; }
            m.Min[i] = lo; m.Max[i] = MathF.Max(lo + 0.001f, hi);
        }
        else if (blk is HingeComponent h)
        {
            float lo = h.LocalMinLimit, hi = h.LocalMaxLimit;
            if (!(lo > -1e6f)) lo = h.MinLimit;
            if (!(hi < 1e6f)) hi = h.MaxLimit;
            if (!(lo > -1e6f) || !(hi < 1e6f) || hi - lo >= MathF.PI * 2 - 0.01f) { m.Min[i] = -MathF.PI; m.Max[i] = MathF.PI; wrap = true; }
            else { m.Min[i] = lo; m.Max[i] = MathF.Max(lo + 0.001f, hi); }
        }
        if (first)
        {
            m.Wrap[i] = wrap;
            if (wrap) { m.Zero[i] = Wrap(m.Zero[i]); m.Now[i] = m.Zero[i]; }
        }
        else if (m.Views != null && i < m.Views.Length && m.Views[i] != null) { m.Views[i].Min = m.Min[i]; m.Views[i].Max = m.Max[i]; }
    }

    // ================= each tick =================
    /// <summary>Simulation thread, each tick: every machine with a clip playing or held by the editor has its joints sent
    /// toward where they should be; the rest are let go.</summary>
    static void TickMachines(Session server)
    {
        double now = ServerClock.Elapsed.TotalSeconds;
        float dt = _machinesT < 0 ? 0f : (float)Math.Clamp(now - _machinesT, 0, 0.1);
        _machinesT = now;
        while (MachinePicks.TryDequeue(out var pick))
        {
            try
            {
                var made = MachineFor(server, pick, true, out string why, keepRoot: true);
                if (made != null) { RigLink.PickedId = made.Id; RigLink.PickTicket++; }
                else if (why != null) RigNote(why);
            }
            catch (Exception e) { ModLog.Error("machines: taking a grid", e); }
        }
        // (a regular grid with custom states, taken by itself so they play without the editor: GridNpcMachineProg.cs)
        try { MachineAutoTake(server, now); } catch (Exception e) { ModLog.Error("machines: taking grids with custom states", e); }
        for (int k = Machines.Count - 1; k >= 0; k--)
        {
            var m = Machines[k];
            try
            {
                if (!Live(m.Main) || m.Grids.Any(g => g != null && BodyGrids.Contains(g)))
                {
                    try { MachineProgEnd(m, "it is no regular grid any more"); } catch { }
                    Machines.RemoveAt(k);
                    ModLog.Write($"machines: '{m.Name}' is no machine any more ({(Live(m.Main) ? "a mech's or robot's body now" : "its main grid is gone")})");
                    continue;
                }
                if (m.Edit != null && now - m.UiAt > 2.0) { m.Edit = null; ModLog.Write($"machines: '{m.Name}' is let go by the rig editor"); }
                Dictionary<string, float> targets = null;
                RigClip clip = null;
                if (m.Edit != null) targets = m.Edit;
                else if (m.Play != null)
                {
                    var rig = MachineRigOf(m.Name);
                    if (rig == null || !rig.Clips.TryGetValue(m.Play, out clip) || clip.T.Count == 0) { m.Play = null; clip = null; }
                    else
                    {
                        m.PlayT += dt;
                        float t = (float)m.PlayT;
                        if (!m.PlayLoop && t >= clip.Length) { t = clip.Length; if (m.PlayOverAt < 0) m.PlayOverAt = now; }
                        else if (m.PlayLoop) t = RigLoopT(clip, t);
                        var was = clip.Loop; clip.Loop = m.PlayLoop;   // (played once, its end isn't joined round to its start)
                        targets = new Dictionary<string, float>(clip.Ch.Count);
                        foreach (var ch in clip.Ch) targets[ch.Key] = RigSample(clip, ch.Value, t);
                        clip.Loop = was;
                    }
                }
                // (nothing else driving it: the clip of its custom state, or of its own state's name, looping: GridNpcCustom.cs)
                if (targets == null) targets = MachineAuto(server, m, now, dt);
                else { m.CustomNow = null; m.AutoClip = null; }
                // (its custom state's program: its guns' arms aim, its guns fire, its tools run: GridNpcMachineProg.cs)
                var prog = m.Edit == null && m.Play == null ? MachineProgOf(m) : null;
                if (prog != null) MachineProgTick(server, m, prog, now, dt, ref targets);
                else if (m.ProgOn) MachineProgEnd(m, m.Edit != null ? "the editor holds it" : m.Play != null ? "a clip is played on it" : m.CustomNow == null ? "no custom state of it plays" : "its custom state runs nothing a grid can do");
                if (targets == null) { MachineRelease(m); continue; }
                bool there = true;
                for (int i = 1; i < m.Blocks.Length; i++)
                {
                    if (m.Blocks[i] == null) continue;
                    if (targets.TryGetValue(m.Keys[i], out float to)) there &= MachineDrive(m, i, to);
                    else if (m.Driving[i]) MachineLetGo(m, i);
                }
                if (m.Play != null && m.PlayOverAt >= 0 && (there || now - m.PlayOverAt > 8))
                {
                    ModLog.Write($"machines: '{m.Name}' has played '{m.Play}'{(there ? "" : " (some joints never got there: too slow, too weak, or something in the way)")}");
                    m.Play = null; m.PlayOverAt = -1;
                    MachineRelease(m);
                }
                if (m.SpeedsDirty && now - m.SpeedsAt > 2)
                {
                    m.SpeedsDirty = false;
                    var rig = MachineRigOf(m.Name)?.Clone() ?? new Rig();
                    for (int i = 1; i < m.Blocks.Length; i++) if (m.Blocks[i] != null) rig.Speeds[m.Keys[i]] = m.Speed[i];
                    MachineStore(m.Name, rig);
                }
            }
            catch (Exception e) { if (!_machineErrLogged) { _machineErrLogged = true; ModLog.Error($"machines: driving '{m.Name}'", e); } }
        }
    }

    /// <summary>
    /// A joint sent toward a value by its own motor: its block's Velocity set toward it, never past the speed the player
    /// gave it (its Velocity setting as it was when taken over, or as they set it since; none: its fastest), slowing into
    /// place. Its torque and limits are its own, untouched. True once it is there.
    /// </summary>
    static bool MachineDrive(Machine m, int i, float target)
    {
        var blk = m.Blocks[i];
        if (blk == null || !LiveChain(blk.Entity) || !blk.IsConnected) return true;
        if (!MachineValue(m, i, out float cur)) return true;
        m.Now[i] = cur;
        target = Math.Clamp(target, m.Min[i], m.Max[i]);
        float err = target - cur;
        if (m.Wrap[i]) err = Wrap(err);
        float has = VelocityOf(blk);
        if (!m.Driving[i])
        {
            if (MathF.Abs(has) > 1e-4f) { m.Speed[i] = MathF.Abs(has); m.Views[i].Speed = m.Speed[i]; m.SpeedsDirty = true; m.SpeedsAt = ServerClock.Elapsed.TotalSeconds; }
            m.Driving[i] = true; m.Cmd[i] = has;
        }
        else if (MathF.Abs(has - m.Cmd[i]) > 1e-3f + 0.01f * MathF.Abs(m.Cmd[i]) && MathF.Abs(has) > 1e-4f)
        {
            // (the player set another velocity in its terminal meanwhile: its speed from now on)
            m.Speed[i] = MathF.Abs(has); m.Views[i].Speed = m.Speed[i]; m.SpeedsDirty = true; m.SpeedsAt = ServerClock.Elapsed.TotalSeconds;
        }
        float tol = m.Kind[i] == 1 ? 0.003f : 0.004f;
        bool there = MathF.Abs(err) < tol;
        float v = there ? 0f : Math.Clamp(err * 5f, -m.Speed[i], m.Speed[i]);
        if (!there && MathF.Abs(v) < m.Speed[i] * 0.04f) v = MathF.Sign(err) * m.Speed[i] * 0.04f;   // (a crawl at least: it gets there)
        if (MathF.Abs(v - m.Cmd[i]) > MathF.Max(1e-3f, 0.02f * m.Speed[i]) || (v == 0f && m.Cmd[i] != 0f) || MathF.Abs(has - m.Cmd[i]) > 1e-3f)
        {
            SetVelocityOf(blk, v);
            m.Cmd[i] = VelocityOf(blk);
        }
        return there;
    }

    static void MachineLetGo(Machine m, int i)
    {
        if (!m.Driving[i]) return;
        m.Driving[i] = false;
        try { var blk = m.Blocks[i]; if (blk != null && LiveChain(blk.Entity)) { SetVelocityOf(blk, 0f); m.Cmd[i] = 0f; } } catch { }
    }

    /// <summary>Every joint of a machine let go: its velocity 0, so it holds where it is.</summary>
    static void MachineRelease(Machine m)
    {
        for (int i = 1; i < m.Blocks.Length; i++) MachineLetGo(m, i);
    }

    // ================= the editor's view of one =================
    /// <summary>Each of its grids' place now against its main grid (the poses' space: the main grid's own).</summary>
    static Matrix[] MachinePose(Machine m)
    {
        var pose = new Matrix[m.Grids.Length];
        if (!Live(m.Main)) return null;
        var w0 = m.Main.Data.GetWorldTransform();
        var back = Quaternion.Inverse(w0.Orientation);
        for (int i = 0; i < pose.Length; i++)
        {
            if (i == 0 || !Live(m.Grids[i])) { pose[i] = m.RestM[i]; continue; }
            var w = m.Grids[i].Data.GetWorldTransform();
            var at = Vector3.Transform((Vector3)(w.Position - w0.Position), back);
            pose[i] = Matrix.CreateFromQuaternion(w.Orientation) * Matrix.CreateFromQuaternion(back) * Matrix.CreateTranslation(at) * m.RestM[0];
        }
        return pose;
    }

    /// <summary>Twice a second for the grid the editor shows: its blocks changed (some lost, a part gone, something built
    /// on it): its parts' boxes and handles are as its grids are now, and its picture is read again.</summary>
    static void MachineShapeCheck(Machine m, double now)
    {
        if (now - m.ShapeAt < 0.5) return;
        m.ShapeAt = now;
        int n = m.Grids.Length;
        var counts = new int[n];
        long sig = 1469598103934665603L;
        for (int i = 0; i < n; i++)
        {
            int c = -1;
            try { if (Live(m.Grids[i])) c = BlocksOf(m.Grids[i]).Count; } catch { c = -1; }
            counts[i] = c;
            sig = (sig ^ (c + 2)) * 1099511628211L;
        }
        if (sig == m.ShapeSig) return;
        bool first = m.ShapeSig == 0;
        m.ShapeSig = sig;
        if (first) return;   // (as it was taken)
        for (int i = 0; i < n && i < m.Parts.Length; i++)
        {
            var v = m.Views[i];
            if (counts[i] <= 0) { v.Gone = i > 0; continue; }
            try
            {
                var blocks = new List<BlockRec>(); var armor = new List<ArmorRec>();
                ReadBlocks(m.Grids[i], blocks, armor);
                var p = m.Parts[i];
                p.Blocks = blocks; p.Armor = armor;
                var (c, h) = BoundOf(PartBoxes(p));
                v.Gone = false; v.BoxC = c; v.BoxH = h;
                v.Grab = v.Posable && m.Kind[i] == 0 ? RigGrab(Vec(p.Pivot), Vector3.Normalize(Vec(p.Axis)), m.RestM[i], c, h) : c;
            }
            catch { }
        }
        m.Shape++;
        ModLog.Write($"machines: '{m.Name}''s grids changed: its parts and its picture are read again");
    }

    static RigMechView ViewOf(Machine m)
    {
        try { MachineShapeCheck(m, ServerClock.Elapsed.TotalSeconds); } catch { }
        var pose = MachinePose(m);
        var now = new float[m.Blocks.Length];
        for (int i = 1; i < now.Length; i++)
        {
            if (m.Blocks[i] == null) continue;
            if (MachineValue(m, i, out float v)) m.Now[i] = v;
            now[i] = m.Wrap[i] ? Wrap(m.Now[i]) : m.Now[i];
            m.Views[i].Warn = WhyStill(m.Blocks[i]);
        }
        if (pose != null) MachineLearnSigns(m, pose);
        var w0 = Live(m.Main) ? m.Main.Data.GetWorldTransform() : default;
        return new RigMechView
        {
            Id = m.Id, Name = m.Name, Kind = "regular grid", Live = true, Machine = true, Shape = m.Shape,
            State = m.Edit != null ? "edit" : m.Play != null ? $"playing '{m.Play}'" : m.AutoClip != null ? $"{m.State}: '{m.AutoClip}'" : m.State ?? "still",
            Parts = m.Views, RestM = (Matrix[])m.RestM.Clone(), Pose = pose, Now = now,
            Height = m.Height, Mid = m.Height * 0.5f, HasCentre = true, CentreAt = m.Centre,
            Rig = MachineRigOf(m.Name),
            HasAt = pose != null, AtPos = w0.Position, AtRot = pose != null ? w0.Orientation : Quaternion.Identity, ToAt = Matrix.Invert(m.RestM[0]),
        };
    }

    /// <summary>
    /// Which way each joint's value moves its part, checked against how it has really moved since it was read (its grid
    /// against the one it hangs from, about its axis): one found the other way round is turned over, and a hinge found so
    /// says which way every hinge's angle runs (kept for the next machines).
    /// </summary>
    static void MachineLearnSigns(Machine m, Matrix[] pose)
    {
        for (int i = 1; i < m.Blocks.Length; i++)
        {
            if (m.Blocks[i] == null || m.SignSeen[i] || m.Parts[i].Parent < 0 || m.Parts[i].Axis == null) continue;
            float moved = m.Now[i] - m.Zero[i];
            if (m.Wrap[i]) moved = Wrap(moved);
            if (MathF.Abs(moved) < (m.Kind[i] == 1 ? 0.05f : 0.06f)) continue;
            int up = m.Parts[i].Parent;
            var own = Matrix.Invert(m.RestM[i]) * pose[i] * Matrix.Invert(Matrix.Invert(m.RestM[up]) * pose[up]);
            var axis = Vector3.Normalize(Vec(m.Parts[i].Axis));
            float seen;
            if (m.Kind[i] == 1)
            {
                // (what a point on its axis line moved by: a slide moves every point alike)
                var pv = Vec(m.Parts[i].Pivot);
                seen = Vector3.Dot(Vector3.Transform(pv, own) - pv, axis);
                if (MathF.Abs(seen) < 0.03f) continue;
            }
            else
            {
                var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(own));
                seen = Wrap(2f * MathF.Atan2(q.X * axis.X + q.Y * axis.Y + q.Z * axis.Z, q.W));
                if (MathF.Abs(seen) < 0.03f) continue;
            }
            m.SignSeen[i] = true;
            float sign = MathF.Sign(seen * moved);
            if (sign == 0f || sign == m.Sign[i]) continue;
            m.Sign[i] = sign; m.Views[i].Sign = sign;
            if (m.Kind[i] == 0)
            {
                _hingeHand = -_hingeHand;
                try { File.WriteAllText(Path.Combine(Dir, "hinge_hand.txt"), _hingeHand < 0 ? "-1" : "1"); } catch { }
                // the hinges not seen moving yet go the same way
                for (int k = 1; k < m.Blocks.Length; k++)
                    if (k != i && m.Blocks[k] != null && m.Kind[k] == 0 && !m.SignSeen[k]) { m.Sign[k] = -m.Sign[k]; m.Views[k].Sign = m.Sign[k]; }
            }
            if (!_handLogged) { _handLogged = true; ModLog.Write($"machines: '{m.Name}''s {m.Keys[i]} moves its part the other way round than read: turned over{(m.Kind[i] == 0 ? " (every hinge's angle runs so: kept)" : "")}"); }
        }
    }

    // ================= the editor's commands (simulation thread) =================
    static void RigNote(string text) { RigLink.Note = text; RigLink.NoteTicket++; }

    /// <summary>The grid the player looks at (dir: their view's way), else the one at a place (the terminal's own grid),
    /// taken as a machine and picked in the editor.</summary>
    internal static void RigPickMachine(Session server, Vector3D pos, Vector3 dir, bool quiet = false)
    {
        try
        {
            Entity grid = null;
            if (dir.LengthSquared() > 0.5f)
            {
                // the first grid on the look's line (the player's own character, in a view from behind it, is passed over)
                try
                {
                    foreach (var top in AlongRay(server, pos, Vector3.Normalize(dir) * 400f))
                    {
                        if (top == null || !Live(top)) continue;
                        if (top.TryGet<CubeGridComponent>() != null) { grid = top; break; }
                        var g2 = GridOf(top);
                        if (g2 != null) { grid = g2; break; }
                    }
                }
                catch { }
                var physics = grid == null ? server.TryGet<Keen.VRage.Physics.IPhysics>() : null;
                if (physics != null)
                {
                    using var ignored = default(Keen.VRage.Library.Memory.Buffer<DEntity>);
                    using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
                    var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = pos + (Vector3D)(Vector3.Normalize(dir) * 0.6f), Direction = Vector3.Normalize(dir) * 400f, IgnoredEntities = ignored };
                    physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
                    if (hits.Count > 0)
                    {
                        Entity hit = null;
                        try { hit = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, hits[0].Body)); } catch { }
                        grid = GridOf(hit);
                        if (grid == null && hit != null)
                        {
                            var up = hit.TryGet<HierarchyComponent>()?.Parent;
                            for (int k = 0; k < 4 && up != null && grid == null; k++) { grid = GridOf(up); up = up.TryGet<HierarchyComponent>()?.Parent; }
                        }
                    }
                }
            }
            else
            {
                double best = 8 * 8;
                foreach (var g in server.GetEntitiesOfType<CubeGridComponent>().ToList())
                {
                    if (!Live(g)) continue;
                    foreach (var b in BlocksOf(g))
                    {
                        double d = (b.Data.GetWorldTransform().Position - pos).LengthSquared();
                        if (d < best) { best = d; grid = g; }
                    }
                }
            }
            if (grid == null) { if (!quiet) RigNote(dir.LengthSquared() > 0.5f ? "No grid where you look (within 400 m)." : "No grid found at this terminal."); return; }
            if (BodyGrids.Contains(grid))
            {
                var body = Bodies.FirstOrDefault(b => b.Grids.Contains(grid) && b.Ready && !b.Released);
                if (body != null) { RigLink.PickedId = body.RigId; RigLink.PickTicket++; if (!quiet) RigNote($"'{body.Design.Name}' is a {KindOf(body)}: picked."); }
                return;
            }
            // (quiet: the editor opened from a grid's own terminal; a grid that can't be animated is passed over unsaid)
            bool known = Machines.Any(x => x.Main == grid || x.Grids.Contains(grid));
            var m = MachineFor(server, grid, true, out string why);
            if (m != null) { RigLink.PickedId = m.Id; RigLink.PickTicket++; if (!quiet || !known) RigNote(why ?? $"'{m.Name}' is picked as a regular grid: {m.Blocks.Count(b => b != null)} joint(s) to animate."); }
            else if (!quiet) RigNote(why ?? "That grid can't be animated.");
        }
        catch (Exception e) { ModLog.Error("machines: picking a grid", e); }
    }

    /// <summary>A clip of a machine's played on it (loop: round and round), or stopped (clip null).</summary>
    internal static void RigMachinePlay(int id, string clip, bool loop)
    {
        var m = Machines.FirstOrDefault(x => x.Id == id);
        if (m == null) return;
        m.Edit = null;
        if (clip == null) { m.Play = null; m.PlayOverAt = -1; MachineRelease(m); return; }
        var rig = MachineRigOf(m.Name);
        if (rig == null || !rig.Clips.ContainsKey(clip)) { RigNote($"'{m.Name}' has no clip '{clip}'."); return; }
        m.Play = clip; m.PlayT = 0; m.PlayLoop = loop; m.PlayOverAt = -1;
        ModLog.Write($"machines: '{m.Name}' plays '{clip}'{(loop ? " (looping)" : "")}");
    }

    internal static void RigMachineStore(int id, Rig rig)
    {
        var m = Machines.FirstOrDefault(x => x.Id == id);
        if (m == null || rig == null) return;
        for (int i = 1; i < m.Blocks.Length; i++) if (m.Blocks[i] != null) rig.Speeds[m.Keys[i]] = m.Speed[i];
        CustomMerge(rig, MachineRigOf(m.Name));   // (its custom states are the Custom States tab's, as a mech's are: RigStoreFromEditor)
        MachineStore(m.Name, rig);
    }

    /// <summary>
    /// What a grid is to be: a mech or a robot (the puppet's: a grid named "NPC: ...", walked or carried and posed by the
    /// mod, dynamic or with clips of its own), or a regular grid (no NPC: its hinges, rotors and pistons animated by hand,
    /// by their own motors). A regular grid made a mech or robot gets the name (the mech side takes it from there, once
    /// it is powered); a mech or robot made a regular grid is powered down for good (its NPC gone, its name plain) and
    /// taken as a machine. Between mech and robot: kept with its rig, read when it is next powered on (a robot's legs,
    /// if it has any, aren't walked on).
    /// </summary>
    internal static void RigDesignate(Session server, int id, string kind)
    {
        try
        {
            var m = Machines.FirstOrDefault(x => x.Id == id);
            var body = id > 0 ? Bodies.FirstOrDefault(b => b.RigId == id && b.Ready && !b.Released) : null;
            Design saved = id < 0 ? Designs.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ElementAtOrDefault(-id - 1) : null;
            if (m != null)
            {
                if (kind == "regular") return;
                if (m.Name.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return;
                MachineRelease(m);
                var rig = RigOf(m.Name)?.Clone() ?? new Rig();
                rig.Kind = kind; RigStore(m.Name, rig);
                m.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText($"{Prefix} {m.Name}");
                // (switched on, so the mech side takes it up at once: one click is all it takes)
                foreach (var g in m.Grids) try { var cg = g != null && Live(g) ? g.TryGet<CubeGridComponent>() : null; if (cg != null && !cg.GridIsTurnedOn) cg.SetGridPower(true); } catch { }
                Machines.Remove(m);
                ModLog.Write($"machines: '{m.Name}' is designated a {kind}: named '{Prefix} {m.Name}' (the mech side takes it once it is powered)");
                RigNote($"'{m.Name}' is a {kind} now: it stands up as one once it is powered (a Mecha Brain lets it act on its own).");
                return;
            }
            string name = body?.Design.Name ?? saved?.Name;
            if (name == null) return;
            if (kind == "regular")
            {
                if (body == null) { RigNote("A saved design is no grid in the world: build or paste it without the \"NPC:\" name for a regular grid."); return; }
                if (body.Flying) { RigNote("It is flying: land it first."); return; }
                body.MakeRegular = true;
                return;
            }
            {
                var rig = RigOf(name)?.Clone() ?? new Rig();
                bool legs = (body?.Parts ?? (IEnumerable<PartRec>)saved.Parts).Any(p => p.Limb == "leg");
                if (kind == "mech" && !legs) { RigNote("A mech walks on legs, and none were found on it: name its legs' grids or their joints' blocks \"Left Leg\", \"Right Leg\" (or designate it a robot)."); return; }
                rig.Kind = kind; RigStore(name, rig);
                if (body == null)
                {
                    ModLog.Write($"grid npcs: the design '{name}' is designated a {kind} (the next one built or spawned from it is one)");
                    RigNote($"'{name}' is a {kind} now: the next one built or spawned from it is one.");
                }
                else if (body.Flying) { ModLog.Write($"grid npcs: '{name}' is designated a {kind}: it is flying, so it stands up as one once it has landed and powered off and on"); RigNote("It is flying: land it, then click again (it powers down and stands up again as the new one)."); }
                else
                {
                    // (powered down and stood up again by itself: its grid stays on, so the mech side wakes it in two seconds,
                    // as the new one: Redesignate, GridNpc.cs)
                    body.Redesignate = true;
                    ModLog.Write($"grid npcs: '{name}' is designated a {kind}: powered down to stand up again as one");
                    RigNote($"'{name}' is a {kind} now: it powers down and stands up again as one in a few seconds.");
                }
            }
        }
        catch (Exception e) { ModLog.Error("rig editor: designating a grid", e); }
    }

    /// <summary>A timer block that fired: on a machine, named "Rig: play &lt;clip&gt;", "Rig: loop &lt;clip&gt;" or "Rig:
    /// stop", it plays or stops that clip (the machine read from its grid if it hasn't been yet this session).</summary>
    internal static void MachineTimer(Session server, Entity block)
    {
        if (block == null || block.Scene == null) return;
        string name = "";
        try { name = Find<FunctionalBlockComponent>(block)?.DisplayName.ToString()?.Trim() ?? ""; } catch { }
        if (!name.StartsWith("Rig:", StringComparison.OrdinalIgnoreCase)) return;
        string what = name[4..].Trim();
        var grid = GridOf(block);
        if (grid == null || BodyGrids.Contains(grid) || GkGrids.Contains(grid)) return;   // (GK's copy: its timers are its own)
        var m = MachineFor(server, grid, false, out string why);
        if (m == null) { ModLog.Write($"machines: the timer '{name}' fired, but its grid is no machine ({why})"); return; }
        if (what.Equals("stop", StringComparison.OrdinalIgnoreCase)) { RigMachinePlay(m.Id, null, false); return; }
        bool loop = what.StartsWith("loop", StringComparison.OrdinalIgnoreCase);
        if (!loop && !what.StartsWith("play", StringComparison.OrdinalIgnoreCase)) { ModLog.Write($"machines: the timer '{name}' fired: its name should be \"Rig: play <clip>\", \"Rig: loop <clip>\" or \"Rig: stop\""); return; }
        string clip = what[4..].Trim();
        var rig = MachineRigOf(m.Name);
        string found = rig?.Clips.Keys.FirstOrDefault(k => k.Equals(clip, StringComparison.OrdinalIgnoreCase));
        if (found == null) { ModLog.Write($"machines: the timer '{name}' fired, but '{m.Name}' has no clip '{clip}' (its clips: {(rig == null ? "none" : string.Join(", ", rig.Clips.Keys))})"); return; }
        RigMachinePlay(m.Id, found, loop);
    }
}

/// <summary>Every timer block that fires: one named "Rig: ..." on a machine plays or stops a clip of it.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(TimerBlockServerComponent), "OnActivated")]
static class MachineTimerPatch
{
    static void Postfix(TimerBlockServerComponent __instance)
    {
        try
        {
            var block = __instance.Entity;
            RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.MachineTimer(server, block); } catch (Exception e) { ModLog.Error("machines: a timer block", e); } });
        }
        catch (Exception e) { ModLog.Error("machines: a timer block", e); }
    }
}
