using System;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK's copy kept free of the game's "phantom forces". What the game's code shows, and what the mod did against it:
///
/// - A part set somewhere off the physics is moved there by the physics over its next step (TransformDriven: a turn under
///   90 degrees and a move under 5.5 m by speed), at no more than the world's speeds; the mod ran before that step and then
///   pinned each held part where the step had left it. A big turn ended part way: the start pose stood off its joints
///   (head 1 1.49 m) and each joint snapped its part back once it was on the physics. Now every part stays off the physics,
///   set there again each tick, until all are where the pose has them (GkPlacing).
/// - A part off the physics keeps the speed it was last moved at: the physics leaves its speed as it was when it is set
///   less than 5e-5 m and 5e-5 rad from where it is (its SceneSettings' DistanceThresholdForSettingVelocities and
///   AngleThresholdForSettingVelocities), and a part put back on the physics takes that speed, not one the mod writes in
///   the same tick. Set back after a part was pulled off, a part moved 3.3 m in a step went on at 200 m/s; held parts went
///   to and fro by their last move each tick, "vibrating rapidly", and threw what hung from them; one grabbed flew off at
///   that speed. Now every part off the physics is set each tick a hair to one side of its place and then the other
///   (GkKinHold): its speed is always set afresh, a few millimetres a second at most.
/// - The game solves its joints with a direct solver that changes a body's speed by at most half a metre a second a step
///   (its own ConstraintGroupDirectSolverSettings). The mod changed single parts' speeds by many metres a second in a tick
///   (a drag, a turn, its speed caps, its damping, its dampener, the floor's catch): the parts joined to them couldn't follow,
///   their joints stretched and threw them back. Now every such change is given to a whole set of parts joined by their
///   joints at once (GkAssemblies: a change the joints never feel), and a drag that something hangs from by a free joint
///   changes no faster than the joint can carry (GkKick).
/// - What is left of the physics' own doing is told to the log: a part it sped up by itself (GkPhantomCheck).
/// </summary>
public static partial class GridNpc
{
    sealed partial class GkCopy
    {
        public WorldTransform?[] PlaceTo; public int PlaceTicks; public bool PlaceTold;   // a pose being set: each part's place
        public WorldTransform[] TickAt; public bool[] TickHad;                          // where each grid was as the tick began
        public Vector3[] VelOut, AngOut; public bool[] OutHad; public int OutTick = -10;   // each grid's speeds as the mod left them
        public int PhantomTold, PhantomCount, PhantomSaid; public double PhantomAt;
        public Vector3 KinVel; public float KinSpin;                                    // a drag off the physics: its speed and turn last tick
        public bool DragTold;
        public WorldTransform[] KinWant, KinSeen; public bool[] KinHas; public int KinFlip;   // each part off the physics: where the mod keeps it, and where it was last seen (GkKinHold)
        public Vector3[] KinAxis;                                                                     // each part's longest side (its own space): what its nudge turns it about
        public int PlaceSteady;                                                                       // ticks running that every part of a pose being set was there
        public bool KinSlowTold;
    }

    /// <summary>The game's physics step (s).</summary>
    const float GkStep = 1f / 60f;
    /// <summary>The most a drag changes a speed in a tick where a joint has to carry the change (m/s): the game's direct solver
    /// changes a body's speed by half a metre a second a step at most (MaxLinearAccelerationPerSubStep).</summary>
    const float GkKick = 0.5f;
    /// <summary>How far a part off the physics is set to one side of its place and then the other, each tick (m; its turn:
    /// GkNudgeA, rad): twice it, the move from one to the next, is over the 5e-5 below which the physics leaves the part's speed
    /// as it was, with room for the physics' own float rounding.</summary>
    const float GkNudge = 5e-5f, GkNudgeA = 4e-5f;

