using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Feet on the ground. A body stood where its NPC stood and was only ever raised, until no foot was in the ground: on a
/// slope or a bump the foot on the highest ground touched and the others hung over theirs, and feet built at different
/// heights hung as built. A body walking on its own gait (many legs) now also tilts as the ground under its feet lies (a
/// plane through the ground under each foot, up to 20 deg), sits lower than its NPC's spot when all its feet are over
/// lower ground, and each of its legs reaches down to the ground under its foot as it stands (its hip, or its knee,
/// turned; its walk sets its feet as it goes, and a leg the player's own clip moves is left to it).
/// </summary>
public static partial class GridNpc
{
    const float GroundTiltMax = 20f * MathF.PI / 180f, ReachMax = 0.45f, SinkMax = 1.5f, FootGap = 0.05f;

    sealed partial class Body
    {
        public Quaternion GroundTilt = Quaternion.Identity;   // its tilt with the ground: a world turn away from straight up
        public WorldTransform? FlatAt;                         // its NPC's own frame this moment, before that tilt
        public float[] Reach; public int[] ReachJoint;         // per foot part: its leg turned down to the ground (radians), and at which joint
        public double StoodSince = -1; public bool GroundLogged;
        public DEntity GroundHit; public bool GroundHitOwn, GroundHitSeen;   // (the last thing under a foot, and whether it is the body's own)
    }

    /// <summary>Walking or standing on its own gait, on the ground: it tilts with the ground, sinks to it, reaches it.</summary>
    static bool OnOwnFeet(Body b) => b.Legs != null && !b.Flying && !b.Riding && !b.Legless && !b.OnPhysics && !b.RigHold && b.Pose.Blend <= 0f;

    /// <summary>The body's frame this moment tilted with the ground under its feet (as GroundFeet last found it).</summary>
    static WorldTransform TiltWithGround(Body b, WorldTransform at)
    {
        b.FlatAt = at;
        // (flying, riding, down on the ground: its frame is another's, upright from the start)
        if (b.Legless || b.Riding || b.Flying || b.OnPhysics) { b.GroundTilt = Quaternion.Identity; return at; }
        if (MathF.Abs(b.GroundTilt.W) > 0.999999f) return at;
        return new WorldTransform(at.Position, Quaternion.Normalize(b.GroundTilt * at.Orientation));
    }

    /// <summary>
    /// No foot in the ground where it actually is (a slope, a bump: the ground under a foot needn't be where its NPC
    /// stands): the ground right under each foot is found (a ray straight down) and the body rises just enough that the
    /// foot on the highest ground is on it, at once; it settles back down slowly. On its own feet (OnOwnFeet) it may sit
    /// lower than its NPC too, its tilt follows the ground's, and each leg reaches down to its ground (ReachDown).
    /// </summary>
    static void GroundFeet(Session server, Body b, Matrix[] pm, WorldTransform at, double dt)
    {
        if (b.Legless || b.PartPoints == null) return;
        b.Feet ??= Enumerable.Range(0, b.Parts.Length).Where(i => b.Parts[i].Limb == "leg" && !b.Parts.Any(q => q.Parent == i && q.Limb == "leg")).ToArray();
        bool own = OnOwnFeet(b);
        var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
        if (physics == null || b.Feet.Length == 0) { EaseTilt(b, Quaternion.Identity, dt); return; }
        var flat = b.FlatAt ?? at;
        var up = Vector3.Transform(Vector3.Up, flat.Orientation);                               // (straight up: its NPC stands upright)
        var upIn = Vector3.Normalize(Vector3.Transform(up, Quaternion.Inverse(at.Orientation)));   // (the same, in the body's own frame)
        float need = float.MinValue;
        var feet = new List<(int f, float lowH, Vector3D hit, float groundH)>();
        using var ignored = default(Keen.VRage.Library.Memory.Buffer<DEntity>);
        foreach (var g in b.Grids) if (Live(g)) ignored.Add(g.DEntity);
        ignored.Add(b.Npc.DEntity);
        foreach (int f in b.Feet)
        {
            if (f >= pm.Length || b.Detached[f]) continue;
            Vector3 low = default; float lowH = float.MaxValue;
            foreach (var pt in b.PartPoints[f]) { var w = Vector3.Transform(pt, pm[f]); float h = Vector3.Dot(w, upIn); if (h < lowH) { lowH = h; low = w; } }
            if (lowH == float.MaxValue) continue;
            var foot = WorldTransform.Transform((Vector3D)low, in at);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = foot + (Vector3D)(up * 3f), Direction = -up * 6f, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            if (hits.Count == 0) continue;
            float groundH = (float)Vector3D.Dot(hits[0].Position - at.Position, (Vector3D)up);
            // (a piece of its own body the ray met, not ground: one of its blocks' moving parts, say. It isn't stood on)
            if (groundH > lowH - 0.3f && OwnPieceSeen(server, b, hits[0].Body)) continue;
            feet.Add((f, lowH, hits[0].Position, groundH));
            need = MathF.Max(need, groundH + FootGap - lowH);
        }
        if (feet.Count == 0) need = 0;
        need = Math.Clamp(need, own ? -MathF.Min(SinkMax, b.Design.Height * 0.2f) : 0f, 3f);
        b.FootLift = need > b.FootLift ? need : MathF.Max(need, b.FootLift - (float)dt * 1.5f);
        if (MathF.Abs(b.FootLift) > 1e-3f)
        {
            var lift = upIn * b.FootLift;
            for (int i = 0; i < pm.Length; i++) pm[i].Translation += lift;
        }
        if (!own) { EaseTilt(b, Quaternion.Identity, dt); b.StoodSince = -1; return; }
        EaseTilt(b, feet.Count >= 3 ? GroundLie(feet.Select(x => x.hit), flat, up) : Quaternion.Identity, dt);
        try { ReachDown(server, b, pm, feet, upIn, dt); }
        catch (Exception e) { if (!_reachErrLogged) { _reachErrLogged = true; ModLog.Error("grid npc: its legs reaching the ground", e); } }
    }
    static bool _reachErrLogged;

