using System;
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
/// GK's copy moved on its own joints. A free part the clip turned was sent, by speed, to where the editor's picture had it,
/// as a whole body: where the picture and the real joint differed the two pulled against each other, and the crane's
/// pistons came apart. The copy also began in the editor's picture as it was, its crane's last piston 42 m from where its
/// joint lets it be.
///
/// Now each joint is read off the copy's own blocks as it is built (its two pivots, which way it turns or slides, its own
/// limits). A pose is told to a joint as the value it has there, the nearest its block can take: a held part is set where
/// its joint puts it at that value (on what it hangs from, as that lies), and a free part is given the speed that turns or
/// slides it there along its joint only, carried by what it hangs from. Nothing pulls a part off its joint; the floor and
/// the rest of the copy stop it as they would; a part the player takes hold of moves on its joint too.
///
/// Docked parts (a connector's or landing gear's, no joint of their own) hang on the part they are on by a fixed joint of
/// the physics: on the physics while that part is, meeting the floor and the rest as the ship's own parts do; held where
/// they sit while it is held. Before, they were set beside it each tick on the ghost layer, meeting nothing.
/// </summary>
public static partial class GridNpc
{
    /// <summary>One joint of the copy as its blocks have it, in its two parts' own grid spaces.</summary>
    sealed class GkJoint
    {
        public bool Piston, BaseOnParent;
        public Matrix Pp, Pc;        // the joint's pivot on the parent's grid and on the part's own, each in its grid's space
        public Matrix Built;         // the part's grid in its parent's grid's space, as built
        public float Q0;             // the joint's value as built: a hinge's turn (JointAngle's), a piston's slide (its top along its base's axis)
        public float Sign = 1f;      // a turn (or slide) of the part by +x about Axis moves the value by Sign * x
        public Vector3 Axis, At;     // a hinge's axis and a point on it, a piston's way, in the parent's grid's space
        public bool Limited; public float Lo, Hi;   // its own limits (a piston's in its slide, a hinge's in the game's angle; a rotor: none)
        public float S = 1f, Off;    // a hinge: the game's angle = Wrap(S * (value - Off))
        public float Perp0, Gap0;    // as built: a piston's top off its base's line, a hinge's two pivots apart
        public int Stalled; public float LastRate, LastQ = float.NaN;   // the clip's drive: ticks it hasn't moved as sent (held back), what it did last tick
    }

    sealed partial class GkCopy
    {
        public GkJoint[] Geo;                      // each part's joint (null: none, or it couldn't be read)
        public WorldTransform[] DriveWas;          // each grid where it was at the last drive (a held part's speed from its moves)
        public bool[] DriveHad;
        public Matrix[] StartPlaced;               // where the start pose set each part (on its joints)
        public Keen.VRage.Physics.Constraints.IPhysicsConstraint[] DockFix;   // a docked part's fixed joint to the part it is on
        public bool DriveTold, StrainTold;
        public int DriveTick = -10;                // the tick DriveWas was noted at
    }

    /// <summary>A world place in the editor's space (the stage's).</summary>
    static Matrix GkStageM(GkCopy c, in WorldTransform w)
    {
        var r = WorldTransform.GetRelativeTransform(w, c.Stage);
        return Matrix.CreateFromQuaternion(r.Orientation) * Matrix.CreateTranslation((Vector3)r.Position);
    }

    /// <summary>A joint's value with its part at W (its grid in its parent's grid's space): a hinge's turn about the parent's
    /// pivot's axis, a piston's top along its base's axis (the game's own measure of a piston).</summary>
    static float GkJointValue(GkJoint g, in Matrix w)
    {
        if (!g.Piston) return JointAngle(g.Pp, g.Pc, Matrix.Identity, w);
        var pc = g.Pc * w;
        var b = g.BaseOnParent ? g.Pp : pc; var t = g.BaseOnParent ? pc : g.Pp;
        var z = Vector3.Normalize(Vector3.TransformNormal(Vector3.Backward, b));
        return Vector3.Dot(t.Translation - b.Translation, z);
    }