    // ---- a pose set exactly ----
    /// <summary>A pose being set (GkPose, a looped throw put back): every part in it off the physics and set where the pose
    /// has it again each tick until all are there (true: not yet, nothing else this tick). Nothing goes on the physics off its
    /// joints.</summary>
    static bool GkPlacing(GkCopy c)
    {
        var to = c.PlaceTo;
        if (to == null) return false;
        c.OutTick = -10;   // (its speeds before the pose are no measure of what the physics does after it)
        if (c.PlaceTicks == 0) c.PlaceSteady = 0;
        int left = 0;
        for (int i = 0; i < c.Grids.Length && i < to.Length; i++)
        {
            if (to[i] is not WorldTransform w) continue;
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            try
            {
                // (off the physics first: one with a docked part locked to it (GkDockWeld) waits a tick for that lock to be let go,
                // GridNpcGkWeld.cs)
                if (g.Data.Has<IsSimulated>() && !GkSimOff(c, i)) { left++; continue; }
                // (there, give or take the nudge GkKinHold sets it with: turned about its centre of mass, a big grid's own
                // origin moves by more than the millimetre, and its pose was never seen as set: 90 ticks every time)
                if (!GkThere(g.Data.GetWorldTransform(), w, GkNudgeReach(c, i, g, in w))) left++;
                // (set every tick, not only while it is away: one left alone once there went on at the speed of its last
                // move and back, to and fro. GkKinHold sets it afresh each tick)
                GkKinTo(c, i, in w);
            }
            catch { }
        }
        c.PlaceTicks++;
        // (all there twice running: the tick after they came there the move's speed was taken off them, GkKinHold)
        c.PlaceSteady = left > 0 ? 0 : c.PlaceSteady + 1;
        if (c.PlaceSteady < 2 && c.PlaceTicks < 90)
        {
            if ((c.PlaceTicks & 1) == 0) GkTell(c);
            return true;
        }
        if (!c.PlaceTold || left > 0)
        {
            c.PlaceTold = true;
            ModLog.Write(left > 0 ? $"rig editor (GK): '{c.Name}': {left} part(s) still not where its pose sets them after {c.PlaceTicks} ticks: left where they are"
                                  : $"rig editor (GK): '{c.Name}' set in its pose exactly ({c.PlaceTicks} tick(s); every part off the physics until all were there: the physics moves a part set somewhere over its next step, a big turn over a few)");
        }
        c.PlaceTo = null;
        return false;
    }

    /// <summary>Are two places the same (a millimetre, a sixth of a degree: clear of the float noise in a turn the physics
    /// made)?</summary>
    static bool GkThere(in WorldTransform a, in WorldTransform b, float more = 0f) =>
        (a.Position - b.Position).LengthSquared() < (1e-3 + more) * (1e-3 + more) && MathF.Abs(Quaternion.Dot(a.Orientation, b.Orientation)) > 1f - 1e-6f;

    /// <summary>How far GkKinHold's nudge (two of them, the most it sets) takes part i's origin from w.</summary>
    static float GkNudgeReach(GkCopy c, int i, Entity g, in WorldTransform w)
    {
        var up = Vector3.Transform(Vector3.Up, c.Stage.Orientation);
        var n = GkNudged(g, w, GkKinAxis(c, i), 2f, up);
        float d = (float)(n.Position - w.Position).Length();
        return float.IsFinite(d) ? d : 0f;
    }

    // ---- parts off the physics kept where the mod has them ----
    /// <summary>As the tick begins (before the mod moves anything): where each part is.</summary>
    static void GkKinBegin(GkCopy c)
    {
        int n = c.Grids?.Length ?? 0;
        if (c.KinWant == null || c.KinWant.Length != n)
        {
            c.KinWant = new WorldTransform[n]; c.KinSeen = new WorldTransform[n]; c.KinHas = new bool[n];
        }
        c.KinFlip++;
        c.Leaving.Clear();   // (parts waiting to come off the physics: told afresh each tick, GkSimOff)
        for (int i = 0; i < n; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            try { c.KinSeen[i] = g.Data.GetWorldTransform(); } catch { }
        }
    }

    /// <summary>This tick's side of a nudge (+1, -1 by turns).</summary>
    static float GkKinSide(GkCopy c) => (c.KinFlip & 1) == 0 ? 1f : -1f;

    /// <summary>Part i, off the physics, kept at w from now (GkKinHold sets it so each tick); set there at once if it isn't (what
    /// the tick does next sees it there).</summary>
    static void GkKinTo(GkCopy c, int i, in WorldTransform w)
    {
        var g = i >= 0 && i < c.Grids.Length ? c.Grids[i] : null;
        if (g == null || !Live(g)) return;
        if (c.KinWant == null || i >= c.KinWant.Length) { g.Data.SetWorldTransform(in w); return; }
        // (kept where it was kept last tick: left to GkKinHold, which sets it once; a new place: set now, as before)
        bool same = c.KinHas[i] && c.KinWant[i].Position == w.Position && c.KinWant[i].Orientation == w.Orientation;
        c.KinWant[i] = w; c.KinHas[i] = true;
        if (!same) g.Data.SetWorldTransform(in w);
        c.KinSeen[i] = g.Data.GetWorldTransform();   // (moved from here by other code later this tick: that place is kept, GkKinHold)
    }

