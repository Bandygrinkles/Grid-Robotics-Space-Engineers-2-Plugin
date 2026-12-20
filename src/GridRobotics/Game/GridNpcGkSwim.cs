using System;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK's Swim. Swim on, every part of the copy is off the physics and the mod places it: the part dragged goes where the
/// mouse takes it, and from it outward over its joints each part is set on its joint with the one before it, turned about
/// that joint only as far as keeps it where it was (the water's drag on it), never faster than SwimRate. A held part (not
/// the one dragged) or a frozen one is an anchor: it stays, and nothing past it moves. A docked part has no hold of its
/// own: it goes with the part it is on, as one piece (an anchor only when that part is one). The joints' own limits aren't
/// read here (the physics isn't working them); a joint bends at most SwimBend from where it stood when Swim came on. Swim
/// off, the parts are the physics' again where they are, each on its joint. Every part is put back where the mod last
/// placed it each tick (SwimAt): a kinematic grid keeps going at the speed it was last moved at, and the first test saw a
/// mech thrown in Swim drift apart and under the floor, and Start over not mend it (the drift went on from the new
/// places).
/// </summary>
public static partial class GridNpc
{
    const float SwimRate = 3.5f;   // rad/s: the most a joint swings in a second as its part trails
    const float SwimBend = 2.6f;   // rad: the most a joint bends from where it stood when Swim came on
    const float SwimSkin = 0.06f;  // m: each block's box this much smaller each way (two parts meeting at their joint aren't a clash)
    const float SwimCell = 1.5f;   // m: a part of many boxes keeps them by cell, and only those near another part's box are looked at

    sealed partial class GkCopy
    {
        public bool Swim;             // the editor's Swim toggle
        public bool SwimInit;         // its joints' angles and its parts' tips read (done again when Swim comes on, or Start over)
        public float[] SwimDelta;     // each part's joint: how far it is turned from where it stood when Swim came on
        public Vector3[] SwimTipOwn;  // each part's tip (its blocks' middle, in its own space): what trails
        public Vector3D[] SwimTip;    // ... where that was last tick (world)
        public WorldTransform?[] SwimAt;   // where the mod last placed each part (world): put back there each tick
        // its parts' blocks as boxes (each part's own space, shrunk by SwimSkin), each part's bounding sphere and its blocks'
        // half size; a part of many boxes keeps them by cell (each box in every cell it covers), with a stamp per box so one
        // look-up counts a box once; and, this tick, which parts are placed so far (what a trailing part keeps out of)
        public (Vector3 c, Vector3 h)[][] SwimBoxes; public Vector3[] SwimBoxC; public float[] SwimBoxR, SwimBoxCell;
        public Dictionary<(int, int, int), List<int>>[] SwimCells; public int[][] SwimSeen; public int SwimStamp; public bool[] SwimDone;
    }

    /// <summary>A place in the editor's space (as c.Pose has it), from a world transform.</summary>
    static Matrix GkEditorPoseOf(GkCopy c, in WorldTransform wt)
    {
        var r = WorldTransform.GetRelativeTransform(wt, c.Stage);
        return Matrix.CreateFromQuaternion(r.Orientation) * Matrix.CreateTranslation((Vector3)r.Position);
    }

    /// <summary>Each part's place in the editor's space (as c.Pose has it), from its grid now.</summary>
    static Matrix GkEditorPose(GkCopy c, int i)
    {
        var r = WorldTransform.GetRelativeTransform(c.Grids[i].Data.GetWorldTransform(), c.Stage);
        return Matrix.CreateFromQuaternion(r.Orientation) * Matrix.CreateTranslation((Vector3)r.Position);
    }

