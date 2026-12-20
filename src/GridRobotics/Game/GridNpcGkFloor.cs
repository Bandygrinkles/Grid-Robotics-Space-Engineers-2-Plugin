using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK's floor is the game's own. The floor grid is a solid body of the game's physics (static, or kinematic once off the
/// simulation: GridPhysicsComponent makes an unsimulated dynamic grid kinematic), so the copy meets it as a grid meets the
/// ground in the game: it lands, rubs and comes to rest. The mod's own floor (08:57, 22:56) reckoned each part by boxes
/// round its blocks: a rounded block (a rotor, a hinge, a slope) lying on the floor has its box's corner under the floor's
/// top while the block itself rests on it, and the mod pushed it back up every tick: it hopped and never came to rest. What
/// is left of it here only catches what the game's physics lets through: a block deep in the floor (a quarter metre), or
/// one coming at it so fast it would be half a metre into it in the next step. Those alone are stopped (no bounce) and
/// eased out; nothing near the floor and slow is touched.
/// </summary>
public static partial class GridNpc
{
    sealed partial class GkCopy
    {
        public (Vector3 c, Vector3 h)[][] Boxes;   // each part's blocks, each its own box in its grid's space, read once
        public bool LostLogged, CaughtLogged;
        // held parts are pinned where they are (PinnedAt, put back every tick); grabbed, a held part and the held parts joined
        // to it come off their pins and move as one on the game's physics (Flying: their joints locked once FlightSettle has
        // counted down); let go gently they are pinned there at once, thrown they fly, land, and are pinned where they come to
        // rest (ReleasedAt, RestTicks)
        public WorldTransform?[] PinnedAt;
        public HashSet<int> Flying; public int FlightSettle; public double ReleasedAt = -1; public int RestTicks;
    }

    struct GkPt { public Vector3D P; public float H, X, Z; }
    static readonly List<GkPt> _gkPts = new();      // simulation thread
    static readonly List<int> _gkPick = new();

    /// <summary>A part's blocks as boxes (centre, half size) in its grid's space: each block its own (no merged boxes that
    /// reach past the blocks).</summary>
    static (Vector3 c, Vector3 h)[] GkBlockBoxes(PartRec p)
    {
        var half = new Vector3(CubeGridCoords.HALF_CELL_SIZE);
        Vector3 Cell(int[] a) => CubeGridCoords.GridToLocal(new Vector3I(a[0], a[1], a[2]));
        var list = new List<(Vector3 c, Vector3 h)>();
        foreach (var b in p.Blocks)
        {
            Vector3 lo = b.Min != null && b.Max != null ? Cell(b.Min) - half : Vec(b.P) - half, hi = b.Min != null && b.Max != null ? Cell(b.Max) + half : Vec(b.P) + half;
            list.Add(((lo + hi) * 0.5f, (hi - lo) * 0.5f));
        }
        if (p.Armor != null)
            foreach (var a in p.Armor)
            {
                Vector3 lo = Cell(a.Min) - half, hi = Cell(a.Max) + half;
                list.Add(((lo + hi) * 0.5f, (hi - lo) * 0.5f));
            }
        return list.ToArray();
    }