    static void EaseTilt(Body b, Quaternion to, double dt)
    {
        if (MathF.Abs(b.GroundTilt.W) > 0.999999f && MathF.Abs(to.W) > 0.999999f) return;
        b.GroundTilt = Quaternion.Normalize(Quaternion.Slerp(b.GroundTilt, to, MathF.Min(1f, (float)dt * 2f)));
    }

    /// <summary>The ground's lie under its feet: a plane through the ground under each (least squares, in its NPC's
    /// upright frame), as a world turn from straight up to that plane's up (at most GroundTiltMax). None: its feet in a line.</summary>
    static Quaternion GroundLie(IEnumerable<Vector3D> ground, WorldTransform flat, Vector3 up)
    {
        var inv = Quaternion.Inverse(flat.Orientation);
        double sxx = 0, sxz = 0, szz = 0, sx = 0, sz = 0, sy = 0, sxy = 0, szy = 0; int n = 0;
        foreach (var gp in ground)
        {
            var l = Vector3.Transform((Vector3)(gp - flat.Position), inv);
            sxx += l.X * l.X; sxz += l.X * l.Z; szz += l.Z * l.Z; sx += l.X; sz += l.Z; sy += l.Y; sxy += l.X * l.Y; szy += l.Z * l.Y; n++;
        }
        if (n < 3) return Quaternion.Identity;
        // y = a x + c z + d: the normal equations, by Cramer's rule
        double Det(double a1, double b1, double c1, double a2, double b2, double c2, double a3, double b3, double c3) =>
            a1 * (b2 * c3 - b3 * c2) - b1 * (a2 * c3 - a3 * c2) + c1 * (a2 * b3 - a3 * b2);
        double det = Det(sxx, sxz, sx, sxz, szz, sz, sx, sz, n);
        if (Math.Abs(det) < 1e-3 * Math.Max(1.0, sxx * szz)) return Quaternion.Identity;   // (in a line: no plane)
        double a = Det(sxy, sxz, sx, szy, szz, sz, sy, sz, n) / det;
        double c = Det(sxx, sxy, sx, sxz, szy, sz, sx, sy, n) / det;
        var nl = Vector3.Normalize(new Vector3(-(float)a, 1f, -(float)c));
        float ang = MathF.Acos(Math.Clamp(nl.Y, -1f, 1f));
        if (ang < 0.005f) return Quaternion.Identity;
        var axis = Vector3.Cross(Vector3.Up, nl);
        if (axis.LengthSquared() < 1e-10f) return Quaternion.Identity;
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Transform(axis, flat.Orientation)), MathF.Min(ang, GroundTiltMax));
    }

    /// <summary>OwnPiece, kept for the last thing met (the ground under its feet is the same thing tick after tick).</summary>
    static bool OwnPieceSeen(Session server, Body b, DEntity hit)
    {
        if (b.GroundHitSeen && b.GroundHit == hit) return b.GroundHitOwn;
        b.GroundHitOwn = OwnPiece(server, b, hit); b.GroundHit = hit; b.GroundHitSeen = true;
        return b.GroundHitOwn;
    }

    /// <summary>Is the thing a ray met a piece of this body (a grid of it, or something on one of its grids)?</summary>
    static bool OwnPiece(Session server, Body b, DEntity hit)
    {
        try
        {
            var e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, hit));
            for (int k = 0; k < 5 && e != null; k++)
            {
                var g = GridOf(e);
                if (g != null && b.Grids.Contains(g)) return true;
                e = e.TryGet<HierarchyComponent>()?.Parent;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Each leg's foot brought down to the ground right under it, as the body stands (fading out as it walks: its gait
    /// sets its feet then): the leg turned at its hip (or, where that can't lower it, its knee) until the foot's lowest
    /// point is on the ground, at most ReachMax radians, eased in and out. A leg the player's own clip moves is left to it.
    /// </summary>
    static void ReachDown(Session server, Body b, Matrix[] pm, List<(int f, float lowH, Vector3D hit, float groundH)> feet, Vector3 upIn, double dt)
    {
        var lp = b.Legs;
        int n = b.Parts.Length;
        if (b.Reach == null || b.Reach.Length != n) { b.Reach = new float[n]; b.ReachJoint = Enumerable.Repeat(-2, n).ToArray(); }
        float stand = Math.Clamp(1f - (float)b.Amp / 0.35f, 0f, 1f);
        RigNows.TryGetValue(b.RestM, out var rn);
        bool rigAll = rn != null && rn.All;
        float ease = MathF.Min(1f, (float)dt * 4f);
        int reaching = 0; float most = 0, hung = 0;
        foreach (int f in b.Feet)
        {
            if (f >= n || b.Detached[f]) continue;
            int r = f < lp.Root.Length ? lp.Root[f] : -1;
            float want = 0;
            int fi = feet.FindIndex(x => x.f == f);
            if (fi >= 0 && r >= 0 && stand > 0f && !rigAll && !RigMovesLeg(rn, b.Parts, r))
            {
                var ft = feet[fi];
                float gap = ft.lowH + b.FootLift - ft.groundH - FootGap;
                hung = MathF.Max(hung, gap);
                if (b.ReachJoint[f] == -2) b.ReachJoint[f] = ReachJointOf(b, pm, f, r, upIn);
                if (gap > 0.03f && b.ReachJoint[f] >= 0) want = ReachAngle(b, pm, f, b.ReachJoint[f], gap, upIn);
            }
            b.Reach[f] += (want * stand - b.Reach[f]) * ease;
            int j = b.ReachJoint[f];
            if (j < 0 || MathF.Abs(b.Reach[f]) < 1e-4f) continue;
            if (MathF.Abs(want) > 1e-3f) { reaching++; most = MathF.Max(most, MathF.Abs(want)); }
            var (pv, ax) = JointNow(b, pm, j);
            var turn = Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(ax, b.Reach[f]) * Matrix.CreateTranslation(pv);
            for (int k = 0; k < n && k < pm.Length; k++) if (Under(b.Parts, k, j)) pm[k] *= turn;
        }
        // (once, after it has stood still a moment: how it stands on the ground, for the log)
        double now = ServerClock.Elapsed.TotalSeconds;
        if (stand < 0.99f) { b.StoodSince = -1; return; }
        if (b.StoodSince < 0) b.StoodSince = now;
        if (b.GroundLogged || now - b.StoodSince < 2.0) return;
        b.GroundLogged = true;
        float tilt = 2f * MathF.Acos(Math.Clamp(MathF.Abs(b.GroundTilt.W), 0f, 1f)) * 180f / MathF.PI;
        ModLog.Write($"grid npcs: a '{b.Design.Name}' stands on its {feet.Count} of {b.Feet.Length} feet: tilted {tilt:0} deg with the ground, " +
                     $"{(b.FootLift >= 0 ? $"{b.FootLift:0.00} m over" : $"{-b.FootLift:0.00} m under")} its NPC's spot; " +
                     (reaching > 0 ? $"{reaching} leg(s) reach down to the ground (up to {most * 180f / MathF.PI:0} deg), the highest foot had hung {hung:0.00} m over it"
                                   : $"no leg needs to reach down (the highest foot {MathF.Max(0f, hung):0.00} m over the ground)"));
    }

    /// <summary>Does the player's own clip move any part of this leg now?</summary>
    static bool RigMovesLeg(RigNow rn, IList<PartRec> parts, int root)
    {
        if (rn?.W == null) return false;
        for (int k = 0; k < parts.Count && k < rn.W.Length; k++)
            if (rn.W[k] > 0.01f && Under(parts, k, root)) return true;
        return false;
    }

    /// <summary>A joint's pivot and axis in the pose now (the body's frame): as its parent part carries it.</summary>
    static (Vector3 pivot, Vector3 axis) JointNow(Body b, Matrix[] pm, int j)
    {
        var p = b.Parts[j];
        int par = p.Parent;
        var m = Matrix.Invert(b.RestM[par]) * pm[par];
        return (Vector3.Transform(Vec(p.Pivot), m), Vector3.Normalize(Vector3.TransformNormal(Vec(p.JointAxis ?? p.Axis), m)));
    }

    /// <summary>Which joint lowers this foot: its leg's hip, else its knee, whichever turning moves the foot up and down
    /// (at least 0.2 m a radian); -1: neither (a leg hanging straight down from a hinge, one on a rotor turning about
    /// the vertical, a slider).</summary>
    static int ReachJointOf(Body b, Matrix[] pm, int f, int r, Vector3 upIn)
    {
        var lp = b.Legs;
        foreach (int j in new[] { lp.Hip[r], lp.Knee[r] })
        {
            if (j < 0 || j >= b.Parts.Length || !Under(b.Parts, f, j)) continue;
            var p = b.Parts[j];
            if (p.Parent < 0 || p.Pivot == null || (p.JointAxis ?? p.Axis) == null || p.Slides || p.Twist) continue;
            if (MathF.Abs(Lowering(b, pm, f, j, 0f, upIn).slope) >= 0.2f) return j;
        }
        return -1;
    }

    /// <summary>The foot's lowest height (along upIn) with its leg turned by t at joint j, and how fast that height
    /// changes with t there (per radian).</summary>
    static (float h, float slope) Lowering(Body b, Matrix[] pm, int f, int j, float t, Vector3 upIn)
    {
        var (pv, ax) = JointNow(b, pm, j);
        Matrix Turn(float a) => Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(ax, a) * Matrix.CreateTranslation(pv);
        var m = pm[f] * Turn(t);
        Vector3 low = default; float lowH = float.MaxValue;
        foreach (var pt in b.PartPoints[f]) { var w = Vector3.Transform(pt, m); float h = Vector3.Dot(w, upIn); if (h < lowH) { lowH = h; low = w; } }
        const float eps = 0.01f;
        float h2 = Vector3.Dot(Vector3.Transform(low, Turn(eps)), upIn);   // (that point, turned a little further)
        return (lowH, (h2 - lowH) / eps);
    }

    /// <summary>The turn at joint j that brings the foot's lowest point down by gap (Newton's steps on its height), at
    /// most ReachMax either way; 0 when it can't lower it.</summary>
    static float ReachAngle(Body b, Matrix[] pm, int f, int j, float gap, Vector3 upIn)
    {
        float h0 = Lowering(b, pm, f, j, 0f, upIn).h, target = h0 - gap, t = 0;
        for (int it = 0; it < 4; it++)
        {
            var (h, slope) = Lowering(b, pm, f, j, t, upIn);
            float err = h - target;
            if (MathF.Abs(err) < 0.01f) break;
            if (MathF.Abs(slope) < 0.05f) break;
            t = Math.Clamp(t - err / slope, -ReachMax, ReachMax);
        }
        // (only ever lower: a turn that raised it, or didn't lower it at all, isn't taken)
        return Lowering(b, pm, f, j, t, upIn).h < h0 - 0.01f ? t : 0f;
    }
}