    static void GkSwimInit(GkCopy c)
    {
        int n = c.Grids.Length;
        c.SwimDelta = new float[n]; c.SwimTipOwn = new Vector3[n]; c.SwimTip = new Vector3D[n]; c.SwimAt = new WorldTransform?[n];
        GkSwimBoxes(c);
        for (int i = 0; i < n; i++)
        {
            var p = i < c.EditorParts.Length ? c.EditorParts[i] : null;
            if (c.Grids[i] != null && Live(c.Grids[i])) c.SwimAt[i] = c.Grids[i].Data.GetWorldTransform();
            try { c.SwimTipOwn[i] = p != null ? BoundOf(PartBoxes(p)).c : Vector3.Zero; } catch { c.SwimTipOwn[i] = Vector3.Zero; }
            GkSwimReadJoint(c, i);
        }
        GkSwimTips(c);
        c.SwimInit = true;
        if (!_swimLogged) { _swimLogged = true; ModLog.Write($"rig editor (GK): Swim on: '{c.Name}''s parts are placed by the mod, off the physics; the part dragged leads, and each part past it trails on its joint ({SwimRate:0.#} rad/s at most, bent at most {SwimBend * 180 / MathF.PI:0} deg from where it stood); held or frozen parts anchor it"); }
    }

    /// <summary>Each part's blocks as boxes (its own space, shrunk by SwimSkin), for keeping the parts out of each other (Swim)
    /// and telling which parts run into each other (GridNpcGkClash.cs). Read once a copy.</summary>
    static void GkSwimBoxes(GkCopy c)
    {
        int n = c.Grids.Length;
        c.SwimBoxes = new (Vector3 c, Vector3 h)[n][]; c.SwimBoxC = new Vector3[n]; c.SwimBoxR = new float[n]; c.SwimBoxCell = new float[n];
        c.SwimCells = new Dictionary<(int, int, int), List<int>>[n]; c.SwimSeen = new int[n][];
        for (int i = 0; i < n; i++)
        {
            var kept = new List<(Vector3 c, Vector3 h)>();
            float cellSum = 0f;
            try
            {
                if (i < c.EditorParts.Length && c.EditorParts[i] != null)
                    foreach (var (bc, bh) in GkBlockBoxes(c.EditorParts[i]))
                    {
                        var h = bh - new Vector3(SwimSkin);
                        if (h.X > 0.02f && h.Y > 0.02f && h.Z > 0.02f) { kept.Add((bc, h)); cellSum += MathF.Min(h.X, MathF.Min(h.Y, h.Z)) + SwimSkin; }
                    }
            }
            catch { kept.Clear(); cellSum = 0f; }
            c.SwimBoxes[i] = kept.ToArray();
            c.SwimSeen[i] = new int[kept.Count];
            var (cc, ch) = BoundOf(kept);
            c.SwimBoxC[i] = cc; c.SwimBoxR[i] = ch.Length();
            c.SwimBoxCell[i] = kept.Count > 0 ? cellSum / kept.Count : 0.25f;   // (its blocks' half size, by and large)
            if (kept.Count > 32)
            {
                // (each box in every cell its own box covers: looked up by the other part's box alone)
                var cells = new Dictionary<(int, int, int), List<int>>();
                for (int j = 0; j < kept.Count; j++)
                {
                    var (bc, bh) = kept[j];
                    int x0 = (int)MathF.Floor((bc.X - bh.X) / SwimCell), x1 = (int)MathF.Floor((bc.X + bh.X) / SwimCell);
                    int y0 = (int)MathF.Floor((bc.Y - bh.Y) / SwimCell), y1 = (int)MathF.Floor((bc.Y + bh.Y) / SwimCell);
                    int z0 = (int)MathF.Floor((bc.Z - bh.Z) / SwimCell), z1 = (int)MathF.Floor((bc.Z + bh.Z) / SwimCell);
                    for (int x = x0; x <= x1; x++)
                        for (int y = y0; y <= y1; y++)
                            for (int z = z0; z <= z1; z++)
                            {
                                if (!cells.TryGetValue((x, y, z), out var list)) cells[(x, y, z)] = list = new List<int>();
                                list.Add(j);
                            }
                }
                c.SwimCells[i] = cells;
            }
        }
    }
    static bool _swimLogged;