    /// <summary>Part i's points in the floor (a quarter metre deep or more) or coming at it so fast they'd be half a metre
    /// into it in the next step: _gkPts. lowest: the deepest (from the floor's top, negative under it). False: none.</summary>
    static bool GkFloorPoints(GkCopy c, int i, Vector3 up, in WorldTransform wt, in RigidBodyData rb, in RigidBodyMassProperties mp, out float lowest)
    {
        lowest = float.MaxValue;
        const float step = 1f / 60f;   // (the game's physics step)
        const float deep = 0.25f, through = 0.5f;
        if (c.Boxes == null || c.Boxes.Length != c.Grids.Length) c.Boxes = new (Vector3 c, Vector3 h)[c.Grids.Length][];
        var boxes = c.Boxes[i] ??= i < c.EditorParts.Length ? GkBlockBoxes(c.EditorParts[i]) : Array.Empty<(Vector3 c, Vector3 h)>();
        if (boxes.Length == 0) return false;
        var rel = WorldTransform.GetRelativeTransform(wt, c.Stage);
        var m = Matrix.CreateFromQuaternion(rel.Orientation) * Matrix.CreateTranslation((Vector3)rel.Position - new Vector3(0f, c.FloorY, 0f));   // (heights from the floor's top)
        float ax = MathF.Abs(m.M12), ay = MathF.Abs(m.M22), az = MathF.Abs(m.M32);
        float reach = 0f;
        foreach (var (bc, bh) in boxes) reach = MathF.Max(reach, (bc - mp.CenterOfMass).Length() + bh.Length());
        float margin = (rb.LinearVelocity.Length() + rb.AngularVelocity.Length() * reach) * step;   // (how far a point of it may go in a step)
        var comW = WorldTransform.Transform((Vector3D)mp.CenterOfMass, in wt);
        _gkPts.Clear();
        foreach (var (bc, bh) in boxes)
        {
            float cy = Vector3.Transform(bc, m).Y, ey = ax * bh.X + ay * bh.Y + az * bh.Z;
            if (cy - ey > -deep && cy - ey - margin > -through) continue;   // (nowhere near deep, nor able to go through in a step)
            for (int k = 0; k < 8; k++)
            {
                var corner = bc + new Vector3((k & 1) == 0 ? -bh.X : bh.X, (k & 2) == 0 ? -bh.Y : bh.Y, (k & 4) == 0 ? -bh.Z : bh.Z);
                var s = Vector3.Transform(corner, m);
                var pw = WorldTransform.Transform((Vector3D)corner, in wt);
                if (s.Y >= -deep)
                {
                    // (not deep: caught only if it comes so fast it would be half a metre into the floor in the next step)
                    var vp = rb.LinearVelocity + Vector3.Cross(rb.AngularVelocity, (Vector3)(pw - comW));
                    if (s.Y + Vector3.Dot(vp, up) * step > -through) continue;
                }
                lowest = MathF.Min(lowest, s.Y);
                _gkPts.Add(new GkPt { P = pw, H = s.Y, X = s.X, Z = s.Z });
            }
        }
        return _gkPts.Count > 0;
    }

    static void GkFloorContacts(GkCopy c, int i, Vector3 up, in WorldTransform wt, ref RigidBodyData rb, in RigidBodyMassProperties mp, bool noEase = false)
    {
        const float step = 1f / 60f;   // (the game's physics step)
        const float deep = 0.25f;
        if (!GkFloorPoints(c, i, up, in wt, in rb, in mp, out float lowest)) return;
        var comW = WorldTransform.Transform((Vector3D)mp.CenterOfMass, in wt);
        // at most 8 points, spread over where it is: its patch's far sides and corners, and the deepest
        _gkPick.Clear();
        if (_gkPts.Count <= 8) for (int k = 0; k < _gkPts.Count; k++) _gkPick.Add(k);
        else
        {
            int Best(Func<GkPt, float> score)
            {
                int bi = -1; float bs = float.MaxValue;
                for (int k = 0; k < _gkPts.Count; k++) { float sc = score(_gkPts[k]); if (sc < bs) { bs = sc; bi = k; } }
                return bi;
            }
            void Take(int k) { if (k >= 0 && !_gkPick.Contains(k) && _gkPick.Count < 8) _gkPick.Add(k); }
            Take(Best(p => p.H));
            Take(Best(p => p.X)); Take(Best(p => -p.X)); Take(Best(p => p.Z)); Take(Best(p => -p.Z));
            Take(Best(p => p.X + p.Z)); Take(Best(p => -p.X - p.Z)); Take(Best(p => p.X - p.Z)); Take(Best(p => p.Z - p.X));
        }
        int n = _gkPick.Count;
        Span<Vector3> r = stackalloc Vector3[8];
        Span<float> kn = stackalloc float[8], target = stackalloc float[8], lam = stackalloc float[8];
        for (int j = 0; j < n; j++)
        {
            var pt = _gkPts[_gkPick[j]];
            r[j] = (Vector3)(pt.P - comW);
            var probe = rb; probe.LinearVelocity = Vector3.Zero; probe.AngularVelocity = Vector3.Zero;
            probe.ApplyImpulseAt(in mp, in wt, pt.P, up);
            kn[j] = Vector3.Dot(probe.LinearVelocity + Vector3.Cross(probe.AngularVelocity, r[j]), up);
            // deep in it: eased out (at most 2 m/s); coming through: down no further than the floor's top in a step
            // (noEase: a part hung from what is held: no further in, never pushed out against its joint)
            target[j] = pt.H < -deep ? (noEase ? 0f : MathF.Min((-pt.H - deep) * 4f + 0.5f, 2f)) : -MathF.Max(0f, pt.H) / step;
            lam[j] = 0f;
        }
        for (int it = 0; it < 6; it++)
            for (int j = 0; j < n; j++)
            {
                if (kn[j] <= 1e-9f) continue;
                float vn = Vector3.Dot(rb.LinearVelocity + Vector3.Cross(rb.AngularVelocity, r[j]), up);
                float to = MathF.Max(0f, lam[j] + (target[j] - vn) / kn[j]), d = to - lam[j];   // (it only pushes, never pulls)
                if (d == 0f) continue;
                lam[j] = to;
                rb.ApplyImpulseAt(in mp, in wt, _gkPts[_gkPick[j]].P, up * d);
            }
        if (!c.CaughtLogged)
        {
            c.CaughtLogged = true;
            string what = i < c.EditorParts.Length ? Role(c.EditorParts[i]) : $"part {i}";
            ModLog.Write($"rig editor (GK): the floor caught its {what} {(lowest < -deep ? $"{-lowest:0.00} m deep in it" : "coming at it too fast to stop in a step")} (the game's physics let it in): stopped and eased out");
        }
    }