    /// <summary>
    /// The tick's last word on the parts off the physics: each set where the mod keeps it (by GkKinTo; moved there by other
    /// code of the mod's since, a clip playing or a joint turned; or where it was when it came off the physics), a hair to one
    /// side (this tick's, GkKinSide): the physics moves it there by speed over its step, and so sets that speed afresh every
    /// tick. Left alone, a part keeps the speed of its last move and goes on, and a part put back on the physics takes that
    /// speed with it.
    /// </summary>
    static void GkKinHold(GkCopy c)
    {
        if (c.KinWant == null || c.KinWant.Length != c.Grids.Length) return;
        float s = GkKinSide(c);
        var up = Vector3.Transform(Vector3.Up, c.Stage.Orientation);
        for (int i = 0; i < c.Grids.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) { c.KinHas[i] = false; continue; }
            try
            {
                if (g.Data.Has<IsSimulated>()) { c.KinHas[i] = false; continue; }   // (on the physics: its speed is its own)
                // (just off the physics, or moved since it was last seen by code of the mod's that sets places itself: kept where
                // it is now)
                var now = g.Data.GetWorldTransform();
                if (!c.KinHas[i] || now.Position != c.KinSeen[i].Position || now.Orientation != c.KinSeen[i].Orientation) { c.KinWant[i] = now; c.KinHas[i] = true; }
                // (right on its place, as it is the step after a move has brought it there or as it comes off the physics: a
                // nudge twice as far, past the physics' 5e-5 by itself, so that move's speed is taken off it at once)
                var want = c.KinWant[i];
                static float Off(Quaternion a, Quaternion b) => MathF.Min(MathF.Max(MathF.Max(MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y)), MathF.Max(MathF.Abs(a.Z - b.Z), MathF.Abs(a.W - b.W))),
                                                                          MathF.Max(MathF.Max(MathF.Abs(a.X + b.X), MathF.Abs(a.Y + b.Y)), MathF.Max(MathF.Abs(a.Z + b.Z), MathF.Abs(a.W + b.W))));   // (q and -q: one turn)
                bool on = (now.Position - want.Position).LengthSquared() < 1e-10 && Off(now.Orientation, want.Orientation) < 2e-6f;
                var w = GkNudged(g, want, GkKinAxis(c, i), on ? 2f * s : s, up);
                if (GkOk(in w)) g.Data.SetWorldTransform(in w);
            }
            catch { }
        }
    }

    /// <summary>w turned by s * GkNudgeA about the grid's own axis through its centre of mass, and moved |s| * GkNudge on the
    /// way that turn moves its origin (else up): s is the side (+/-) and how many nudges.</summary>
    static WorldTransform GkNudged(Entity g, in WorldTransform w, Vector3 axisLocal, float s, Vector3 up)
    {
        var com = GkCom(g, w);
        var ax = Vector3.Transform(axisLocal, w.Orientation);
        var rot = Matrix.CreateFromAxisAngle(ax, s * GkNudgeA);
        var rel = (Vector3)(w.Position - com);
        var relT = Vector3.Transform(rel, rot);
        var d = relT - rel;
        var dir = d.LengthSquared() > 1e-16f ? Vector3.Normalize(d) : up * MathF.Sign(s);
        var ori = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.CreateFromQuaternion(w.Orientation) * rot));
        return new WorldTransform(com + (Vector3D)relT + (Vector3D)(dir * (GkNudge * MathF.Abs(s))), ori);
    }

    /// <summary>Part i's longest side (its own space): its nudge turns it about that, so its far ends move least.</summary>
    static Vector3 GkKinAxis(GkCopy c, int i)
    {
        if (c.KinAxis == null || c.KinAxis.Length != c.Grids.Length)
        {
            c.KinAxis = new Vector3[c.Grids.Length];
            for (int k = 0; k < c.KinAxis.Length; k++)
            {
                c.KinAxis[k] = Vector3.Up;
                try
                {
                    if (k >= c.EditorParts.Length) continue;
                    var (_, bh) = BoundOf(PartBoxes(c.EditorParts[k]));
                    c.KinAxis[k] = bh.X >= bh.Y && bh.X >= bh.Z ? Vector3.Right : bh.Z >= bh.Y ? Vector3.Backward : Vector3.Up;
                }
                catch { }
            }
        }
        return i >= 0 && i < c.KinAxis.Length ? c.KinAxis[i] : Vector3.Up;
    }

    /// <summary>An unmapped grid (no part of the editor's: kept on the part it is built on), off the physics, set at w with this
    /// tick's nudge (GkKinHold's, for the same reason).</summary>
    static void GkKinPut(GkCopy c, Entity g, in WorldTransform w)
    {
        var up = Vector3.Transform(Vector3.Up, c.Stage.Orientation);
        var at = GkNudged(g, w, Vector3.Up, GkKinSide(c), up);
        if (GkOk(in at)) g.Data.SetWorldTransform(in at);
    }

    // ---- how each grid moves this tick ----
    /// <summary>Where each grid is as the tick begins (before the mod moves anything).</summary>
    static void GkTickStart(GkCopy c)
    {
        int n = c.Grids.Length;
        if (c.TickAt == null || c.TickAt.Length != n) { c.TickAt = new WorldTransform[n]; c.TickHad = new bool[n]; }
        for (int i = 0; i < n; i++)
        {
            var g = c.Grids[i];
            c.TickHad[i] = g != null && Live(g);
            if (c.TickHad[i]) c.TickAt[i] = g.Data.GetWorldTransform();
        }
    }

    /// <summary>A grid's centre of mass (world).</summary>
    static Vector3D GkCom(Entity g, in WorldTransform wt) =>
        g.Data.TryGet<RigidBodyMassProperties>(out var mp) ? wt.Position + (Vector3D)Vector3.Transform(mp.CenterOfMass, wt.Orientation) : wt.Position;

    /// <summary>A part off the physics: how it moves in the step to come (what the mod has moved it by this tick, over that
    /// step; set further than the physics moves by speed: a jump, no speed).</summary>
    static (Vector3 V, Vector3 W, Vector3D Com) GkKinMotion(GkCopy c, int i)
    {
        var g = c.Grids[i]; var wt = g.Data.GetWorldTransform(); var com = GkCom(g, wt);
        if (c.TickAt == null || i >= c.TickAt.Length || !c.TickHad[i]) return (Vector3.Zero, Vector3.Zero, com);
        var was = c.TickAt[i]; var comWas = GkCom(g, was);
        var moved = (Vector3)(com - comWas);
        if (moved.LengthSquared() >= 5.5f * 5.5f) return (Vector3.Zero, Vector3.Zero, com);
        var d = Quaternion.Normalize(wt.Orientation * Quaternion.Conjugate(was.Orientation));
        if (d.W < 0f) d = new Quaternion(-d.X, -d.Y, -d.Z, -d.W);
        var ax = new Vector3(d.X, d.Y, d.Z); float s = ax.Length();
        float ang = 2f * MathF.Atan2(s, d.W);
        if (ang >= MathF.PI * 0.5f) return (Vector3.Zero, Vector3.Zero, com);
        var v = moved / GkStep;
        var w = s > 1e-7f ? ax / s * (ang / GkStep) : Vector3.Zero;
        if (!float.IsFinite(v.X + v.Y + v.Z + w.X + w.Y + w.Z)) return (Vector3.Zero, Vector3.Zero, com);
        return (v, w, com);
    }

    // ---- the copy's parts on the physics, in sets joined by their joints ----
    sealed class GkAsm
    {
        public readonly List<int> Parts = new(), Anchors = new();
        public bool Mixed;                              // hung from parts off the physics that move apart: left alone
        public Vector3 AV, AW; public Vector3D ACom;    // its anchors' motion (the frame its own is told in)
        public bool Anchored => Anchors.Count > 0;
    }
    static readonly List<GkAsm> _gkAsms = new();
    static int[] _gkAsmOf = Array.Empty<int>();

    /// <summary>Is part i joined to its parent by something the physics holds (its joint; a docked part's fixed joint)?</summary>
    static bool GkJoinedNow(GkCopy c, int i)
    {
        if (GkFixed(c, i)) return (c.DockFix != null && i < c.DockFix.Length && c.DockFix[i] != null) || GkDockWelded(c, i);
        var j = c.Joints != null && i < c.Joints.Length ? c.Joints[i] : null;
        try { return j != null && Live(j.Entity) && j.IsConnected; } catch { return false; }
    }

    /// <summary>The copy's parts on the physics in sets joined by their joints, each with the parts off the physics it hangs
    /// from (its anchors: held, frozen, or led by the mouse). A change given to a whole set at once (all its speeds alike, or
    /// all of them but its anchors' own motion scaled alike) is one its joints never feel.</summary>
    static List<GkAsm> GkAssemblies(GkCopy c)
    {
        int n = c.Grids.Length;
        var up = new int[n]; var sim = new bool[n];
        for (int i = 0; i < n; i++) { up[i] = i; var g = c.Grids[i]; sim[i] = g != null && Live(g) && g.Data.Has<IsSimulated>(); }
        int Root(int x) { while (up[x] != x) { up[x] = up[up[x]]; x = up[x]; } return x; }
        var links = new List<(int A, int B)>();
        for (int i = 1; i < n && i < c.EditorParts.Length; i++)
        {
            int p = c.EditorParts[i].Parent;
            if (p < 0 || p >= n || p == i || c.Grids[i] == null || c.Grids[p] == null || !Live(c.Grids[i]) || !Live(c.Grids[p]) || !GkJoinedNow(c, i)) continue;
            links.Add((i, p));
            if (sim[i] && sim[p]) { int a = Root(i), b = Root(p); if (a != b) up[a] = b; }
        }
        _gkAsms.Clear();
        if (_gkAsmOf.Length != n) _gkAsmOf = new int[n];
        var byRoot = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
        {
            _gkAsmOf[i] = -1;
            if (!sim[i]) continue;
            int r = Root(i);
            if (!byRoot.TryGetValue(r, out int at)) { at = _gkAsms.Count; byRoot[r] = at; _gkAsms.Add(new GkAsm()); }
            _gkAsmOf[i] = at; _gkAsms[at].Parts.Add(i);
        }
        foreach (var (a, b) in links)
        {
            if (sim[a] == sim[b]) continue;
            int s = sim[a] ? a : b, k = sim[a] ? b : a;
            var set = _gkAsms[_gkAsmOf[s]];
            if (!set.Anchors.Contains(k)) set.Anchors.Add(k);
        }
        foreach (var s in _gkAsms)
        {
            if (s.Anchors.Count == 0) continue;
            try
            {
                var (v, w, com) = GkKinMotion(c, s.Anchors[0]);
                s.AV = v; s.AW = w; s.ACom = com;
                for (int k = 1; k < s.Anchors.Count; k++)
                {
                    var (v2, w2, com2) = GkKinMotion(c, s.Anchors[k]);
                    var there = v + Vector3.Cross(w, (Vector3)(com2 - com));
                    if ((there - v2).LengthSquared() > 0.01f || (w - w2).LengthSquared() > 0.0004f) { s.Mixed = true; break; }
                }
            }
            catch { s.Mixed = true; }
        }
        return _gkAsms;
    }

    /// <summary>A free set's middle's speed (its parts' speeds weighed by their mass).</summary>
    static Vector3 GkSetV(GkCopy c, GkAsm s)
    {
        float m = 0f; var p = Vector3.Zero;
        foreach (int i in s.Parts)
        {
            var g = c.Grids[i];
            if (!g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            float mi = g.Data.TryGet<RigidBodyMassProperties>(out var mp) && mp.InvMass > 1e-12f ? 1f / mp.InvMass : 1f;
            m += mi; p += rb.LinearVelocity * mi;
        }
        return m > 0f ? p / m : Vector3.Zero;
    }

    /// <summary>A part's speed beside its set's frame (anchored: its anchors' motion there; free: none) and the frame's spin.</summary>
    static (Vector3 V, Vector3 W) GkFrame(GkAsm s, Entity g)
    {
        if (!s.Anchored) return (Vector3.Zero, Vector3.Zero);
        var com = GkCom(g, g.Data.GetWorldTransform());
        return (s.AV + Vector3.Cross(s.AW, (Vector3)(com - s.ACom)), s.AW);
    }

    /// <summary>A set's speeds changed as one: free, its middle's speed V made a * V and the rest of its motion scaled by k;
    /// anchored, all its motion beside its anchors' scaled by k. Either way no joint of it, nor between it and what it hangs
    /// from, is pulled on.</summary>
    static void GkSetScale(GkCopy c, GkAsm s, float a, float k, Vector3 V)
    {
        foreach (int i in s.Parts)
        {
            var g = c.Grids[i];
            if (!g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            Vector3 lv, av;
            if (s.Anchored) { var (fv, fw) = GkFrame(s, g); lv = fv + (rb.LinearVelocity - fv) * k; av = fw + (rb.AngularVelocity - fw) * k; }
            else { lv = V * a + (rb.LinearVelocity - V) * k; av = rb.AngularVelocity * k; }
            if (!float.IsFinite(lv.X + lv.Y + lv.Z + av.X + av.Y + av.Z) || (lv == rb.LinearVelocity && av == rb.AngularVelocity)) continue;
            rb.LinearVelocity = lv; rb.AngularVelocity = av;
            g.Data.Set(rb);
        }
    }

    /// <summary>Part i's reach from its middle (its box's half diagonal).</summary>
    static float GkReachOf(GkCopy c, int i)
    {
        if (c.Reach == null || c.Reach.Length != c.Grids.Length)
        {
            c.Reach = new float[c.Grids.Length];
            for (int k = 0; k < c.Reach.Length; k++)
            {
                c.Reach[k] = 1f;
                try { if (k < c.EditorParts.Length) { var (_, bh) = BoundOf(PartBoxes(c.EditorParts[k])); c.Reach[k] = MathF.Max(0.25f, bh.Length()); } } catch { }
            }
        }
        return i >= 0 && i < c.Reach.Length ? c.Reach[i] : 1f;
    }

    /// <summary>The fastest any part of a set goes (a point at its reach, beside its set's frame) against a speed and a
    /// spin's speed: how far its motion is to be scaled to keep inside them (1: it is).</summary>
    static float GkSetFit(GkCopy c, GkAsm s, float most, float spinMost = -1f)
    {
        float k = 1f;
        foreach (int i in s.Parts)
        {
            var g = c.Grids[i];
            if (!g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            var (fv, fw) = GkFrame(s, g);
            float lv = (rb.LinearVelocity - fv).Length(), av = (rb.AngularVelocity - fw).Length();
            if (lv > most) k = MathF.Min(k, most / lv);
            float wm = spinMost > 0f ? spinMost : most / GkReachOf(c, i);
            if (av > wm) k = MathF.Min(k, wm / av);
        }
        return k;
    }

    /// <summary>The world's speed limits on the copy, a set at a time (the editor's Speed limit).</summary>
    static void GkSpeedCap(GkCopy c, float vmax, float wmax)
    {
        foreach (var s in GkAssemblies(c))
        {
            if (s.Mixed) { GkCapEach(c, s, vmax, wmax); continue; }   // (hung from parts moving apart: each part kept inside them, as before)
            float k = GkSetFit(c, s, vmax, wmax);
            if (k < 1f) GkSetScale(c, s, k, k, s.Anchored ? Vector3.Zero : GkSetV(c, s));
        }
        // (grids of the copy no part took: their own, as before)
        foreach (var g in c.Spawned)
        {
            if (!Live(g) || Array.IndexOf(c.Grids, g) >= 0 || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            float lv = rb.LinearVelocity.Length(), av = rb.AngularVelocity.Length();
            if (lv <= vmax && av <= wmax) continue;
            if (lv > vmax) rb.LinearVelocity *= vmax / lv;
            if (av > wmax) rb.AngularVelocity *= wmax / av;
            g.Data.Set(rb);
        }
    }

    /// <summary>Each part of a set kept inside a speed and a spin by itself (a set hung from parts that move apart, where no
    /// change to it all at once fits; wmax below 0: the speed over its reach).</summary>
    static void GkCapEach(GkCopy c, GkAsm s, float vmax, float wmax)
    {
        foreach (int i in s.Parts)
        {
            var g = c.Grids[i];
            if (!g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            float lv = rb.LinearVelocity.Length(), av = rb.AngularVelocity.Length(), wm = wmax > 0f ? wmax : vmax / GkReachOf(c, i);
            if (lv <= vmax && av <= wm) continue;
            if (lv > vmax) rb.LinearVelocity *= vmax / lv;
            if (av > wm) rb.AngularVelocity *= wm / av;
            g.Data.Set(rb);
        }
    }

    // ---- the drag ----
    static readonly List<int> _gkRigid = new();

    /// <summary>The parts on the physics that move as one with part 'start': those joined to it by locked joints (held parts
    /// riding, a held group flying) and docked parts on their fixed joints. outside: something else is joined to them (by a
    /// free joint, or off the physics), which only its joint can move. reach: how far they lie from 'from'.</summary>
    static List<int> GkRigidWith(GkCopy c, int start, Vector3D from, out bool outside, out float reach)
    {
        _gkRigid.Clear(); outside = false; reach = 1f;
        int n = c.Grids.Length;
        bool Sim(int k) => k >= 0 && k < n && c.Grids[k] != null && Live(c.Grids[k]) && c.Grids[k].Data.Has<IsSimulated>();
        if (!Sim(start)) return _gkRigid;
        _gkRigid.Add(start);
        for (int q = 0; q < _gkRigid.Count; q++)
        {
            int at = _gkRigid[q];
            for (int k = 0; k < n && k < c.EditorParts.Length; k++)
            {
                if (k == at || _gkRigid.Contains(k)) continue;
                int child;
                if (c.EditorParts[k].Parent == at) child = k;
                else if (at < c.EditorParts.Length && c.EditorParts[at].Parent == k) child = at;
                else continue;
                var gk = c.Grids[k];
                if (gk == null || !Live(gk) || !GkJoinedNow(c, child)) continue;
                bool locked = GkFixed(c, child) || (c.HeldNow != null && child < c.HeldNow.Length && c.HeldNow[child]);
                if (locked && Sim(k)) _gkRigid.Add(k);
                else outside = true;
            }
        }
        foreach (int k in _gkRigid)
        {
            try { var gk = c.Grids[k]; reach = MathF.Max(reach, (float)(GkCom(gk, gk.Data.GetWorldTransform()) - from).Length() + GkReachOf(c, k)); } catch { }
        }
        return _gkRigid;
    }

    /// <summary>A drag's change this tick (at the point held: dv; its spin: dw) given to the part held and everything that
    /// moves as one with it, alike (their joints feel none of it). Kept to what a joint carries in a step where something
    /// else hangs from them.</summary>
    static void GkDragGive(GkCopy c, Vector3D at, Vector3 dv, Vector3 dw)
    {
        var rigid = GkRigidWith(c, c.DragPart, at, out bool outside, out float reach);
        if (outside)
        {
            float kick = GkKick * c.DragStrength;   // (the editor's Drag strength: harder than 1, more than a joint carries in a step)
            if (dv.Length() > kick) dv = Vector3.Normalize(dv) * kick;
            float wm = kick / MathF.Max(1f, reach);
            if (dw.Length() > wm) dw = Vector3.Normalize(dw) * wm;
        }
        foreach (int k in rigid)
        {
            var gk = c.Grids[k];
            if (gk == null || !Live(gk) || !gk.Data.TryGet<RigidBodyData>(out var rk)) continue;
            var ck = GkCom(gk, gk.Data.GetWorldTransform());
            rk.LinearVelocity += dv + Vector3.Cross(dw, (Vector3)(ck - at));
            rk.AngularVelocity += dw;
            gk.Data.Set(rk);
        }
        if (!c.DragTold)
        {
            c.DragTold = true;
            ModLog.Write($"rig editor (GK): '{c.Name}' dragged: the part held and the {rigid.Count - 1} part(s) locked to it move as one{(outside ? $"; what hangs from them by a free joint follows on it (the drag's speed changes by {GkKick * c.DragStrength:0.0#} m/s a tick at most; 0.5 is what the game's joints carry in a step)" : "")} (Drag strength {c.DragStrength:0.0#}x)");
        }
    }

    /// <summary>A drag off the physics (a part that leads): how fast it is moved changes by no more than a joint carries in a
    /// step, so what hangs from it follows; and it is never going faster than it can stop in the distance left to the mouse
    /// ('to'), so it doesn't run past it. Its step this tick (m), from the one asked.</summary>
    static Vector3 GkKinStep(GkCopy c, Vector3 step, Vector3 to)
    {
        var sv = step / GkStep;
        float kick = GkKick * c.DragStrength;   // (the editor's Drag strength)
        float brake = MathF.Sqrt(2f * (kick / GkStep) * to.Length());
        if (sv.Length() > brake) sv = sv.LengthSquared() > 1e-12f ? Vector3.Normalize(sv) * brake : Vector3.Zero;
        var d = sv - c.KinVel;
        if (d.Length() > kick) sv = c.KinVel + Vector3.Normalize(d) * kick;
        c.KinVel = sv;
        return sv * GkStep;
    }

    /// <summary>A turn of a drag off the physics this tick (about its axis, radians): its speed of turning grows by no more
    /// than what hangs from it can follow; what isn't made now is left for the next ticks (DragTurn).</summary>
    static float GkKinTurn(GkCopy c, Vector3 axisWorld, float angle)
    {
        float most = (c.KinSpin + GkKick / MathF.Max(1f, c.Height)) * GkStep;
        if (angle > most)
        {
            var axisStage = Vector3.Transform(axisWorld, Quaternion.Inverse(c.Stage.Orientation));
            c.DragTurn += axisStage * (angle - most);
            angle = most;
        }
        c.KinSpin = angle / GkStep;
        return angle;
    }

    /// <summary>Part i set going as what it hangs from goes (its joint not locked yet): beside it, still.</summary>
    static void GkWithParent(GkCopy c, int i, Entity g)
    {
        int p = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
        var gp = p >= 0 && p < c.Grids.Length ? c.Grids[p] : null;
        if (gp == null || !Live(gp) || !g.Data.TryGet<RigidBodyData>(out var rb)) return;
        try
        {
            Vector3 pv, pw; Vector3D pc;
            if (gp.Data.Has<IsSimulated>() && gp.Data.TryGet<RigidBodyData>(out var prb)) { pv = prb.LinearVelocity; pw = prb.AngularVelocity; pc = GkCom(gp, gp.Data.GetWorldTransform()); }
            else (pv, pw, pc) = GkKinMotion(c, p);
            var com = GkCom(g, g.Data.GetWorldTransform());
            rb.LinearVelocity = pv + Vector3.Cross(pw, (Vector3)(com - pc)); rb.AngularVelocity = pw;
            if (float.IsFinite(rb.LinearVelocity.X + rb.LinearVelocity.Y + rb.LinearVelocity.Z + rb.AngularVelocity.X + rb.AngularVelocity.Y + rb.AngularVelocity.Z)) g.Data.Set(rb);
        }
        catch { }
    }

    // ---- what the physics' own step did ----
    /// <summary>Each grid's speeds as the mod leaves them this tick (the physics steps from there).</summary>
    static void GkOutNote(GkCopy c)
    {
        int n = c.Grids.Length;
        if (c.VelOut == null || c.VelOut.Length != n) { c.VelOut = new Vector3[n]; c.AngOut = new Vector3[n]; c.OutHad = new bool[n]; }
        for (int i = 0; i < n; i++)
        {
            var g = c.Grids[i];
            c.OutHad[i] = false;
            if (g == null || !Live(g) || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            c.VelOut[i] = rb.LinearVelocity; c.AngOut[i] = rb.AngularVelocity; c.OutHad[i] = true;
        }
        c.OutTick = c.Tick;
    }

    /// <summary>Each tick before the mod changes anything: a part the physics sped up by itself in its step (nothing of the
    /// mod pushes it during the step: its joints or what it touches did), told to the log with what it was doing then.</summary>
    static void GkPhantomCheck(GkCopy c, double now)
    {
        if (c.VelOut == null || c.OutTick != c.Tick || c.VelOut.Length != c.Grids.Length) return;
        for (int i = 0; i < c.Grids.Length; i++)
        {
            if (!c.OutHad[i]) continue;
            var g = c.Grids[i];
            if (g == null || !Live(g) || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            float reach = GkReachOf(c, i);
            float before = c.VelOut[i].Length() + c.AngOut[i].Length() * reach;
            float after = rb.LinearVelocity.Length() + rb.AngularVelocity.Length() * reach;
            if (after - before < 6f) continue;
            c.PhantomCount++;
            if (c.PhantomTold >= 4) continue;
            c.PhantomTold++;
            string what = i < c.EditorParts.Length ? Role(c.EditorParts[i]) + (string.IsNullOrWhiteSpace(c.EditorParts[i].Grid) ? "" : $" ({c.EditorParts[i].Grid})") : $"part {i}";
            string joint = "";
            try
            {
                if (i > 0 && c.HeldNow != null && i < c.HeldNow.Length) joint = GkFixed(c, i) ? "docked (fixed joint)" : c.HeldNow[i] ? "its joint locked" : "its joint free";
                if (i > 0 && c.Geo != null && i < c.Geo.Length && c.Geo[i] != null && i < c.EditorParts.Length)
                {
                    int p = c.EditorParts[i].Parent;
                    if (p >= 0 && p < c.Grids.Length && c.Grids[p] != null && Live(c.Grids[p]) && GkJointStrained(c.Geo[i], GkPoseOf(c, g) * Matrix.Invert(GkPoseOf(c, c.Grids[p])))) joint += ", pulled off it";
                }
            }
            catch { }
            bool floor = false;
            try { floor = GkFloorOn(c) && GkLowOf(c, new List<int> { i }) < c.FloorY + 0.3f; } catch { }
            ModLog.Write($"rig editor (GK): the physics sped '{c.Name}''s {what} up by itself in one step: {before:0.0} to {after:0.0} m/s at its reach ({(i == 0 ? "the torso" : joint)}{(floor ? ", on the floor" : "")}{(c.DragPart >= 0 ? $", part {c.DragPart} dragged" : "")}{(c.PlayPose != null ? ", a clip playing" : "")}, {GkState()})");
        }
        if (c.PhantomCount > c.PhantomSaid && c.PhantomTold >= 4 && now - c.PhantomAt > 10.0)
        {
            c.PhantomAt = now;
            ModLog.Write($"rig editor (GK): the physics has sped parts of '{c.Name}' up by itself {c.PhantomCount} time(s) so far (the first four told above)");
            c.PhantomSaid = c.PhantomCount;
        }
    }
}