    /// <summary>How far part i's joint is turned now from where it stood when the copy was set (Swim's count of it): the turn
    /// about its axis between its place against its parent now and that at the start.</summary>
    static void GkSwimReadJoint(GkCopy c, int i)
    {
        int n = c.Grids.Length;
        if (c.SwimDelta == null || i < 0 || i >= c.SwimDelta.Length) return;
        var p = i < c.EditorParts.Length ? c.EditorParts[i] : null;
        if (p == null || p.Slides || p.Parent < 0 || p.Parent >= n || p.Pivot == null || p.Axis == null || c.Grids[i] == null || !Live(c.Grids[i]) || c.Grids[p.Parent] == null || !Live(c.Grids[p.Parent])) return;
        try
        {
            var rc = c.Start[i] * Matrix.Invert(c.Start[p.Parent]);
            var uP = SwimAxis(c, i);
            var x = Matrix.Invert(rc) * (GkEditorPose(c, i) * Matrix.Invert(GkEditorPose(c, p.Parent)));
            var v = Vector3.Normalize(Vector3.Cross(uP, MathF.Abs(uP.Y) < 0.9f ? Vector3.Up : Vector3.Right));
            var v2 = Vector3.TransformNormal(v, x); v2 -= uP * Vector3.Dot(v2, uP);
            if (v2.LengthSquared() > 1e-6f) c.SwimDelta[i] = MathF.Atan2(Vector3.Dot(Vector3.Cross(v, Vector3.Normalize(v2)), uP), Vector3.Dot(v, Vector3.Normalize(v2)));
        }
        catch { }
    }

    /// <summary>A part's joint pivot and axis in the frame of the part it hangs from (design-space values at rest,
    /// GridNpc.cs: carried through that part's rest place, so a posed start or a lifted floor doesn't move them). The
    /// real joint's axis (JointAxis) where the walk's own swing axis has taken Axis.</summary>
    static Vector3 SwimPivot(GkCopy c, int child) => Vector3.Transform(Vec(c.EditorParts[child].Pivot), Matrix.Invert(Rest(c.EditorParts[c.EditorParts[child].Parent])));
    static Vector3 SwimAxis(GkCopy c, int child)
    {
        var p = c.EditorParts[child];
        return Vector3.Normalize(Vector3.TransformNormal(Vec(p.JointAxis ?? p.Axis), Matrix.Invert(Rest(c.EditorParts[p.Parent]))));
    }

    static void GkSwimTips(GkCopy c)
    {
        for (int i = 0; i < c.Grids.Length && i < c.SwimTip.Length; i++)
        {
            if (c.Grids[i] == null || !Live(c.Grids[i])) continue;
            c.SwimTip[i] = (Vector3D)Vector3.Transform(c.SwimTipOwn[i], GkEditorPose(c, i));
        }
    }

    /// <summary>A part put back where the mod last placed it, with no speed (its grid is kinematic: moved only here).</summary>
    static void GkSwimPin(GkCopy c, int i)
    {
        var g = c.Grids[i];
        if (g == null || !Live(g) || c.SwimAt == null || i >= c.SwimAt.Length) return;
        if (!c.SwimAt[i].HasValue) { c.SwimAt[i] = g.Data.GetWorldTransform(); return; }
        var w = c.SwimAt[i].Value;
        g.Data.SetWorldTransform(in w);
        if (g.Data.TryGet<RigidBodyData>(out var rb) && (rb.LinearVelocity != Vector3.Zero || rb.AngularVelocity != Vector3.Zero))
        { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; g.Data.Set(rb); }
    }