    /// <summary>
    /// The floor's catch for a set of parts joined by their joints (GkAssemblies): a part alone is stopped point by point
    /// (GkFloorContacts); a set hung from parts off the physics has each part stopped where it would go through the floor,
    /// never pushed out against its joint. A free set is left to the game's own contacts: the floor is a solid body of the
    /// physics that meets every layer of the copy. Each part was pushed out by itself, against its own joint (a ship
    /// standing on its legs was thrown about); from then
    /// </summary>
    static void GkFloorCatch(GkCopy c, GkAsm s, Vector3 up)
    {
        if (s.Anchored)
        {
            // (hung from what is held: each part stopped where it would go through the floor, as a contact would, never
            // pushed out against its joint: what holds it keeps it, the game's own contact does the rest)
            foreach (int i in s.Parts)
            {
                var g = c.Grids[i];
                if (i >= c.EditorParts.Length || !g.Data.TryGet<RigidBodyMassProperties>(out var mpa) || mpa.InvMass <= 0f || !g.Data.TryGet<RigidBodyData>(out var rba)) continue;
                var wta = g.Data.GetWorldTransform();
                var va = rba.LinearVelocity; var wa = rba.AngularVelocity;
                GkFloorContacts(c, i, up, in wta, ref rba, in mpa, noEase: true);
                if (rba.LinearVelocity != va || rba.AngularVelocity != wa) g.Data.Set(rba);
            }
            return;
        }
        if (s.Parts.Count == 1)
        {
            int i = s.Parts[0]; var g = c.Grids[i];
            if (i >= c.EditorParts.Length || !g.Data.TryGet<RigidBodyMassProperties>(out var mp1) || mp1.InvMass <= 0f || !g.Data.TryGet<RigidBodyData>(out var rb1)) return;
            var wt1 = g.Data.GetWorldTransform();
            var v1 = rb1.LinearVelocity; var w1 = rb1.AngularVelocity;
            GkFloorContacts(c, i, up, in wt1, ref rb1, in mp1);
            if (rb1.LinearVelocity != v1 || rb1.AngularVelocity != w1) g.Data.Set(rb1);
            return;
        }
        // (a free set of joined parts: nothing here. The game's own contacts land it, as they land a ship of the game's)
    }

    // ---- holds: what is held stays where it is, and moves only as a whole ----
    static readonly List<int> _gkGroup = new();

    /// <summary>Is a part held (pinned where it is: the torso by the whole mech's hold, a regular grid's main grid always)?</summary>
    static bool GkIsHeld(GkCopy c, int i) => i == 0 ? c.BodyHeld : GkFixed(c, i) || c.Held == null || i >= c.Held.Length || c.Held[i];   // (a regular grid's main grid as a torso)

    static bool _gkFlightLogged;