    /// <summary>Is a joint pulled off (its part at W)? A piston's top half a metre further off its base's line than as built,
    /// or half a metre past its travel; a hinge's two pivots a metre further apart than as built.</summary>
    static bool GkJointStrained(GkJoint g, in Matrix w)
    {
        var pc = g.Pc * w;
        if (!g.Piston) return MathF.Abs((pc.Translation - g.Pp.Translation).Length() - g.Gap0) > 1f;
        var b = g.BaseOnParent ? g.Pp : pc; var t = g.BaseOnParent ? pc : g.Pp;
        var z = Vector3.Normalize(Vector3.TransformNormal(Vector3.Backward, b)); var dv = t.Translation - b.Translation;
        float along = Vector3.Dot(dv, z), perp = (dv - z * along).Length();
        return perp - g.Perp0 > 0.5f || (g.Limited && (along < g.Lo - 0.5f || along > g.Hi + 0.5f));
    }

    /// <summary>The move (in the parent's grid's space, after its place as built) that changes a joint's value by x.</summary>
    static Matrix GkJointMove(GkJoint g, float x) => g.Piston
        ? Matrix.CreateTranslation(g.Axis * (x * g.Sign))
        : Matrix.CreateTranslation(-g.At) * Matrix.CreateFromAxisAngle(g.Axis, x * g.Sign) * Matrix.CreateTranslation(g.At);

    /// <summary>A value kept inside the joint's own limits (a hinge's, read in the game's angle).</summary>
    static float GkJointClamp(GkJoint g, float q)
    {
        if (!g.Limited || !float.IsFinite(q)) return q;
        if (g.Piston) return Math.Clamp(q, g.Lo, g.Hi);
        float gm = Wrap(g.S * (q - g.Off));
        if (gm >= g.Lo && gm <= g.Hi) return q;
        float to = MathF.Abs(Wrap(gm - g.Lo)) <= MathF.Abs(Wrap(gm - g.Hi)) ? g.Lo : g.Hi;
        return q + Wrap(Wrap(g.S * to + g.Off) - q);
    }

    /// <summary>Part i set where its joint puts it at the value the wanted place has (the nearest its block takes), on its
    /// parent as that lies (both in the editor's space). No joint read: the wanted place as it is.</summary>
    static Matrix GkJointPlace(GkCopy c, int i, in Matrix parent, in Matrix want, float? ease = null)
    {
        var g = c.Geo != null && i < c.Geo.Length ? c.Geo[i] : null;
        if (g == null) return want;
        try
        {
            float q = GkJointClamp(g, GkJointValue(g, want * Matrix.Invert(parent)));
            if (!float.IsFinite(q)) return want;
            if (ease is float now && float.IsFinite(now))
            {
                // (far from where it is: brought there over a few ticks, as a clip only begun is)
                float d = g.Piston ? q - now : Wrap(q - now);
                if (MathF.Abs(d) > (g.Piston ? 0.35f : 0.5f)) q = now + d * 0.2f;
            }
            var placed = g.Built * GkJointMove(g, g.Piston ? q - g.Q0 : Wrap(q - g.Q0)) * parent;
            return float.IsFinite(placed.M41) && float.IsFinite(placed.M42) && float.IsFinite(placed.M43) ? placed : want;
        }
        catch { return want; }
    }

