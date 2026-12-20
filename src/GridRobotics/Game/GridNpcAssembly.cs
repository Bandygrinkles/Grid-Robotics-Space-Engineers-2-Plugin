using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Render;

namespace GridRobotics.Game;

/// <summary>
/// A powered-down grid NPC switched back on comes together magnetically before it stands up. WakeUp has stood it up
/// and taken its design at that pose (its grids held: moved by the mod, colliding with nothing); here its grids go back
/// to where they lay and fly together into that pose: they lift off and swirl round where it will stand, tumbling, and
/// are pulled in one after another, faster and faster as a magnet pulls, the torso first, then what hangs from it, out
/// to the hands and head. L.A.S.E.R's Tesla lightning runs from the socket on the part each part hangs from to the joint
/// on it (they meet once it's in place), with the hand welder's sparks where it touches them (AssemblyFx), and the game's
/// welder sound plays. When the last part is in place its old grids
/// go and the NPC stands there, in that pose (StandUpAgain). Its joints may snap on the way: the design was taken
/// before, so the NPC stands whole all the same.
/// </summary>
public static partial class GridNpc
{
    static bool Reassemble => Tuning.B("grid_npc_reassemble", true);
    static float ReassembleSeconds => Math.Clamp(Tuning.F("grid_npc_reassemble_s", 4.5f), 1.5f, 20f);
    const float JointGap = 0.75f;   // m: a joint's two halves further apart in the pose (a piston's): its bolt runs middle to middle
    // a part's pull as it starts being drawn in (lifting off and swirling stay under it): from here, and while its joint
    // locks, the welder's sparks play where its bolt touches
    const float PullInStart = 0.3f;

    /// <summary>One body flying together (simulation thread).</summary>
    sealed partial class Assembly
    {
        public Entity Main; public string Name, Key, How; public WorldTransform At; public Design Design; public bool Fresh;   // (fresh: a paste, not a body switched back on)
        public List<Entity> Grids; public int[] Parent;
        public WorldTransform[] From, To;          // where each grid lay; its place in the standing pose
        public Vector3[] Local;                    // each grid's middle, in its own space (it flies and turns about that)
        public Vector3[] JointAt, SocketAt;        // its bolt's ends: on it (its own space), on the part it hangs from (that one's)
        public double Start, Length;
        public Vector3 Up, AxisA, AxisB; public Vector3D Middle; public float Size;
        public float[] Lift, LockAt, Radius, Height, Speed, Phase, Spin; public Vector3[] SpinAxis;   // each part's flight
        public BoundingBoxI[] Box;                 // each grid's blocks' box in its own cells (the client draws the game's highlight outline round it)
    }

    /// <summary>What the client draws of one: each part's middle now, its bolt's ends (the joint on it, the socket on the
    /// part it hangs from), the part it hangs from, how hard it is being pulled in (0..1), the body's middle (for the
    /// sound); Over: it has stood up.</summary>
    sealed partial class ArcFrame { public Vector3D[] Points, Joint, Socket; public int[] Parent; public float[] Pull; public Vector3D Middle; public bool Over; public BoundingBoxI[] Box; public WorldTransform[] Wt; }

    static readonly List<Assembly> Assemblies = new();                            // simulation thread
    static readonly HashSet<Entity> Assembling = new();                           // their grids (simulation thread)
    static readonly ConcurrentDictionary<Entity, ArcFrame> AssemblyArcs = new();  // for the client, by main grid
    static readonly Dictionary<Entity, (Keen.VRage.Audio.IAudioEventInstance Sound, double Since)> WeldSounds = new();   // client
    static readonly Random ArcRandom = new();                                     // client
    static readonly ColorSRGB ArcGlow = Fx.Hex("2F6BFF", 0.55f), ArcCore = Fx.Hex("D2E8FF"), ArcSpark = Fx.Hex("6FA8FF", 0.8f);
    static bool _assemblyErrLogged;