    /// <summary>A held part grabbed: it and the held parts joined to it come off their pins and move as one on the game's
    /// physics, so they can be dragged and thrown (held parts only went where the mouse put them, as a ghost would, and
    /// stayed hanging where let go). Its joints are locked once it has been still on the physics a few ticks (a hinge's
    /// angle is read fresh only once the physics has stepped it).</summary>
    static void GkStartFlight(GkCopy c, int part)
    {
        if (!GkIsHeld(c, part) || GkFrozen(c, part)) return;   // (a regular grid's main grid flies as a held torso does)
        c.Flying ??= new HashSet<int>();
        foreach (int k in GkHeldGroup(c, part)) if (!GkFixed(c, k)) c.Flying.Add(k);   // (a docked part rides on its part: GkFollowParent)
        c.FlightSettle = 3; c.ReleasedAt = -1; c.RestTicks = 0;
        if (!_gkFlightLogged) { _gkFlightLogged = true; ModLog.Write($"rig editor (GK): a held part taken hold of: it and the held parts joined to it ({c.Flying.Count}) move as one on the game's physics; let go gently they stay there, thrown they fly, land and are held again where they come to rest"); }
    }

    /// <summary>What flew is pinned again where it is, at rest.</summary>
    static void GkRepin(GkCopy c)
    {
        if (c.Flying == null) return;
        if (c.PinnedAt == null || c.PinnedAt.Length != c.Grids.Length) c.PinnedAt = new WorldTransform?[c.Grids.Length];
        foreach (int k in c.Flying)
        {
            var g = k < c.Grids.Length ? c.Grids[k] : null;
            if (g == null || !Live(g)) continue;
            if (g.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; g.Data.Set(rb); }
            // (a docked part locked to it: off the physics a tick later, once that lock is let go, and pinned where it is then, GkHolds)
            c.PinnedAt[k] = GkSimOff(c, k) ? g.Data.GetWorldTransform() : null;
        }
        c.Flying = null; c.ReleasedAt = -1; c.RestTicks = 0; c.FlightSettle = 0;
    }

    /// <summary>Each tick before gravity: a thrown group that has come to rest (still for a third of a second, or 10 s after
    /// it was let go) is pinned again where it lies.</summary>
    static void GkFlightRest(GkCopy c, double now)
    {
        if (c.Flying == null || c.DragPart >= 0 || c.ReleasedAt < 0) return;
        bool still = true;
        foreach (int k in c.Flying)
        {
            var g = k < c.Grids.Length ? c.Grids[k] : null;
            if (g == null || !Live(g) || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            if (rb.LinearVelocity.LengthSquared() > 0.15f * 0.15f || rb.AngularVelocity.LengthSquared() > 0.2f * 0.2f) { still = false; break; }
        }
        c.RestTicks = still ? c.RestTicks + 1 : 0;
        if (c.RestTicks >= 20 || now - c.ReleasedAt > 10.0) GkRepin(c);
    }

    /// <summary>The part dragged and the held parts joined to it through held parts: moved together, as one (a held part
    /// stays as it is to what it is held with). Never a frozen part, nor a regular grid's main grid.</summary>
    static List<int> GkHeldGroup(GkCopy c, int start)
    {
        _gkGroup.Clear();
        _gkGroup.Add(start);
        for (int q = 0; q < _gkGroup.Count; q++)
        {
            int at = _gkGroup[q];
            for (int k = 0; k < c.Grids.Length && k < c.EditorParts.Length; k++)
            {
                if (_gkGroup.Contains(k)) continue;
                bool joined = c.EditorParts[k].Parent == at || (at < c.EditorParts.Length && c.EditorParts[at].Parent == k);
                if (!joined) continue;
                var gk = c.Grids[k];
                if (gk == null || !Live(gk) || !GkIsHeld(c, k) || GkFrozen(c, k) || (c.Machine && k == 0)) continue;
                _gkGroup.Add(k);
            }
        }
        return _gkGroup;
    }

    /// <summary>The lowest point of some of its parts over the editor's ground, as they lie now.</summary>
    static float GkLowOf(GkCopy c, List<int> parts)
    {
        float low = float.MaxValue;
        var pose = c.Pose ?? c.Start;
        foreach (int i in parts)
        {
            if (i < 0 || i >= c.EditorParts.Length || i >= pose.Length) continue;
            var (bc, bh) = BoundOf(PartBoxes(c.EditorParts[i]));
            for (int k = 0; k < 8; k++)
                low = MathF.Min(low, Vector3.Transform(bc + new Vector3((k & 1) == 0 ? -bh.X : bh.X, (k & 2) == 0 ? -bh.Y : bh.Y, (k & 4) == 0 ? -bh.Z : bh.Z), pose[i]).Y);
        }
        return low;
    }
}