    /// <summary>GkSwimTick, its cost told with a slow tick (over 4 ms: a big copy's parts trailing and kept out of each other).</summary>
    static void GkSwimTimed(GkCopy c, float dt)
    {
        if (!c.Swim) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        GkSwimTick(c, dt);
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms > 4.0) TickWatch.Note($"GK Swim: its parts placed in {ms:0.0} ms");
    }

    /// <summary>Server, each tick with Swim on (after the drag): the chain, from the part dragged outward; every other
    /// part put back where it was placed.</summary>
    static void GkSwimTick(GkCopy c, float dt)
    {
        if (!c.Swim || c.Grids == null || c.EditorParts == null) return;
        int n = c.Grids.Length;
        // (every part off the physics first: one whose lock is being let go comes off a tick later, and is never moved meanwhile,
        // GridNpcGkWeld.cs)
        for (int i = 0; i < n; i++) if (c.Grids[i] != null && Live(c.Grids[i]) && c.Grids[i].Data.Has<IsSimulated>() && !GkFixed(c, i)) return;
        if (!c.SwimInit || c.SwimDelta == null || c.SwimDelta.Length != n) GkSwimInit(c);
        if (c.DragPart < 0 || c.DragPart >= n || c.PlayDrag || dt <= 0f)
        {
            for (int i = 0; i < n; i++) if (!GkFrozen(c, i)) GkSwimPin(c, i);   // (nothing dragged: it lies as it was placed)
            GkSwimTips(c);
            return;
        }
        var done = new bool[n];
        c.SwimDone = done;
        var queue = new Queue<int>();
        queue.Enqueue(c.DragPart); done[c.DragPart] = true;
        // (the drag moved it. It is held back only by what doesn't trail after it this tick (a held or frozen part, and
        // what lies past one): taken deeper into those than it was, all of it stays where it was this tick. Its own
        // trailing parts never hold it back: they turn out of its way as they trail (SwimClear).)
        var g0 = c.Grids[c.DragPart];
        WorldTransform? leaderWas = null; WorldTransform?[] atWas = null; float[] deltaWas = null;
        if (g0 != null && Live(g0))
        {
            leaderWas = c.SwimAt[c.DragPart];
            if (leaderWas.HasValue) { atWas = (WorldTransform?[])c.SwimAt.Clone(); deltaWas = (float[])c.SwimDelta.Clone(); }
            c.SwimAt[c.DragPart] = g0.Data.GetWorldTransform();
        }
        while (queue.Count > 0)
        {
            int a = queue.Dequeue();
            for (int f = 0; f < n; f++)
            {
                if (done[f] || c.Grids[f] == null || !Live(c.Grids[f])) continue;
                int child;
                if (f < c.EditorParts.Length && c.EditorParts[f].Parent == a) child = f;
                else if (a < c.EditorParts.Length && c.EditorParts[a].Parent == f) child = a;
                else continue;
                done[f] = true;
                if (GkSwimAnchor(c, f, a)) continue;   // (an anchor: it stays, and nothing past it moves)
                try { GkSwimJoint(c, child, a, f, dt); }
                catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): a part trailing (Swim)", e); } continue; }
                queue.Enqueue(f);
            }
        }
        if (leaderWas.HasValue && atWas != null)
        {
            bool blocked = false;
            try
            {
                float had = SwimPenAll(c, c.DragPart, GkEditorPoseOf(c, leaderWas.Value), false, float.MaxValue, notDoneOnly: true);
                blocked = SwimPenAll(c, c.DragPart, GkEditorPose(c, c.DragPart), false, had + 1e-4f, notDoneOnly: true) > had + 1e-4f;
            }
            catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): the dragged part against the rest (Swim)", e); } }
            if (blocked)
            {
                // (this tick's moves taken back: every part the chain reached, where it was placed last)
                for (int i = 0; i < n; i++)
                {
                    if (!done[i] || !atWas[i].HasValue || c.Grids[i] == null || !Live(c.Grids[i])) continue;
                    var back = atWas[i].Value;
                    c.Grids[i].Data.SetWorldTransform(in back);
                }
                c.SwimAt = atWas; c.SwimDelta = deltaWas;
            }
        }
        for (int i = 0; i < n; i++) if (!done[i] && !GkFrozen(c, i)) GkSwimPin(c, i);   // (past an anchor, or not joined: where it was)
        GkSwimTips(c);
    }

    /// <summary>Does part f stay where it is in Swim (reached from part 'from')? Frozen, or held (the torso: the whole mech
    /// held). A docked part (or one on a joint locked in its design) has no hold of its own (GkIsHeld counts it held): it
    /// goes with the part it is on, so it stays only if that part stays; reached from that part, it goes with it. Every
    /// docked part was an anchor here: a ship's crane, drill and legs, each on a docked module, came away from the hull as
    /// they were dragged, and the rest of it never moved.</summary>
    static bool GkSwimAnchor(GkCopy c, int f, int from)
    {
        for (int guard = 0; guard < 64 && f >= 0 && f < c.Grids.Length; guard++)
        {
            if (GkFrozen(c, f)) return true;
            if (!GkFixed(c, f)) return f != c.DragPart && GkIsHeld(c, f);
            int par = f < c.EditorParts.Length ? c.EditorParts[f].Parent : -1;
            if (par == from) return false;   // (its part moves, and it with it)
            f = par;
        }
        return false;
    }

    /// <summary>
    /// One joint of the chain: the follower set on its joint with the anchor (the part before it in the chain), turned
    /// about the joint's axis toward where its tip was last tick, at most SwimRate * dt. The joint is the child's
    /// (child: whichever of the two hangs from the other); the follower may be the child or its parent.
    /// </summary>
    static void GkSwimJoint(GkCopy c, int child, int anchor, int follower, float dt)
    {
        var pc = c.EditorParts[child];
        int par = pc.Parent;
        var ma = GkEditorPose(c, anchor);
        Matrix mf;
        if (GkFixed(c, child) || pc.Slides || pc.Pivot == null || pc.Axis == null || par < 0 || par >= c.Grids.Length)
        {
            // (no hinge read for it, or a piston, or docked (or on a joint locked in its design): it keeps its place against
            // the anchor as at the start)
            mf = c.Start[follower] * Matrix.Invert(c.Start[anchor]) * ma;
        }
        else
        {
            var rc = c.Start[child] * Matrix.Invert(c.Start[par]);                            // the child in its parent's space at the start
            var pP = SwimPivot(c, child);                                                      // its joint's pivot and axis, in the parent's own frame
            var uP = SwimAxis(c, child);
            Matrix J(float d) => Matrix.CreateTranslation(-pP) * Matrix.CreateFromAxisAngle(uP, d) * Matrix.CreateTranslation(pP);
            Matrix Mf(float d) => follower == child ? rc * J(d) * ma : Matrix.Invert(rc * J(d)) * ma;
            float delta = c.SwimDelta[child];
            // the axis line now (through the pivot, on the anchor), and where the follower's tip is with the joint as it is
            Vector3 pivotW, axisW;
            if (anchor == par) { pivotW = Vector3.Transform(pP, ma); axisW = Vector3.Normalize(Vector3.TransformNormal(uP, ma)); }
            else
            {
                // (the anchor is the child: its pivot and axis in its own frame are the parent-frame ones carried through
                // its place against the parent at the start)
                var toChild = Matrix.Invert(rc);
                pivotW = Vector3.Transform(Vector3.Transform(pP, toChild), ma);
                axisW = Vector3.Normalize(Vector3.TransformNormal(Vector3.Normalize(Vector3.TransformNormal(uP, toChild)), ma));
            }
            var tipOwn = c.SwimTipOwn[follower];
            var tipNow = Vector3.Transform(tipOwn, Mf(delta));
            var prev = (Vector3)c.SwimTip[follower];
            var r1 = tipNow - pivotW; r1 -= axisW * Vector3.Dot(r1, axisW);
            var r2 = prev - pivotW; r2 -= axisW * Vector3.Dot(r2, axisW);
            if (r1.LengthSquared() > 1e-4f && r2.LengthSquared() > 1e-4f)
            {
                // the turn about the axis that brings the tip back toward where it was, which way the joint's angle turns it
                float ang = MathF.Atan2(Vector3.Dot(Vector3.Cross(r1, r2), axisW), Vector3.Dot(r1, r2));
                var tipB = Vector3.Transform(tipOwn, Mf(delta + 0.01f));
                var rb = tipB - pivotW; rb -= axisW * Vector3.Dot(rb, axisW);
                float sgn = MathF.Sign(MathF.Atan2(Vector3.Dot(Vector3.Cross(r1, rb), axisW), Vector3.Dot(r1, rb)));
                if (sgn == 0f) sgn = 1f;
                float most = SwimRate * dt;
                delta += Math.Clamp(ang * sgn, -most, most);
                delta = Math.Clamp(delta, -SwimBend, SwimBend);
            }
            // never into another part: a turn that would take it deeper into a part already placed than it is now is cut
            // back to the most that doesn't
            float was = c.SwimDelta[child];
            if (delta != was) delta = SwimClear(c, follower, was, delta, Mf);
            c.SwimDelta[child] = delta;
            mf = Mf(delta);
        }
        var g = c.Grids[follower];
        var w = RigRel(mf) * c.Stage;
        g.Data.SetWorldTransform(in w);
        c.SwimAt[follower] = w;
        if (g.Data.TryGet<RigidBodyData>(out var rb0) && (rb0.LinearVelocity != Vector3.Zero || rb0.AngularVelocity != Vector3.Zero))
        { rb0.LinearVelocity = Vector3.Zero; rb0.AngularVelocity = Vector3.Zero; g.Data.Set(rb0); }
    }

    // ---- the parts keep out of each other ----
    /// <summary>The most of a joint's turn, from where it was toward where the trail would have it, that takes the follower no
    /// deeper into the parts placed so far than it is now (halved five times).</summary>
    static float SwimClear(GkCopy c, int follower, float was, float want, Func<float, Matrix> place)
    {
        float pen0 = SwimPenAll(c, follower, place(was), true, float.MaxValue), ok = pen0 + 1e-4f;
        if (SwimPenAll(c, follower, place(want), true, ok) <= ok) return want;
        float lo = was, hi = want;
        for (int it = 0; it < 5; it++)
        {
            float mid = (lo + hi) * 0.5f;
            if (SwimPenAll(c, follower, place(mid), true, ok) <= ok) lo = mid; else hi = mid;
        }
        return lo;
    }

    /// <summary>How deep a part, placed so (the editor's space), goes into the others (the ones placed so far this tick, or
    /// every other): the sum over its boxes meeting theirs of the least move that would part them; 0: clear of them all. Past
    /// stopAt the count ends (enough is known). The blocks about a joint between the part and the other are left out: a hinge's
    /// head turning on its base goes into it as boxes, as the blocks never do.</summary>
    static float SwimPenAll(GkCopy c, int part, in Matrix at, bool doneOnly, float stopAt, bool notDoneOnly = false, bool skipDocked = false)
    {
        if (c.SwimBoxes == null || part >= c.SwimBoxes.Length || part >= c.EditorParts.Length) return 0f;
        float sum = 0f;
        var pp = c.EditorParts[part];
        for (int k = 0; k < c.Grids.Length && k < c.SwimBoxes.Length && k < c.EditorParts.Length; k++)
        {
            if (k == part || c.Grids[k] == null || !Live(c.Grids[k])) continue;
            if (doneOnly && (c.SwimDone == null || k >= c.SwimDone.Length || !c.SwimDone[k])) continue;
            if (notDoneOnly && c.SwimDone != null && k < c.SwimDone.Length && c.SwimDone[k]) continue;   // (the chain's own parts: not in its way)
            if (skipDocked && GkFixed(c, k)) continue;   // (a docked module lies in its part as built, and meets nothing of the copy anyway)
            var mk = GkEditorPose(c, k);
            var pk = c.EditorParts[k];
            Vector3? hole = null;
            try
            {
                if (pp != null && pp.Parent == k && !pp.Slides && pp.Pivot != null && pp.Axis != null) hole = Vector3.Transform(SwimPivot(c, part), mk);
                else if (pk != null && pk.Parent == part && !pk.Slides && pk.Pivot != null && pk.Axis != null) hole = Vector3.Transform(SwimPivot(c, k), at);
            }
            catch { hole = null; }
            float holeR = hole.HasValue ? 1.5f * (c.SwimBoxCell[part] + c.SwimBoxCell[k]) + 0.3f : 0f;
            sum += SwimPen(c, part, in at, k, in mk, hole, holeR, stopAt - sum);
            if (sum > stopAt) return sum;
        }
        return sum;
    }

    /// <summary>How deep part a's boxes (placed at ma) go into part b's (at mb). The part with more boxes is the one looked up
    /// by cell near each box of the other (all of them for a part of few); whole parts and single boxes are first told apart
    /// by their spheres; boxes about the hole (a joint's pivot) are left out.</summary>
    static float SwimPen(GkCopy c, int a, in Matrix ma, int b, in Matrix mb, Vector3? hole, float holeR, float stopAt)
    {
        var ba = c.SwimBoxes[a]; var bb = c.SwimBoxes[b];
        if (ba == null || bb == null || ba.Length == 0 || bb.Length == 0) return 0f;
        var ca = Vector3.Transform(c.SwimBoxC[a], ma); var cb = Vector3.Transform(c.SwimBoxC[b], mb);
        float rr = c.SwimBoxR[a] + c.SwimBoxR[b];
        if ((ca - cb).LengthSquared() >= rr * rr) return 0f;
        if (bb.Length < ba.Length) return SwimPen(c, b, in mb, a, in ma, hole, holeR, stopAt);
        var toB = Matrix.Invert(mb);
        var holeB = hole.HasValue ? Vector3.Transform(hole.Value, toB) : Vector3.Zero;
        float sum = 0f;
        var cells = c.SwimCells[b]; var seen = c.SwimSeen[b];
        foreach (var (ac, ah) in ba)
        {
            var oa = SwimObb(ac, ah, in ma);
            float ra = ah.Length();
            if (hole.HasValue && (oa.C - hole.Value).LengthSquared() < (holeR + ra) * (holeR + ra)) continue;
            var inB = Vector3.Transform(oa.C, toB);   // (its centre in b's own space, where b's boxes are kept)
            if (cells == null || seen == null || seen.Length != bb.Length)
            {
                for (int j = 0; j < bb.Length; j++) sum += SwimPair(in oa, ra, inB, bb[j], in mb, hole.HasValue, holeB, holeR);
            }
            else
            {
                int stamp = ++c.SwimStamp;
                int x0 = (int)MathF.Floor((inB.X - ra) / SwimCell), x1 = (int)MathF.Floor((inB.X + ra) / SwimCell);
                int y0 = (int)MathF.Floor((inB.Y - ra) / SwimCell), y1 = (int)MathF.Floor((inB.Y + ra) / SwimCell);
                int z0 = (int)MathF.Floor((inB.Z - ra) / SwimCell), z1 = (int)MathF.Floor((inB.Z + ra) / SwimCell);
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        for (int z = z0; z <= z1; z++)
                        {
                            if (!cells.TryGetValue((x, y, z), out var list)) continue;
                            foreach (int j in list)
                            {
                                if (seen[j] == stamp) continue;
                                seen[j] = stamp;
                                sum += SwimPair(in oa, ra, inB, bb[j], in mb, hole.HasValue, holeB, holeR);
                            }
                        }
            }
            if (sum > stopAt) return sum;
        }
        return sum;
    }

    static float SwimPair(in Obb oa, float ra, Vector3 inB, (Vector3 c, Vector3 h) box, in Matrix mb, bool holed, Vector3 holeB, float holeR)
    {
        float rb = box.h.Length(), rr = ra + rb;
        if ((inB - box.c).LengthSquared() >= rr * rr) return 0f;
        if (holed && (box.c - holeB).LengthSquared() < (holeR + rb) * (holeR + rb)) return 0f;
        var ob = SwimObb(box.c, box.h, in mb);
        return SwimDepth(in oa, in ob);
    }

    static Obb SwimObb(Vector3 bc, Vector3 bh, in Matrix m) => new()
    {
        C = Vector3.Transform(bc, m),
        X = Vector3.TransformNormal(Vector3.UnitX, m), Y = Vector3.TransformNormal(Vector3.UnitY, m), Z = Vector3.TransformNormal(Vector3.UnitZ, m),
        H = bh,
    };

    /// <summary>How deep two placed boxes go into each other: the least overlap over the fifteen separating axes; 0 when an
    /// axis parts them.</summary>
    static float SwimDepth(in Obb a, in Obb b)
    {
        var d = b.C - a.C;
        float least = float.MaxValue;
        if (!SwimOver(in a, in b, d, a.X, ref least) || !SwimOver(in a, in b, d, a.Y, ref least) || !SwimOver(in a, in b, d, a.Z, ref least)) return 0f;
        if (!SwimOver(in a, in b, d, b.X, ref least) || !SwimOver(in a, in b, d, b.Y, ref least) || !SwimOver(in a, in b, d, b.Z, ref least)) return 0f;
        Vector3 ax0 = a.X, ax1 = a.Y, ax2 = a.Z, bx0 = b.X, bx1 = b.Y, bx2 = b.Z;
        if (!SwimOver(in a, in b, d, Vector3.Cross(ax0, bx0), ref least) || !SwimOver(in a, in b, d, Vector3.Cross(ax0, bx1), ref least) || !SwimOver(in a, in b, d, Vector3.Cross(ax0, bx2), ref least)) return 0f;
        if (!SwimOver(in a, in b, d, Vector3.Cross(ax1, bx0), ref least) || !SwimOver(in a, in b, d, Vector3.Cross(ax1, bx1), ref least) || !SwimOver(in a, in b, d, Vector3.Cross(ax1, bx2), ref least)) return 0f;
        if (!SwimOver(in a, in b, d, Vector3.Cross(ax2, bx0), ref least) || !SwimOver(in a, in b, d, Vector3.Cross(ax2, bx1), ref least) || !SwimOver(in a, in b, d, Vector3.Cross(ax2, bx2), ref least)) return 0f;
        return least == float.MaxValue ? 0f : least;
    }

    static bool SwimOver(in Obb a, in Obb b, Vector3 d, Vector3 l, ref float least)
    {
        float ll = l.LengthSquared();
        if (ll < 1e-6f) return true;   // (parallel edges: no axis here)
        l /= MathF.Sqrt(ll);
        float ra = a.H.X * MathF.Abs(Vector3.Dot(a.X, l)) + a.H.Y * MathF.Abs(Vector3.Dot(a.Y, l)) + a.H.Z * MathF.Abs(Vector3.Dot(a.Z, l));
        float rb = b.H.X * MathF.Abs(Vector3.Dot(b.X, l)) + b.H.Y * MathF.Abs(Vector3.Dot(b.Y, l)) + b.H.Z * MathF.Abs(Vector3.Dot(b.Z, l));
        float gap = ra + rb - MathF.Abs(Vector3.Dot(d, l));
        if (gap <= 0f) return false;
        if (gap < least) least = gap;
        return true;
    }
}