    static int DepthOf(Design d, int i)
    {
        int k = 0;
        for (int p = d.Parts[i].Parent; p >= 0 && k < 64; p = d.Parts[p].Parent) k++;
        return k;
    }

    static Vector3D CentreOf(in WorldTransform w, Vector3 local) => w.Position + (Vector3D)Vector3.Transform(local, w.Orientation);

    static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    /// <summary>
    /// Server: the body (grids in design order, just stood up in its pose and its design taken) flies together from where
    /// it lay (slumped). False if it can't (then it stands up at once, as before).
    /// </summary>
    static bool StartAssembly(Session server, Entity main, string name, string key, WorldTransform at, List<Entity> grids, Design design,
                              Dictionary<Entity, WorldTransform> slumped, string how, bool fresh = false)
    {
        int n = grids.Count;
        if (n == 0 || design.Parts.Count != n) return false;
        var rnd = new Random(unchecked(Environment.TickCount ^ main.GetHashCode()));
        var a = new Assembly
        {
            Main = main, Name = name, Key = key, How = how, At = at, Design = design, Grids = grids, Length = ReassembleSeconds, Fresh = fresh,
            Parent = new int[n], From = new WorldTransform[n], To = new WorldTransform[n], Local = new Vector3[n],
            Lift = new float[n], LockAt = new float[n], Radius = new float[n], Height = new float[n],
            Speed = new float[n], Phase = new float[n], Spin = new float[n], SpinAxis = new Vector3[n],
        };
        a.Up = Vector3.Normalize(Vector3.Transform(Vector3.Up, at.Orientation));
        a.AxisA = Vector3.Normalize(Vector3.Cross(a.Up, MathF.Abs(a.Up.Y) < 0.9f ? Vector3.Right : Vector3.Forward));
        a.AxisB = Vector3.Cross(a.Up, a.AxisA);
        int deepest = 0;
        for (int i = 0; i < n; i++)
        {
            var g = grids[i];
            a.To[i] = g.Data.GetWorldTransform();                              // its place in the standing pose (just put there)
            a.From[i] = slumped.TryGetValue(g, out var lay) ? lay : a.To[i];   // where it lay
            a.Parent[i] = design.Parts[i].Parent;
            deepest = Math.Max(deepest, DepthOf(design, i));
            var blocks = BlocksOf(g);
            var sum = Vector3D.Zero;
            foreach (var blk in blocks) sum += blk.Data.GetWorldTransform().Position;
            a.Local[i] = blocks.Count == 0 ? Vector3.Zero
                : Vector3.Transform((Vector3)(sum / blocks.Count - a.To[i].Position), Quaternion.Inverse(a.To[i].Orientation));
        }
        // each part's bolt: from the socket on the part it hangs from to the joint on it (its joint's two halves, which meet
        // in the pose), else (no joint read, or one whose halves stay apart: a piston's) from that part's middle to its own
        a.JointAt = (Vector3[])a.Local.Clone();
        a.SocketAt = new Vector3[n];
        int jointed = 0, links = 0;
        for (int i = 0; i < n; i++)
        {
            int p = a.Parent[i];
            if (p < 0 || p >= n) continue;
            links++;
            a.SocketAt[i] = a.Local[p];
            var part = design.Parts[i];
            if (part.PivotOwn is not Matrix own || part.PivotParent is not Matrix socket) continue;
            if ((CentreOf(a.To[i], own.Translation) - CentreOf(a.To[p], socket.Translation)).Length() > JointGap) continue;
            a.JointAt[i] = own.Translation;
            a.SocketAt[i] = socket.Translation;
            jointed++;
        }
        // the body as it will stand: its middle and its size (how far its parts swirl out)
        var ends = new Vector3D[n];
        for (int i = 0; i < n; i++) ends[i] = CentreOf(a.To[i], a.Local[i]);
        a.Middle = ends.Aggregate(Vector3D.Zero, (s, p) => s + p) / n;
        a.Size = Math.Max(1f, (float)ends.Max(p => (p - a.Middle).Length()));
        for (int i = 0; i < n; i++)
        {
            int depth = DepthOf(design, i);
            a.Lift[i] = 0.10f + 0.12f * (float)rnd.NextDouble();
            // the torso comes together first, then what hangs from it, outwards: each part pulled in after the one it hangs from
            a.LockAt[i] = 0.46f + 0.44f * (deepest == 0 ? 0f : depth / (float)deepest) + 0.05f * (float)rnd.NextDouble();
            a.Radius[i] = a.Size * (0.75f + 0.6f * (float)rnd.NextDouble()) + 0.5f;
            a.Height[i] = a.Size * (0.15f + 0.55f * (float)rnd.NextDouble());
            a.Speed[i] = (0.6f + 0.8f * (float)rnd.NextDouble()) * (rnd.Next(2) == 0 ? -1f : 1f);
            var off = (Vector3)(CentreOf(a.From[i], a.Local[i]) - a.Middle);
            a.Phase[i] = MathF.Atan2(Vector3.Dot(off, a.AxisB), Vector3.Dot(off, a.AxisA));   // (it swirls on from where it lay)
            a.Spin[i] = 0.7f + 1.5f * (float)rnd.NextDouble();
            var axis = new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f);
            a.SpinAxis[i] = axis.LengthSquared() < 1e-4f ? a.Up : Vector3.Normalize(axis);
            if (depth == 0)   // the torso hovers near its place, turning slowly; the rest swirl round it
            {
                a.Radius[i] = 0.25f * a.Size;
                a.Height[i] = 0.1f * a.Size;
                a.Spin[i] *= 0.4f;
            }
            // a player sitting in it (kept seated: their view rides on it): it swirls close in and barely tumbles
            if (Reseats.Any(r => r.OldGrid == grids[i]))
            {
                a.Radius[i] = MathF.Min(a.Radius[i], 0.35f * a.Size);
                a.Spin[i] *= 0.15f;
                a.Speed[i] *= 0.5f;
            }
        }
        // back where they lay (still held: moved by the mod, colliding with nothing), to fly together from there
        for (int i = 0; i < n; i++)
        {
            Assembling.Add(grids[i]);
            if (Live(grids[i])) try { grids[i].Data.SetWorldTransform(a.From[i]); } catch { }
        }
        a.Start = ServerClock.Elapsed.TotalSeconds;
        Assemblies.Add(a);
        ModLog.Write(fresh
            ? $"grid npcs: a pasted '{name}' assembles where it was placed ({n} grid(s) fly together in {a.Length:0.0} s, the torso first; size {a.Size:0.0} m; {jointed} of {links} bolt(s) joint to socket)"
            : $"grid npcs: a powered-down '{name}' is switched back on: reassembling ({n} grid(s) fly together in {a.Length:0.0} s, the torso first; size {a.Size:0.0} m; {jointed} of {links} bolt(s) joint to socket)");
        Notices.Enqueue($"'{Hud.Name(name)}' is {(fresh ? "assembling" : "reassembling")}");
        return true;
    }

    /// <summary>
    /// Where part i is at t (0..1 of the flight): lifting off from where it lay, swirling round where the body will stand
    /// (tumbling), pulled in faster and faster (as a magnet pulls) to its place in the pose, then held there. pull: how
    /// hard it is being drawn in (0..1; the arcs' strength), a last flash as it locks in.
    /// </summary>
    static WorldTransform Flight(Assembly a, int i, double t, out float pull)
    {
        var to = a.To[i];
        double lockAt = a.LockAt[i];
        if (t >= lockAt) { pull = (float)Math.Max(0, 1 - (t - lockAt) / 0.06); return to; }   // in place
        var from = a.From[i];
        double secs = t * a.Length;
        // its swirl round the body's middle, bobbing
        double ang = a.Phase[i] + a.Speed[i] * secs;
        var round = a.AxisA * (float)Math.Cos(ang) + a.AxisB * (float)Math.Sin(ang);
        double bob = Math.Sin(secs * 1.7 + a.Phase[i]) * 0.15;
        var orbit = a.Middle + (Vector3D)(round * a.Radius[i]) + (Vector3D)(a.Up * (float)(a.Height[i] + bob));
        // tumbling as it floats
        var floating = Quaternion.Normalize(Quaternion.Concatenate(from.Orientation, Quaternion.CreateFromAxisAngle(a.SpinAxis[i], (float)(a.Spin[i] * secs))));
        double lift = a.Lift[i], pullFrom = Math.Max(lift, lockAt - 0.3);
        Vector3D centre; Quaternion q;
        if (t < lift)
        {
            double s = Smooth(t / lift);
            var start = CentreOf(from, a.Local[i]);
            centre = start + (orbit - start) * s;
            q = Quaternion.Slerp(from.Orientation, floating, (float)s);
            pull = 0.2f * (float)s;
        }
        else if (t < pullFrom) { centre = orbit; q = floating; pull = 0.12f; }
        else
        {
            double s = (t - pullFrom) / (lockAt - pullFrom);
            double e = s * s * s;   // drawn in faster and faster
            centre = orbit + (CentreOf(to, a.Local[i]) - orbit) * e;
            q = Quaternion.Slerp(floating, to.Orientation, (float)Smooth(s * 1.15));   // (turned into place a little before it arrives)
            pull = PullInStart + (1f - PullInStart) * (float)s;
        }
        q = Quaternion.Normalize(q);
        return new WorldTransform(centre - (Vector3D)Vector3.Transform(a.Local[i], q), q);
    }

    /// <summary>Server, every tick: each body flying together moved on; when its last part is in place it stands up.</summary>
    static void TickAssemblies(Session server)
    {
        if (Assemblies.Count == 0) return;
        double now = ServerClock.Elapsed.TotalSeconds;
        for (int k = Assemblies.Count - 1; k >= 0; k--)
        {
            var a = Assemblies[k];
            double t = (now - a.Start) / a.Length;
            int n = a.Grids.Count;
            if (a.Box == null)
            {
                a.Box = new BoundingBoxI[n];
                for (int i = 0; i < n; i++)
                {
                    var mn = new Vector3I(int.MaxValue); var mx = new Vector3I(int.MinValue); bool any = false;
                    try
                    {
                        foreach (var blk in BlocksOf(a.Grids[i]))
                        {
                            var cube = blk.TryGet<CubeBlockComponent>();
                            if (cube == null) continue;
                            mn = Vector3I.Min(mn, cube.AABB.Min); mx = Vector3I.Max(mx, cube.AABB.Max); any = true;
                        }
                    }
                    catch { }
                    a.Box[i] = any ? new BoundingBoxI(mn, mx) : new BoundingBoxI(Vector3I.Zero, Vector3I.One);
                }
            }
            var points = new Vector3D[n];
            var pull = new float[n];
            var ws = new WorldTransform[n];
            for (int i = 0; i < n; i++)
            {
                var w = ws[i] = a.Portal ? PortalFlight(a, i, Math.Min(t, 1.0), out pull[i]) : Flight(a, i, Math.Min(t, 1.0), out pull[i]);   // (through a warp portal: GridNpcPortal.cs)
                points[i] = CentreOf(w, a.Local[i]);
                var g = a.Grids[i];
                if (Live(g)) try { g.Data.SetWorldTransform(w); } catch { }
            }
            var joints = new Vector3D[n];
            var sockets = new Vector3D[n];
            for (int i = 0; i < n; i++)
            {
                joints[i] = CentreOf(ws[i], a.JointAt[i]);
                int p = a.Parent[i];
                sockets[i] = p >= 0 && p < n ? CentreOf(ws[p], a.SocketAt[i]) : joints[i];
            }
            bool done = t >= 1.0;
            float[] aura = null, size = null;
            if (a.Portal) { aura = new float[n]; size = new float[n]; PortalFrame(a, Math.Min(t, 1.0), pull, aura, size); }   // (no bolt to a part still in the portal; its aura)
            float open = a.Portal ? PortalOpenAt(a, Math.Min(t, 1.0)) : 0f;
            AssemblyArcs[a.Main] = new ArcFrame
            {
                Points = points, Joint = joints, Socket = sockets, Parent = a.Parent, Pull = pull, Middle = a.Middle, Over = done, Box = a.Box, Wt = ws,
                Portal = a.Portal, Suck = a.Reverse, PortalAt = a.PortalAt, PortalN = a.PortalN, PortalUp = a.PortalUp,
                PortalR = a.Engulf ? a.PortalR * (0.1f + 0.9f * open) : a.PortalR,   // (from its Grid Warper: grown round the body as it opens)
                PortalOpen = open, Aura = aura, Size = size,
            };
            if (!done) continue;
            Assemblies.RemoveAt(k);
            foreach (var g in a.Grids) Assembling.Remove(g);
            // drawn into its portal where it left: out of one where it goes (GridNpcPortal.cs)
            if (a.Reverse)
            {
                try { WarpThrough(server, a); }
                catch (Exception e) { ModLog.Error($"grid npc: a '{a.Name}' through its portal", e); foreach (var g in a.Grids) SimulateAgain(g); }
                continue;
            }
            int missing = a.Grids.Count(g => !Live(g));
            ModLog.Write($"grid npcs: a '{a.Name}' has flown together ({(missing > 0 ? $"{missing} of its grid(s) gone on the way; " : "")}its design was taken before): it stands up");
            try { StandUpAgain(server, a.Name, a.Key, a.At, a.Grids, a.Design, a.How, a.Fresh); }
            catch (Exception e)
            {
                ModLog.Error($"grid npc: standing a reassembled '{a.Name}' up", e);
                foreach (var g in a.Grids) SimulateAgain(g);
            }
        }
    }

    /// <summary>
    /// Client frame: the bodies flying together: lightning from the socket on each part's parent to its joint while it
    /// flies (flickering, steadier as it comes in), with the welder's sparks where it touches them while the part is
    /// pulled in and as its joint locks (AssemblyFx; without its effects, the old lines), and the game's welder sound at
    /// the body's middle.
    /// </summary>
    static void DrawAssemblies(double now)
    {
        foreach (var kv in AssemblyArcs)
        {
            var f = kv.Value;
            WeldSounds.TryGetValue(kv.Key, out var weld);
            // the warp portal (GridNpcPortal.cs, WarpPortalFx.cs)
            try
            {
                if (f.Portal || f.Over) WarpPortalFx.Frame(kv.Key, f.Portal && !f.Over, f.PortalAt, f.PortalN, f.PortalUp, f.PortalR, f.Over ? 0f : f.PortalOpen, f.Suck, now);
                if (f.Portal && !f.Over && f.Aura != null) WarpPortalFx.Auras(kv.Key, f.Points, f.Aura, f.Size, f.Box, f.Wt);
            }
            catch (Exception e) { if (!_assemblyErrLogged) { _assemblyErrLogged = true; ModLog.Error("grid npcs: drawing a warp portal", e); } }
            if (f.Over)
            {
                AssemblyFx.Hide(kv.Key);
                if (weld.Sound != null) Audio.Stop(weld.Sound);
                WeldSounds.Remove(kv.Key);
                AssemblyArcs.TryRemove(kv.Key, out _);
                continue;
            }
            // the welder's sound, started again if it ends before the body is together
            if (weld.Sound == null || (!weld.Sound.IsPlaying && now - weld.Since > 0.5))
            {
                if (weld.Sound != null) Audio.Stop(weld.Sound);
                if (weld.Since == 0 || now - weld.Since > 0.5) WeldSounds[kv.Key] = (Audio.Start("snd_assembly_weld", f.Middle), now);
            }
            else Audio.Place(weld.Sound, f.Middle);
            bool fx = AssemblyFx.Ready();
            for (int i = 0; i < f.Points.Length; i++)
            {
                int p = f.Parent[i];
                float pull = f.Pull[i];
                if (p < 0 || p >= f.Points.Length || pull < 0.05f) continue;
                var from = f.Socket?[i] ?? f.Points[p];
                var to = f.Joint?[i] ?? f.Points[i];
                // through a warp portal: nothing between the parts while one is drawn toward the other (its gravity beam
                // removed); the lightning and sparks weld it on
                if (f.Portal && pull < PullInStart) continue;
                if (fx && AssemblyFx.Arc(kv.Key, i, from, to, f.Points[p], f.Points[i], pull, pull >= PullInStart, now)) continue;
                fx = false;
                if (ArcRandom.NextDouble() > 0.35 + 0.6 * pull) continue;   // (it flickers: stronger, steadier as it is pulled in)
                Bolt(to, from, pull);
            }
            if (fx) AssemblyFx.EndFrame(kv.Key);
        }
    }

    /// <summary>A lightning bolt from one point to another: jagged (pinned at both ends), a blue glow round a white-blue
    /// core, now and then a fork off its middle, and a glow where it touches.</summary>
    internal static void Bolt(Vector3D from, Vector3D to, float strength)
    {
        var d = to - from;
        double len = d.Length();
        if (len < 0.05) return;
        var dir = (Vector3)(d / len);
        var p1 = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        var p2 = Vector3.Cross(dir, p1);
        int n = Math.Clamp((int)(len / 0.22), 4, 16);
        double amp = Math.Min(0.4, len * 0.14);
        Vector3D Jag(double scale) => (Vector3D)((p1 * (float)(ArcRandom.NextDouble() * 2 - 1) + p2 * (float)(ArcRandom.NextDouble() * 2 - 1)) * (float)scale);
        float glow = 0.04f + 0.06f * strength, core = 0.01f + 0.014f * strength;
        var prev = from;
        var mid = from;
        for (int k = 1; k <= n; k++)
        {
            double f = (double)k / n;
            var pt = from + d * f;
            if (k < n) pt += Jag(amp * Math.Sin(f * Math.PI));
            Fx.Line(prev, pt, ArcGlow, glow);
            Fx.Line(prev, pt, ArcCore, core);
            if (k == n / 2) mid = pt;
            prev = pt;
        }
        if (ArcRandom.NextDouble() < 0.4)
        {
            var bend = mid + d * (0.08 + 0.1 * ArcRandom.NextDouble()) + Jag(len * 0.12);
            var tip = bend + d * (0.06 + 0.08 * ArcRandom.NextDouble()) + Jag(len * 0.12);
            Fx.Line(mid, bend, ArcGlow, glow * 0.7f); Fx.Line(mid, bend, ArcCore, core * 0.7f);
            Fx.Line(bend, tip, ArcGlow, glow * 0.5f); Fx.Line(bend, tip, ArcCore, core * 0.5f);
        }
        Fx.Glow(from, 0.05f + 0.07f * strength, ArcSpark);
        Fx.Glow(to, 0.05f + 0.07f * strength, ArcSpark);
    }

    /// <summary>Client: the world closed: the welder sounds stop, nothing left to draw.</summary>
    static void ClearAssemblies()
    {
        foreach (var w in WeldSounds.Values) try { if (w.Sound != null) Audio.Stop(w.Sound); } catch { }
        WeldSounds.Clear();
        AssemblyArcs.Clear();
        AssemblyFx.Clear();
        WarpPortalFx.Clear();
    }
}