    /// <summary>Each part's joint read off the copy as it is built (before anything moves it): its two pivots, which way it
    /// turns or slides, its own limits. How many were read.</summary>
    static int GkJointsRead(GkCopy c)
    {
        int n = c.Grids.Length, read = 0, odd = 0;
        c.Geo = new GkJoint[n];
        for (int i = 1; i < n; i++)
        {
            try
            {
                var ep = i < c.EditorParts.Length ? c.EditorParts[i] : null;
                int par = ep?.Parent ?? -1;
                if (ep == null || ep.Fixed || par < 0 || par >= n || c.Joints[i] == null || c.Grids[i] == null || c.Grids[par] == null || !Live(c.Grids[i]) || !Live(c.Grids[par])) continue;
                if (!GkLockable(c, i)) continue;   // (a joint the physics doesn't keep as a hinge or a piston (locked: its two halves move as one) is left as it was)
                var piston = PistonOf(c.Joints[i]);
                Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockComponent baseC = piston;
                Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent hinge = null;
                if (baseC == null) { hinge = HingeOf(c.Joints[i]); baseC = hinge; }
                var topC = baseC?.GetConnectedComponent();
                if (baseC == null || topC == null) continue;
                var gb = GridOf(baseC.Entity); var gt = GridOf(topC.Entity);
                bool onParent = gb == c.Grids[par] && gt == c.Grids[i], onChild = gb == c.Grids[i] && gt == c.Grids[par];
                if (!onParent && !onChild) continue;   // (its blocks aren't on these two grids)
                var mp = GkPoseOf(c, c.Grids[par]); var mc = GkPoseOf(c, c.Grids[i]);
                var basePiv = GkStageM(c, baseC.WorldSpacePivotTransform) * Matrix.Invert(onParent ? mp : mc);
                var topPiv = GkStageM(c, topC.WorldSpacePivotTransform) * Matrix.Invert(onParent ? mc : mp);
                var g = new GkJoint { Piston = piston != null, BaseOnParent = onParent };
                g.Pp = onParent ? basePiv : topPiv; g.Pc = onParent ? topPiv : basePiv;
                g.Built = mc * Matrix.Invert(mp);
                g.Q0 = GkJointValue(g, g.Built);
                if (g.Piston) g.Axis = Vector3.Normalize(Vector3.TransformNormal(Vector3.Backward, onParent ? g.Pp : g.Pc * g.Built));
                else { g.Axis = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, g.Pp)); g.At = g.Pp.Translation; }
                // (which way a move about its axis runs its value: tried, not assumed)
                float d = GkJointValue(g, g.Built * GkJointMove(g, 0.05f)) - g.Q0;
                if (!g.Piston) d = Wrap(d);
                if (!float.IsFinite(g.Q0) || !float.IsFinite(d) || MathF.Abs(MathF.Abs(d) - 0.05f) > 0.01f) { odd++; continue; }
                g.Sign = d >= 0f ? 1f : -1f;
                {
                    var pcB = g.Pc * g.Built;
                    if (g.Piston)
                    {
                        var bb = onParent ? g.Pp : pcB; var tt = onParent ? pcB : g.Pp;
                        var zz = Vector3.Normalize(Vector3.TransformNormal(Vector3.Backward, bb)); var dv = tt.Translation - bb.Translation;
                        g.Perp0 = (dv - zz * Vector3.Dot(dv, zz)).Length();
                    }
                    else g.Gap0 = (pcB.Translation - g.Pp.Translation).Length();
                }
                // its own limits: a piston's travel is its constraint's; a hinge's, in the game's angle, with how that runs
                // against this value (the editor's learned way: HingeConv) and where it stands as built
                var lim = c.Limits != null && i < c.Limits.Length ? c.Limits[i] : (float.MinValue, float.MaxValue);
                if (g.Piston)
                {
                    if (lim.Item1 > -1e6f && lim.Item2 < 1e6f && lim.Item2 >= lim.Item1) { g.Limited = true; g.Lo = lim.Item1; g.Hi = lim.Item2; }
                }
                else if (lim.Item1 > -10f && lim.Item2 < 10f && lim.Item2 >= lim.Item1 && hinge?.Entity != null
                         && hinge.Entity.Data.Has<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent.HingeData>())
                {
                    float built = hinge.Entity.Data.GetReadPtr<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent.HingeData>().CurrentAngle;
                    float s = HingeConv[onParent ? 0 : 1].Sign;   // (not learned yet: its limits left to its constraint)
                    if (s != 0f && float.IsFinite(built)) { g.S = s; g.Off = Wrap(g.Q0 - s * built); g.Limited = true; g.Lo = lim.Item1; g.Hi = lim.Item2; }
                }
                c.Geo[i] = g; read++;
            }
            catch { }
        }
        if (odd > 0) ModLog.Write($"rig editor (GK): {odd} joint(s) of '{c.Name}' couldn't be read off their blocks: held, those parts are set where the editor has them; free, they swing");
        return read;
    }

    /// <summary>A grid's motion now (world: speed, spin, where its centre of mass is): on the physics, its own; held (set by
    /// the mod), from where it was put since the last drive.</summary>
    static (Vector3 V, Vector3 W, Vector3D Com, bool Ok) GkMotionOf(GkCopy c, int i, float dt)
    {
        var g = c.Grids[i];
        if (g == null || !Live(g)) return default;
        var wt = g.Data.GetWorldTransform();
        var com = wt.Position;
        if (g.Data.TryGet<RigidBodyMassProperties>(out var mp)) com += (Vector3D)Vector3.Transform(mp.CenterOfMass, wt.Orientation);
        if (g.Data.Has<IsSimulated>())
            return g.Data.TryGet<RigidBodyData>(out var rb) ? (rb.LinearVelocity, rb.AngularVelocity, com, true) : (Vector3.Zero, Vector3.Zero, com, true);
        if (c.DriveWas == null || c.DriveHad == null || i >= c.DriveWas.Length || !c.DriveHad[i] || c.DriveTick != c.Tick - 1 || dt <= 0f) return (Vector3.Zero, Vector3.Zero, com, true);   // (noted the tick before only: a move since a pause is no speed)
        var was = c.DriveWas[i];
        var wasCom = was.Position;
        if (g.Data.TryGet<RigidBodyMassProperties>(out var mw)) wasCom += (Vector3D)Vector3.Transform(mw.CenterOfMass, was.Orientation);
        var v = (Vector3)((com - wasCom) / dt);
        var d = Quaternion.Normalize(wt.Orientation * Quaternion.Conjugate(was.Orientation));
        if (d.W < 0f) d = new Quaternion(-d.X, -d.Y, -d.Z, -d.W);
        var ax = new Vector3(d.X, d.Y, d.Z); float s = ax.Length();
        var w = s > 1e-6f ? ax / s * (2f * MathF.Atan2(s, d.W) / dt) : Vector3.Zero;
        if (!float.IsFinite(v.X + v.Y + v.Z) || !float.IsFinite(w.X + w.Y + w.Z) || v.Length() > 500f || w.Length() > 60f) return (Vector3.Zero, Vector3.Zero, com, true);
        return (v, w, com, true);
    }

    /// <summary>
    /// Each tick a clip plays (after its held parts are set): each free part it turns given the speed that turns or slides it
    /// along its own joint to the clip's value there (half the way a tick, no faster than 8 rad/s or 20 m/s), on top of how
    /// what it hangs from moves. Part by part from the torso out, so each is carried by its parent as that now goes.
    /// </summary>
    static void GkDriveJoints(GkCopy c, Matrix[] pose, float dt)
    {
        int n = Math.Min(c.Grids.Length, pose.Length);
        if (c.Geo == null || c.Swim || dt <= 0f || c.EditorParts == null) return;
        var mot = new (Vector3 V, Vector3 W, Vector3D Com, bool Ok)[n];
        for (int i = 0; i < n; i++) mot[i] = GkMotionOf(c, i, dt);
        int driven = 0;
        var rot = c.Stage.Orientation;
        for (int i = 1; i < n; i++)
        {
            if (c.PlayDriven == null || i >= c.PlayDriven.Length || !c.PlayDriven[i]) continue;
            var g = i < c.Geo.Length ? c.Geo[i] : null; var gr = c.Grids[i];
            if (g == null) continue;
            int par = c.EditorParts[i].Parent;
            if (gr == null || !Live(gr) || !gr.Data.Has<IsSimulated>() || GkFrozen(c, i) || GkFixed(c, i)
                || (GkIsHeld(c, i) && GkAnchored(c, i))          // (pinned where the clip has it: GkPlayTick)
                || (c.Flying != null && c.Flying.Contains(i))
                || (c.DragPart == i && !c.PlayDrag)              // (in the player's hand: theirs; its joint's value goes into the clip)
                || par < 0 || par >= n || c.Grids[par] == null || !Live(c.Grids[par]) || !mot[par].Ok)
            { g.LastQ = float.NaN; g.LastRate = 0f; g.Stalled = 0; continue; }   // (not driven this tick: counted afresh next time)
            try
            {
                var mp = GkPoseOf(c, c.Grids[par]); var mc = GkPoseOf(c, gr);
                var wNow = mc * Matrix.Invert(mp);
                float qNow = GkJointValue(g, wNow);
                float qWant = GkJointClamp(g, GkJointValue(g, pose[i] * Matrix.Invert(pose[par])));
                float d = g.Piston ? qWant - qNow : Wrap(qWant - qNow);
                if (!float.IsFinite(qNow) || !float.IsFinite(d)) continue;
                // (a joint pulled off its line or apart is never driven: speed given to it then only feeds what pulls on
                // it, and the physics' own joint brings it back.)
                if (GkJointStrained(g, wNow))
                {
                    g.LastQ = float.NaN; g.LastRate = 0f; g.Stalled = 0;
                    if (!c.StrainTold) { c.StrainTold = true; ModLog.Write($"rig editor (GK): '{c.Name}''s {Role(c.EditorParts[i])} is off its joint: the clip leaves it to the physics until it is back on"); }
                    continue;
                }
                // held back (by the floor, another part or its own limit): pressed on gently, never hammered at full speed
                // tick after tick. (Its way is never turned round: it is worked out from its own blocks, and a part pushed
                // back by what it met had its way turned round and then ran from where it was sent)
                if (float.IsFinite(g.LastQ) && MathF.Abs(g.LastRate) > 0.2f)
                {
                    float moved = g.Piston ? qNow - g.LastQ : Wrap(qNow - g.LastQ);
                    if (MathF.Abs(moved) < 0.2f * MathF.Abs(g.LastRate) * dt) g.Stalled = Math.Min(g.Stalled + 1, 1000); else g.Stalled = 0;
                }
                else g.Stalled = 0;   // (where it was sent: nothing holds it back)
                float most = g.Stalled >= 10 ? (g.Piston ? 1f : 0.5f) : (g.Piston ? 20f : 8f);
                float rate = Math.Clamp(d * 0.5f / dt, -most, most);
                g.LastQ = qNow; g.LastRate = rate;
                var (vp, wp, comP, _) = mot[par];
                var wt = gr.Data.GetWorldTransform();
                var comC = wt.Position;
                if (gr.Data.TryGet<RigidBodyMassProperties>(out var mm)) comC += (Vector3D)Vector3.Transform(mm.CenterOfMass, wt.Orientation);
                var v = vp + Vector3.Cross(wp, (Vector3)(comC - comP)); var w = wp;
                var axisW = Vector3.Transform(Vector3.Normalize(Vector3.TransformNormal(g.Axis, mp)), rot);
                float r = rate * g.Sign;
                if (g.Piston) v += axisW * r;
                else
                {
                    var pivW = c.Stage.Position + (Vector3D)Vector3.Transform(Vector3.Transform(g.At, mp), rot);
                    var spin = axisW * r;
                    w += spin; v += Vector3.Cross(spin, (Vector3)(comC - pivW));
                }
                if (!float.IsFinite(v.X + v.Y + v.Z) || !float.IsFinite(w.X + w.Y + w.Z) || !gr.Data.TryGet<RigidBodyData>(out var rb)) continue;
                rb.LinearVelocity = v; rb.AngularVelocity = w;
                gr.Data.Set(rb);
                mot[i] = (v, w, comC, true);
                driven++;
            }
            catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): a joint moved by the clip", e); } }
        }
        GkDriveNote(c);
        if (driven > 0 && !c.DriveTold) { c.DriveTold = true; ModLog.Write($"rig editor (GK): the clip moves {driven} free part(s) of '{c.Name}''s copy along their own joints (each its hinge's turn or its piston's slide, carried by what it hangs from)"); }
    }

    /// <summary>Where each grid is now, for the next drive's speeds of what the mod moves.</summary>
    static void GkDriveNote(GkCopy c)
    {
        int n = c.Grids.Length;
        if (c.DriveWas == null || c.DriveWas.Length != n) { c.DriveWas = new WorldTransform[n]; c.DriveHad = new bool[n]; }
        for (int i = 0; i < n; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) { c.DriveHad[i] = false; continue; }
            c.DriveWas[i] = g.Data.GetWorldTransform(); c.DriveHad[i] = true;
        }
        c.DriveTick = c.Tick;
    }

    /// <summary>The clip stopped: its joints' drive forgotten (begun afresh next time).</summary>
    static void GkDriveEnd(GkCopy c)
    {
        if (c?.Geo != null) foreach (var g in c.Geo) if (g != null) { g.LastQ = float.NaN; g.LastRate = 0f; g.Stalled = 0; }
        if (c != null) c.DriveHad = null;
    }

    /// <summary>Does the clip playing move part i on its joint (a channel of its own in it, its joint read)?</summary>
    static bool GkClipTurns(GkCopy c, int i) =>
        c.PlayPose != null && !c.Swim && c.PlayDriven != null && i < c.PlayDriven.Length && c.PlayDriven[i] && c.Geo != null && i < c.Geo.Length && c.Geo[i] != null;

    /// <summary>The start pose on the copy's joints: the torso where the editor has it, each part where its joint puts it at
    /// the value the editor's pose has (inside its block's limits), on its parent as that is set; a docked part where it sits
    /// on its part; a part whose joint wasn't read, on its parent as the editor has it there.</summary>
    static Matrix[] GkStartOnJoints(GkCopy c)
    {
        int n = c.Grids.Length;
        var placed = new Matrix[n];
        for (int i = 0; i < n; i++)
        {
            placed[i] = i < c.Start.Length ? c.Start[i] : Matrix.Identity;
            int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
            if (i == 0 || par < 0 || par >= i || i >= c.Start.Length || par >= c.Start.Length) continue;
            try
            {
                var want = c.Start[i] * Matrix.Invert(c.Start[par]) * placed[par];   // (its place on its parent as the editor has it)
                placed[i] = !GkFixed(c, i) && c.Geo != null && i < c.Geo.Length && c.Geo[i] != null ? GkJointPlace(c, i, placed[par], want) : want;
            }
            catch { placed[i] = c.Start[i]; }
        }
        c.StartPlaced = placed;
        return placed;
    }

    // ---- the floor on and off ----
    /// <summary>Is the floor there to stand on (built, and the editor's Floor toggle on)?</summary>
    static bool GkFloorOn(GkCopy c) => c.Floor != null && !c.FloorOff;

    /// <summary>Where the floor is kept: as made, or far below the stage with the toggle off.</summary>
    static WorldTransform GkFloorWhere(GkCopy c) => c.FloorOff ? new WorldTransform(c.FloorAt.Position + GkFloorAway(c), c.FloorAt.Orientation) : c.FloorAt;
    static Vector3D GkFloorAway(GkCopy c) => (Vector3D)(Vector3.Transform(Vector3.Down, c.Stage.Orientation) * 12000f);   // (inside the 20 km nothing is spawned in: GkPreventEncounters)

    /// <summary>The floor and the blocks on it taken far below the stage (off: out of sight and reach, the copy falls as it
    /// would in space) or put back (on). Moved, not removed: building them again takes the game a while.</summary>
    static void GkFloorShow(GkCopy c, bool on)
    {
        // (back on with part of the copy under its top: the floor would come down through it and the physics would throw it
        // out. The copy is set back where it began first)
        bool under = false;
        if (on && c.FloorOff && c.Floor != null && c.Ready && c.Grids != null)
        {
            var all = new System.Collections.Generic.List<int>();
            for (int i = 0; i < c.Grids.Length; i++) if (c.Grids[i] != null && Live(c.Grids[i])) all.Add(i);
            try { under = GkLowOf(c, all) < c.FloorY - 0.05f; } catch { }
        }
        c.FloorOff = !on;
        if (under) { c.PlayOffset = Vector3.Zero; c.PlayVel = Vector3.Zero; GkPose(c); GkTell(c, "The floor is back: the copy was under it, so it is set back where it began."); }
        if (c.Floor == null) return;
        var away = GkFloorAway(c);
        try { var home = GkFloorWhere(c); if (Live(c.Floor)) c.Floor.Data.SetWorldTransform(in home); } catch { }
        foreach (var bg in c.BlockGrids.Values)
        {
            if (!Live(bg)) continue;
            try { var wt = bg.Data.GetWorldTransform(); var to = new WorldTransform(wt.Position + (on ? -away : away), wt.Orientation); bg.Data.SetWorldTransform(in to); } catch { }
        }
        ModLog.Write(on ? $"rig editor (GK): Floor on: '{c.Name}''s floor and its blocks are back under it"
                        : $"rig editor (GK): Floor off: '{c.Name}''s floor and its blocks are moved 12 km below the stage, out of sight and reach (nothing stops the copy falling)");
    }

    /// <summary>For the log: the part furthest from where the start pose set it, and how far (empty: none set).</summary>
    static string GkMovedMost(GkCopy c)
    {
        if (c.StartPlaced == null || c.Grids == null) return "";
        float best = 0f; int at = -1;
        for (int i = 0; i < c.Grids.Length && i < c.StartPlaced.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            float d = (GkPoseOf(c, g).Translation - c.StartPlaced[i].Translation).Length();
            if (d > best) { best = d; at = i; }
        }
        if (at < 0 || best < 0.05f || at >= c.EditorParts.Length) return "";
        var p = c.EditorParts[at];
        return $"; the most: its {Role(p)}{(string.IsNullOrWhiteSpace(p.Grid) ? "" : $" ({p.Grid})")}, {best:0.00} m from where it was set";
    }

    /// <summary>A regular grid's floor lowered under a pose it is set in that reaches below it (never raised: it stays where
    /// it was unless a pose needs it lower). Its blocks go down with it.</summary>
    static void GkFloorUnder(GkCopy c, Matrix[] placed)
    {
        if (c.Floor == null || !Live(c.Floor) || placed == null) return;
        float low = float.MaxValue;
        try
        {
            for (int i = 0; i < c.EditorParts.Length && i < placed.Length && i < c.Grids.Length; i++)
            {
                if (c.Grids[i] == null || !Live(c.Grids[i])) continue;
                var (bc, bh) = BoundOf(PartBoxes(c.EditorParts[i]));
                for (int k = 0; k < 8; k++)
                    low = MathF.Min(low, Vector3.Transform(bc + new Vector3((k & 1) == 0 ? -bh.X : bh.X, (k & 2) == 0 ? -bh.Y : bh.Y, (k & 4) == 0 ? -bh.Z : bh.Z), placed[i]).Y);
            }
        }
        catch { return; }
        if (!float.IsFinite(low) || low >= c.FloorY + 0.03f || low < c.FloorY - 2000f) return;
        float drop = c.FloorY - (low - 0.06f);
        c.FloorY -= drop;
        var down = (Vector3D)(Vector3.Transform(Vector3.Down, c.Stage.Orientation) * drop);
        c.FloorAt = new WorldTransform(c.FloorAt.Position + down, c.FloorAt.Orientation);
        try { var home = GkFloorWhere(c); c.Floor.Data.SetWorldTransform(in home); } catch { }
        foreach (var bg in c.BlockGrids.Values)
        {
            if (!Live(bg)) continue;
            try { var wt = bg.Data.GetWorldTransform(); var to = new WorldTransform(wt.Position + down, wt.Orientation); bg.Data.SetWorldTransform(in to); } catch { }
        }
        c.LatticeMin = new Vector3(c.LatticeMin.X, c.LatticeMin.Y - drop, c.LatticeMin.Z);
        GkBlocksTell(c);
        ModLog.Write($"rig editor (GK): '{c.Name}''s floor lowered {drop:0.00} m: the pose it is set in reaches below where it was");
    }

    /// <summary>The layers the copy takes no impact damage from, nor gives any to: the grids' own, the floor's and the
    /// docked parts' (the ghost layer).</summary>
    static Keen.VRage.Library.Utils.StringId[] GkSafeLayers()
    {
        if (_gkSafeLayers != null) return _gkSafeLayers;
        var list = new System.Collections.Generic.List<Keen.VRage.Library.Utils.StringId>(GridLayerIds());
        if (!list.Contains(GkFloorLayerId)) list.Add(GkFloorLayerId);
        if (!list.Contains(GhostLayer)) list.Add(GhostLayer);
        return _gkSafeLayers = list.ToArray();
    }
    static Keen.VRage.Library.Utils.StringId[] _gkSafeLayers;

    // ---- the floor's layer ----
    static readonly Keen.VRage.Library.Utils.StringId GkFloorLayerId = Keen.VRage.Library.Utils.StringId.Get("Default");
    static bool _gkFloorLayerLogged;

    /// <summary>The floor (or a block on it) on the game's Default layer: grids meet it as they meet the Grids layer, and so
    /// do the copy's docked parts on the ghost layer (Ragdolls), which meet no grid (the game's layer table).</summary>
    static void GkFloorLayer(Session server, Entity g)
    {
        try
        {
            var phys = server?.TryGet<Keen.VRage.Physics.IPhysics>();
            if (phys == null || g == null || !Live(g) || !phys.TryGetEntityLayer(g.DEntity, out var now)) return;
            if (now != GkFloorLayerId) phys.SetEntityLayer(g.DEntity, GkFloorLayerId);
            if (!_gkFloorLayerLogged) { _gkFloorLayerLogged = true; ModLog.Write($"rig editor (GK): its floor is on the '{GkFloorLayerId}' layer (from '{now}'): the copy's grids and its docked parts both land on it"); }
        }
        catch (Exception e) { if (!_gkFloorLayerLogged) { _gkFloorLayerLogged = true; ModLog.Error("rig editor (GK): the floor's layer", e); } }
    }

    // ---- docked parts on a fixed joint ----
    /// <summary>Each docked part fixed to the part it is on, where it sits on it (the physics' own fixed joint: the two meet
    /// nothing of each other, as a hinge's halves don't). How many.</summary>
    static int GkDocksFix(Session server, GkCopy c)
    {
        int n = c.Grids.Length, made = 0;
        c.DockFix = new Keen.VRage.Physics.Constraints.IPhysicsConstraint[n];
        var phys = server?.TryGet<Keen.VRage.Physics.IPhysics>();
        c.Phys = phys;   // (its docked parts' shared motions are made and let go with it later: GkDockWeld, GridNpcGkWeld.cs)
        if (phys == null) return 0;
        for (int i = 1; i < n; i++)
        {
            if (!GkFixed(c, i) || c.Grids[i] == null || !Live(c.Grids[i])) continue;
            int par = c.EditorParts[i].Parent;
            var gp = par >= 0 && par < n ? c.Grids[par] : null;
            if (gp == null || !Live(gp) || c.Start == null || i >= c.Start.Length || par >= c.Start.Length) continue;
            try
            {
                var at = RigRel(c.Start[i] * Matrix.Invert(c.Start[par]));   // (where it sits on its part: GkFollowParent's place)
                var args = new Keen.VRage.Physics.Constraints.Arguments.FixedConstraintArgs { PivotA = RelativeTransform.Identity, PivotB = at };
                c.DockFix[i] = phys.AllocateConstraint(c.Grids[i].DEntity, gp.DEntity, args);
                if (c.DockFix[i] != null) made++;
            }
            catch (Exception e) { c.DockFix[i] = null; if (!_gkDockErr) { _gkDockErr = true; ModLog.Error("rig editor (GK): a docked part's fixed joint (it is set beside its part instead)", e); } }
        }
        return made;
    }
    static bool _gkDockErr;

    /// <summary>The docked parts' fixed joints taken away (the copy removed).</summary>
    static void GkDocksFree(Session server, GkCopy c)
    {
        if (c?.DockFix == null) return;
        var phys = server?.TryGet<Keen.VRage.Physics.IPhysics>();
        for (int i = 0; i < c.DockFix.Length; i++)
        {
            var k = c.DockFix[i] ?? (c.DockWeld != null && i < c.DockWeld.Length ? c.DockWeld[i] : null);   // (its fixed joint, or its shared motion in its place)
            if (k == null) continue;
            c.DockFix[i] = null;
            if (c.DockWeld != null && i < c.DockWeld.Length) c.DockWeld[i] = null;
            if (c.WeldAt != null && i < c.WeldAt.Length && c.WeldAt[i] == _frame) continue;   // (made or let go this very tick: left to go with its grids)
            // (only while both its grids are there: a grid removed takes its joints with it, and the game asserts on one
            // destroyed twice)
            int par = c.EditorParts != null && i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
            var gi = c.Grids != null && i < c.Grids.Length ? c.Grids[i] : null; var gp = c.Grids != null && par >= 0 && par < c.Grids.Length ? c.Grids[par] : null;
            if (gi == null || gp == null || !Live(gi) || !Live(gp)) continue;
            try { phys?.DestroyConstraint(k); } catch { }
        }
    }

    /// <summary>A docked part, each tick: with a fixed joint and its part on the physics, it is on the physics too and its
    /// joint carries it (true). Else it is set where it sits on its part, off the physics (false: GkFollowParent).</summary>
    static bool GkDockRides(GkCopy c, int i, Entity g)
    {
        if (c.DockFix == null || i >= c.DockFix.Length || (c.DockFix[i] == null && !GkDockWelded(c, i)) || c.Swim) return false;
        int par = c.EditorParts[i].Parent;
        var gp = par >= 0 && par < c.Grids.Length ? c.Grids[par] : null;
        if (gp == null || !Live(gp) || !gp.Data.Has<IsSimulated>()) return false;
        try
        {
            if (!g.Data.Has<IsSimulated>())
            {
                // (going as its part goes the moment it is on the physics: no jerk on its joint)
                if (gp.Data.TryGet<RigidBodyData>(out var prb) && g.Data.TryGet<RigidBodyData>(out var orb))
                {
                    var pw = gp.Data.GetWorldTransform(); var com = pw.Position;
                    if (gp.Data.TryGet<RigidBodyMassProperties>(out var pm)) com += (Vector3D)Vector3.Transform(pm.CenterOfMass, pw.Orientation);
                    var ow = g.Data.GetWorldTransform(); var own = ow.Position;
                    if (g.Data.TryGet<RigidBodyMassProperties>(out var om)) own += (Vector3D)Vector3.Transform(om.CenterOfMass, ow.Orientation);
                    orb.AngularVelocity = prb.AngularVelocity; orb.LinearVelocity = prb.LinearVelocity + Vector3.Cross(prb.AngularVelocity, (Vector3)(own - com));
                    g.Data.Set(orb);
                }
                if (InGroup(g)) return false;   // (never on the physics while in a shared motion: the game's own crash)
                g.Data.Set(default(IsSimulated));
            }
            if (c.PinnedAt != null && i < c.PinnedAt.Length) c.PinnedAt[i] = null;
            if (c.FrozenAt != null && i < c.FrozenAt.Length) c.FrozenAt[i] = null;
            return true;
        }
        catch { return false; }
    }
}
