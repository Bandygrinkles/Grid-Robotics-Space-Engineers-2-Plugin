using System;
using System.Collections.Generic;
using System.Linq;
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
/// GK on the game's physics: a clip playing on the real copy, and its joints turned by their blocks' velocity or the
/// angle bar. While the editor plays a clip, the copy's held parts go where the clip has them (a held part is pinned
/// where the editor puts it: the clip puts it now), its free parts swinging after them on their joints as the physics has
/// them. A joint's velocity turns it about its axis, with all that hangs from it, as its block would; the angle bar sets
/// it.
/// </summary>
public static partial class GridNpc
{
    sealed partial class GkCopy
    {
        public RigMechView View;                // the editor's parts (each joint's pivot and axis, as built): turning them
        public Dictionary<int, float> Spin;     // part -> how fast its joint turns (the editor's units a second: rad, a piston's m)
        public Dictionary<int, float> TurnTo;   // part -> the value its joint is set to, once (the angle bar)
        // (Now it goes to the value over a few ticks, by its joint, and what hangs from it follows on the physics)
        public Dictionary<int, float> TurnGoal; public Dictionary<int, double> TurnGoalAt;   // part -> the value its joint goes to, since when
        public Dictionary<int, (float Was, int Still)> TurnSeen;                              // part -> its value last tick, ticks it hasn't moved
        public Dictionary<int, float> TurnReach;                                              // part -> how far what turns with it reaches from its pivot (m)
        public Matrix[] PlayPose, PlayFrom;     // a clip playing: where its held parts go (the pose told last, and where they had got to)
        public double PlayAt = -1, PlayGap = 1.0 / 30;
        public bool PlayLogged, SpinLogged;
        // (it plays on where it is put, and stays there)
        public Vector3 PlayOffset, PlayOffsetFrom, PlayDragFrom; public bool PlayDrag;
        public bool[] PlayDriven;            // the parts the clip turns (a channel of their own in it)
        public HashSet<Entity> Placed;       // the grids sent to their places now
        public bool DriveLogged;
        // (where it plays falls to the floor under the stage's gravity, and flies when it is thrown)
        public Vector3 PlayVel; public bool RootLogged;
        // (With nothing held or frozen, the part taken hold of leads: off the physics while it is dragged, moved where the
        // mouse goes, the rest hanging from it and following on its joints; let go, it is on the physics again with the
        // speed it had)
        public int LeadPart = -1; public Vector3 LeadVel;
    }

    /// <summary>The clip as it plays, each refresh of the editor (null: it stopped; the held parts stay where it left them).</summary>
    internal static void GkPlay(int id, Matrix[] pose, bool[] driven = null)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        double now = ServerClock.Elapsed.TotalSeconds;
        if (pose == null || c.Grids == null || pose.Length != c.Grids.Length) { c.PlayPose = null; c.PlayFrom = null; c.PlayAt = -1; c.PlayVel = Vector3.Zero; GkUnplaceAll(c); GkDriveEnd(c); return; }
        c.PlayDriven = driven;
        // (begun with the whole mech free: it plays where it lies, standing up there)
        if (c.PlayPose == null && c.Ready && !GkIsHeld(c, 0) && c.Grids[0] != null && Live(c.Grids[0]))
        {
            try
            {
                var lies = GkPoseOf(c, c.Grids[0]).Translation; var has = pose[0].Translation;
                c.PlayOffset = new Vector3(lies.X - has.X, MathF.Max(0f, lies.Y - has.Y), lies.Z - has.Z); c.PlayVel = Vector3.Zero;
            }
            catch { }
        }
        // (from where the last one had got to: no jump back when one comes early or late)
        c.PlayFrom = c.PlayPose != null ? GkPlayNow(c, now) : null;
        if (c.PlayAt > 0) c.PlayGap = Math.Clamp(now - c.PlayAt, 1.0 / 120, 0.2);
        c.PlayPose = pose; c.PlayAt = now;
        if (!c.PlayLogged) { c.PlayLogged = true; ModLog.Write($"rig editor (GK): a clip plays on '{c.Name}''s real copy: its held parts are set on their joints where the clip has them, its free parts moved along their joints on the physics (the joints it leaves alone swing)"); }
    }

    /// <summary>The joints turning by their blocks' velocity (part -> the editor's units a second; empty: none).</summary>
    internal static void GkSpin(int id, RigMechView view, Dictionary<int, float> spin)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        c.View = view; c.Spin = spin;
        if (spin != null && spin.Count > 0 && !c.SpinLogged)
        {
            c.SpinLogged = true;
            ModLog.Write($"rig editor (GK): a joint turns by its block's velocity on '{c.Name}''s real copy ({string.Join(", ", spin.Select(kv => $"part {kv.Key} at {kv.Value:0.###} a second"))})");
        }
    }

    /// <summary>A joint set to a value once (the angle bar's, in the editor's units).</summary>
    internal static void GkTurn(int id, RigMechView view, int part, float to)
    {
        var c = _gkc;
        if (c == null || c.Id != id || !c.Ready || !float.IsFinite(to)) return;
        c.View = view; (c.TurnTo ??= new())[part] = to;
    }

    /// <summary>The clip's pose now: between the one before and the last one told, as far as the time between them has gone.</summary>
    static Matrix[] GkPlayNow(GkCopy c, double now)
    {
        var to = c.PlayPose; var from = c.PlayFrom;
        if (to == null) return null;
        float u = (float)Math.Clamp((now - c.PlayAt) / Math.Max(1.0 / 120, c.PlayGap), 0.0, 1.0);
        if (from == null || from.Length != to.Length || u >= 1f) return to;
        var r = new Matrix[to.Length];
        for (int i = 0; i < r.Length; i++)
        {
            var a = RigRel(from[i]); var b = RigRel(to[i]);
            var m = RelativeTransform.Slerp(in a, in b, u);
            r[i] = Matrix.CreateFromQuaternion(m.Orientation) * Matrix.CreateTranslation(m.Position);
        }
        return r;
    }

    /// <summary>Server, each tick after the holds: a clip playing puts each held part where it has it (one far from there,
    /// just come to rest from a throw or the clip only begun, is brought there over a few ticks). Told nothing for half a
    /// second: stopped.</summary>
    static void GkPlayTick(GkCopy c, double now, float dt)
    {
        if (c.PlayPose == null) return;
        if (now - c.PlayAt > 0.5) { c.PlayPose = null; c.PlayFrom = null; c.PlayAt = -1; c.PlayVel = Vector3.Zero; GkUnplaceAll(c); GkDriveEnd(c); return; }
        var pose = GkPlayNow(c, now);
        if (pose == null || c.PinnedAt == null) return;
        GkPlayRoot(c, dt);
        // the held parts pinned (every joint up to the torso held) first, from the torso out: the torso where the clip
        // plays it, each other one where its joint puts it at the clip's value, on its parent as that now lies (each was
        // set where the editor's picture had it, off its joint where the two differed); then the free ones moved on their
        // joints, carried by those (GridNpcGkDrive.cs)
        for (int i = 0; i < c.Grids.Length && i < pose.Length && i < c.PinnedAt.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            if (GkFixed(c, i)) { if (!GkDockRides(c, i, g)) GkFollowParent(c, i, g); continue; }   // (docked: with its part, now, in order)
            if (!GkIsHeld(c, i) || GkFrozen(c, i) || (c.Flying != null && c.Flying.Contains(i))) continue;
            // (a regular grid's main grid too, held: where its clip plays it, as a torso)
            if (!GkAnchored(c, i)) continue;     // (it rides on a free part: carried on its joint)
            if (g.Data.Has<IsSimulated>()) continue;   // (still on the physics a tick, a docked part's lock on it being let go: placed once it is off it, GridNpcGkWeld.cs)
            var have = g.Data.GetWorldTransform();
            int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
            WorldTransform want;
            if (i > 0 && par >= 0 && par < i && par < pose.Length && c.Grids[par] != null && Live(c.Grids[par]) && c.Geo != null && i < c.Geo.Length && c.Geo[i] != null)
            {
                var mp = GkPoseOf(c, c.Grids[par]);
                float qNow = GkJointValue(c.Geo[i], GkPoseOf(c, g) * Matrix.Invert(mp));
                want = RigRel(GkJointPlace(c, i, mp, pose[i] * Matrix.Invert(pose[par]) * mp, qNow)) * c.Stage;
            }
            else
            {
                want = RigRel(pose[i] * Matrix.CreateTranslation(c.PlayOffset)) * c.Stage;
                double far = (want.Position - have.Position).Length();
                float turn = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(want.Orientation, have.Orientation)), 0f, 1f));
                if (far > 0.35 || turn > 0.5f)   // (more than a fast clip moves a part in a tick)
                    want = new WorldTransform(Vector3D.Lerp(in have.Position, in want.Position, 0.2f), Quaternion.Slerp(have.Orientation, want.Orientation, 0.2f));
            }
            if (!GkOk(in want)) continue;   // (a pose that isn't one is never put on a grid)
            c.PinnedAt[i] = want;
            if (!GkSameAt(have, want)) g.Data.SetWorldTransform(in want);
        }
        GkPlayFree(c, pose);
        GkDriveJoints(c, pose, dt);
    }

    /// <summary>Server, each tick after the holds: each joint set by the angle bar goes on toward its value (no faster than
    /// what hangs from it can follow); each joint with a velocity turns on by it.</summary>
    static void GkSpinTick(GkCopy c, float dt)
    {
        bool spins = c.Spin != null && c.Spin.Count > 0, turns = c.TurnTo != null && c.TurnTo.Count > 0, goals = c.TurnGoal != null && c.TurnGoal.Count > 0;
        if (!spins && !turns && !goals) return;
        var view = c.View;
        if (view == null || view.Parts.Length != c.Grids.Length || view.RestM.Length != c.Grids.Length || c.FlightSettle > 0) return;
        try
        {
            double now = ServerClock.Elapsed.TotalSeconds;
            if (turns)
            {
                c.TurnGoal ??= new(); c.TurnGoalAt ??= new(); c.TurnSeen ??= new();
                // (a goal moved on keeps its count of ticks held back: a ring or bar pushed against the floor gives up)
                foreach (var (part, to) in c.TurnTo) { if (!c.TurnGoal.ContainsKey(part)) c.TurnReach?.Remove(part); c.TurnGoal[part] = to; c.TurnGoalAt[part] = now; }
                c.TurnTo.Clear();
            }
            if (c.TurnGoal != null && c.TurnGoal.Count > 0)
                foreach (int part in c.TurnGoal.Keys.ToList())
                {
                    bool done = GkTurnToward(c, view, part, c.TurnGoal[part], dt);
                    if (done || !c.TurnGoalAt.TryGetValue(part, out double since) || now - since > 8.0) { c.TurnGoal.Remove(part); c.TurnGoalAt.Remove(part); c.TurnSeen?.Remove(part); c.TurnReach?.Remove(part); }
                }
            if (spins)
                foreach (var (part, rate) in c.Spin)
                    if (rate != 0f && float.IsFinite(rate) && !(c.TurnGoal != null && c.TurnGoal.ContainsKey(part))) GkTurnJoint(c, view, part, null, rate * dt, dt);
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): turning a joint", e); } }
    }

    static bool _gkTurnLogged, _gkTurnStuckLogged;
    static double _gkFixedToldAt = -10;

    /// <summary>A joint set by the angle bar (or a rotor's ring), one tick on toward its value: true once it is there (or
    /// can't get there: held back by the floor or another part for three quarters of a second). It follows the bar at once,
    /// 0.6 rad (a piston's 0.5 m) a tick at most, so a far jump takes a few ticks; on the physics it is stopped as it gets
    /// there, so it doesn't run on past it.</summary>
    static bool GkTurnToward(GkCopy c, RigMechView view, int i, float want, float dt)
    {
        if (i <= 0 || i >= view.Parts.Length || GkFrozen(c, i) || dt <= 0f) return true;
        if (GkFixed(c, i))
        {
            double t = ServerClock.Elapsed.TotalSeconds;
            if (t - _gkFixedToldAt > 2.0) { _gkFixedToldAt = t; GkTell(c, "That part is docked, or its joint is locked in its design: it doesn't turn."); }
            return true;
        }
        var p = view.Parts[i];
        if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) return true;
        var g = c.Grids[i]; var gp = c.Grids[p.Parent];
        if (g == null || !Live(g) || gp == null || !Live(gp)) return true;
        if (c.Flying != null && c.Flying.Contains(i)) return false;   // (thrown with what is held with it: after it lands)
        float now = GkSim.ValueOf(view, i, GkPoseOf(c, g), GkPoseOf(c, gp));
        if (!float.IsFinite(now)) return true;
        bool round = p.Kind == 0 && RigRound(p.Min, p.Max);
        want = round ? Wrap(want) : Math.Clamp(want, p.Min, p.Max);
        float d = round ? Wrap(want - now) : want - now;
        if (!float.IsFinite(d) || MathF.Abs(d) < (p.Kind == 1 ? 0.003f : 0.002f)) { GkTurnStop(c, i, g); return true; }
        // (held back: not moved for 45 ticks while it is driven)
        c.TurnSeen ??= new();
        (float Was, int Still) seen = c.TurnSeen.TryGetValue(i, out var s) ? s : (float.NaN, 0);
        int still = float.IsFinite(seen.Was) && MathF.Abs(round ? Wrap(now - seen.Was) : now - seen.Was) < 1e-4f ? seen.Still + 1 : 0;
        c.TurnSeen[i] = (now, still);
        if (still >= 45)
        {
            if (!_gkTurnStuckLogged) { _gkTurnStuckLogged = true; ModLog.Write($"rig editor (GK): '{c.Name}''s {Role(c.EditorParts[i])} couldn't be turned on to the angle bar's value (something holds it back): left where it got to"); }
            GkTurnStop(c, i, g);
            return true;
        }
        // (a hinge or rotor: no faster than turns the far end of what turns with it at 30 m/s, so nothing hanging from it is
        // flung; most turns by hand are slower than that)
        float most = p.Kind == 1 ? 0.5f : MathF.Min(0.6f, MathF.Max(0.5f, 30f / GkTurnReach(c, view, i)) * dt);
        GkTurnJoint(c, view, i, null, Math.Clamp(d, -most, most), dt);
        return false;
    }

    /// <summary>How far out from its joint's pivot what turns with part i reaches (its own blocks and all that hangs from
    /// it), m; read once a turn.</summary>
    static float GkTurnReach(GkCopy c, RigMechView view, int i)
    {
        c.TurnReach ??= new();
        if (c.TurnReach.TryGetValue(i, out float had)) return had;
        float reach = 1f;
        try
        {
            var p = view.Parts[i];
            var mine = GkPoseOf(c, c.Grids[i]);
            var pivot = Vector3.Transform(p.Pivot, Matrix.Invert(view.RestM[i]) * mine);
            int n = Math.Min(view.Parts.Length, c.Grids.Length);
            var under = new bool[n]; under[i] = true;
            for (int k = i; k < n; k++)
            {
                if (k > i) { int pk = view.Parts[k].Parent; under[k] = pk >= 0 && pk < k && under[pk]; }
                if (!under[k] || c.Grids[k] == null || !Live(c.Grids[k]) || k >= c.EditorParts.Length) continue;
                var (bc, bh) = BoundOf(PartBoxes(c.EditorParts[k]));
                float r = (Vector3.Transform(bc, GkPoseOf(c, c.Grids[k])) - pivot).Length() + bh.Length();
                if (float.IsFinite(r)) reach = MathF.Max(reach, r);
            }
        }
        catch { reach = MathF.Max(1f, 2f * GkReachOf(c, i)); }
        c.TurnReach[i] = reach;
        return reach;
    }

    /// <summary>A joint turned to its value: on the physics its part goes on as what it hangs from goes (its own turn's speed
    /// taken off it); then the physics has it.</summary>
    static void GkTurnStop(GkCopy c, int i, Entity g)
    {
        if (c.Swim || g == null || !Live(g) || !g.Data.Has<IsSimulated>()) return;
        GkWithParent(c, i, g);
    }

    /// <summary>One joint of the copy turned, to a value or on by so much (never past its limits; a rotor with none goes
    /// right round). Off the physics (held where it is), it and the parts under it held so with it go round its axis as one
    /// (their pins with them); on the physics, it is given the speed that turns it so along its own joint. Either way what
    /// hangs from it on the physics follows on its joints, as it would from its block turning; a frozen part stays where it
    /// is, one in the player's hands is left to them.</summary>
    static void GkTurnJoint(GkCopy c, RigMechView view, int i, float? to, float by, float dt = 1f / 60f)
    {
        if (i <= 0 || i >= view.Parts.Length || GkFixed(c, i)) return;   // (docked, or locked in its design: it doesn't turn)
        var p = view.Parts[i];
        if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) return;
        var g = c.Grids[i]; var gp = c.Grids[p.Parent];
        if (g == null || !Live(g) || gp == null || !Live(gp) || GkFrozen(c, i)) return;
        if (c.Flying != null && c.Flying.Contains(i)) return;
        var mine = GkPoseOf(c, g); var above = GkPoseOf(c, gp);
        float now = GkSim.ValueOf(view, i, mine, above);
        if (!float.IsFinite(now)) return;
        // (a held part riding on its joint: its joint let go of now, before the physics steps it where it is put, and
        // locked again there once the physics has read its angle: GkHolds)
        if (GkIsHeld(c, i) && GkLockable(c, i) && !GkAnchored(c, i)) { GkUnlockJoint(c, i); GkLockWait(c, i, 4); }
        bool round = p.Kind == 0 && RigRound(p.Min, p.Max);
        float want = to ?? now + by;
        want = round ? Wrap(want) : Math.Clamp(want, p.Min, p.Max);
        float d = round ? Wrap(want - now) : want - now;
        if (!float.IsFinite(d) || MathF.Abs(d) < 1e-6f) return;
        // (the turn about its axis as built, carried to where it lies now: the same for every part under it)
        var di = Matrix.Invert(view.RestM[i]) * mine;
        var j = p.Kind == 1 ? Matrix.CreateTranslation(p.Axis * (d * p.Sign)) : RigJointM(p.Pivot, p.Axis, d * p.Sign);
        var w = Matrix.Invert(di) * j * di;
        int n = view.Parts.Length;
        bool kin = c.Swim || !g.Data.Has<IsSimulated>();
        // on the physics: turned by speed along its own joint (its joint read off its blocks); what hangs from it follows
        if (!kin && GkTurnBySpeed(c, i, mine, above, mine * w, dt))
        {
            if (!_gkTurnLogged) { _gkTurnLogged = true; ModLog.Write($"rig editor (GK): a joint of '{c.Name}' turned by the angle bar or its velocity: on the physics its part is turned by speed along its own joint, what hangs from it following on theirs; held where it is, it and the held parts under it are set round its axis"); }
            return;
        }
        // off the physics (held where it is; Swim places them all): it and the parts under it off the physics with it,
        // reached through such parts, set round its axis. A part under it on the physics is carried by its joint, never set
        // (set too, they jammed); a joint not read off its blocks: all of them set, as before
        var under = new bool[n]; under[i] = true;
        for (int k = i + 1; k < n; k++)
        {
            int pk = view.Parts[k].Parent;
            var gk = c.Grids[k];
            under[k] = pk >= 0 && pk < k && under[pk] && (!kin || c.Swim || (gk != null && Live(gk) && !gk.Data.Has<IsSimulated>()));
        }
        for (int k = i; k < n; k++)
        {
            if (!under[k]) continue;
            var gk = c.Grids[k];
            if (gk == null || !Live(gk) || GkFrozen(c, k) || (c.Flying != null && c.Flying.Contains(k)) || (k != i && k == c.LeadPart)) continue;
            var at = RigRel(GkPoseOf(c, gk) * w) * c.Stage;
            if (!GkOk(in at)) return;
            if (c.PinnedAt != null && k < c.PinnedAt.Length && c.PinnedAt[k].HasValue) c.PinnedAt[k] = at;
            if (c.Swim && c.SwimAt != null && k < c.SwimAt.Length) c.SwimAt[k] = at;   // (Swim keeps each part where it was last placed)
            gk.Data.SetWorldTransform(in at);
        }
        if (c.Swim) GkSwimReadJoint(c, i);   // (Swim's own count of how far the joint is turned, so a drag trails on from here)
    }

    /// <summary>Part i, on the physics, given this tick the speed that brings it to wantM (the editor's space) along its own
    /// joint, on top of how what it hangs from moves (as a clip's drive does: GkDriveJoints). False: its joint wasn't read
    /// off its blocks.</summary>
    static bool GkTurnBySpeed(GkCopy c, int i, in Matrix mine, in Matrix above, in Matrix wantM, float dt)
    {
        var gj = c.Geo != null && i < c.Geo.Length ? c.Geo[i] : null;
        int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
        var gr = c.Grids[i];
        if (gj == null || dt <= 0f || par < 0 || par >= c.Grids.Length || c.Grids[par] == null || !Live(c.Grids[par]) || gr == null || !Live(gr)) return false;
        try
        {
            var inv = Matrix.Invert(above);
            float qNow = GkJointValue(gj, mine * inv), qWant = GkJointValue(gj, wantM * inv);
            float dq = gj.Piston ? qWant - qNow : Wrap(qWant - qNow);
            if (!float.IsFinite(dq)) return false;
            float rate = dq / dt;
            var (vp, wp, comP, okP) = GkMotionOf(c, par, dt);
            if (!okP) { vp = Vector3.Zero; wp = Vector3.Zero; }
            var wt = gr.Data.GetWorldTransform();
            var comC = wt.Position;
            if (gr.Data.TryGet<RigidBodyMassProperties>(out var mm)) comC += (Vector3D)Vector3.Transform(mm.CenterOfMass, wt.Orientation);
            if (!okP) comP = comC;
            var v = vp + Vector3.Cross(wp, (Vector3)(comC - comP)); var w = wp;
            var rot = c.Stage.Orientation;
            var axisW = Vector3.Transform(Vector3.Normalize(Vector3.TransformNormal(gj.Axis, above)), rot);
            float r = rate * gj.Sign;
            if (gj.Piston) v += axisW * r;
            else
            {
                var pivW = c.Stage.Position + (Vector3D)Vector3.Transform(Vector3.Transform(gj.At, above), rot);
                var spin = axisW * r;
                w += spin; v += Vector3.Cross(spin, (Vector3)(comC - pivW));
            }
            if (!float.IsFinite(v.X + v.Y + v.Z) || !float.IsFinite(w.X + w.Y + w.Z) || !gr.Data.TryGet<RigidBodyData>(out var rb)) return false;
            rb.LinearVelocity = v; rb.AngularVelocity = w;
            gr.Data.Set(rb);
            return true;
        }
        catch { return false; }
    }

    static bool GkOk(in WorldTransform w) =>
        double.IsFinite(w.Position.X) && double.IsFinite(w.Position.Y) && double.IsFinite(w.Position.Z)
        && float.IsFinite(w.Orientation.X) && float.IsFinite(w.Orientation.Y) && float.IsFinite(w.Orientation.Z) && float.IsFinite(w.Orientation.W);

    /// <summary>
    /// Where the clip is played, the whole mech free: it falls under the stage's gravity until it stands on the floor,
    /// keeps the speed it was let go with (thrown), and is rubbed to a stop along the floor. Held, or in the player's
    /// hand: it stays where it is put.
    /// </summary>
    static void GkPlayRoot(GkCopy c, float dt)
    {
        bool free = !GkIsHeld(c, 0) && !GkFrozen(c, 0);
        if (!free) { c.PlayVel = Vector3.Zero; return; }
        if (c.PlayDrag || dt <= 0f) return;
        var v = c.PlayVel * MathF.Exp(-0.12f * dt);
        v.Y -= 9.81f * c.G * dt;
        var to = c.PlayOffset + v * dt;
        if (GkFloorOn(c) && to.Y <= 0f)   // (an offset from where the clip has its torso, a mech's: its floor is the editor's ground)
        {
            to.Y = 0f;
            if (v.Y < 0f) v.Y = 0f;
            float keep = MathF.Exp(-6f * dt);
            v.X *= keep; v.Z *= keep;
            if (v.X * v.X + v.Z * v.Z < 0.01f) { v.X = 0f; v.Z = 0f; }
        }
        if (!float.IsFinite(to.X) || !float.IsFinite(to.Y) || !float.IsFinite(to.Z)) { c.PlayVel = Vector3.Zero; return; }
        c.PlayOffset = to; c.PlayVel = v;
    }

    /// <summary>The whole mech free while its clip plays: its torso sent where the clip has it, by the next physics step (what
    /// it meets, the floor or another part, stops it). Its other parts go on their joints (GkDriveJoints).</summary>
    static void GkPlayFree(GkCopy c, Matrix[] pose)
    {
        if (!ScriptMods.Has("GridRobotics.Ships"))
        {
            if (!c.DriveLogged) { c.DriveLogged = true; ModLog.Write("rig editor (GK): the clip can't move the copy's free torso (the ships' scripts, GridRobotics.Ships, aren't loaded): it lies where it is; its parts still go on their joints"); }
            return;
        }
        var now = new HashSet<Entity>();
        // its torso, the whole mech free: sent where the clip has it, where the clip is played (it stands and plays as it
        // does in the world, a thing of the physics still: what it meets stops it)
        if (!GkIsHeld(c, 0) && !GkFrozen(c, 0) && c.Grids[0] != null && Live(c.Grids[0]) && c.Grids[0].Data.Has<IsSimulated>())
        {
            var want0 = RigRel(pose[0] * Matrix.CreateTranslation(c.PlayOffset)) * c.Stage;
            if (GkOk(in want0))
            {
                try { GkPlace(c.Grids[0], in want0); now.Add(c.Grids[0]); } catch { }
                if (!c.RootLogged) { c.RootLogged = true; ModLog.Write($"rig editor (GK): the whole of '{c.Name}''s copy is free while its clip plays: its torso is sent where the clip has it too, on the physics (it stands and plays; where it plays falls to the floor, and flies when thrown)"); }
            }
        }
        // (its other free parts: moved on their own joints, GkDriveJoints. Each was sent here, by speed, to where the
        // editor's picture had it on its parent; where that and the real joint differed they pulled against each other, and
        // the crane's pistons came apart)
        if (c.Placed != null) foreach (var g in c.Placed) if (!now.Contains(g)) try { GkUnplace(g); } catch { }
        c.Placed = now;
    }

    /// <summary>Every grid of the copy sent to a place is let go of (the clip stopped, the copy reset or removed).</summary>
    static void GkUnplaceAll(GkCopy c)
    {
        if (c?.Placed == null) return;
        if (ScriptMods.Has("GridRobotics.Ships")) foreach (var g in c.Placed) try { GkUnplace(g); } catch { }
        c.Placed = null;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void GkPlace(Entity g, in WorldTransform w)
    {
        var placed = GridRobotics.Ships.ShipMotion.Placed;
        if (!placed.TryGetValue(g, out var p)) placed[g] = p = new GridRobotics.Ships.ShipMotion.Place();
        p.Pos = w.Position; p.Rot = w.Orientation; p.Dt = 1f / 60f;
        p.MaxLinear = 40f; p.MaxAngular = 12f; p.MaxAccel = 250f; p.MaxSpinAccel = 250f;
        p.At = GridRobotics.Ships.ShipMotion.Now;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void GkUnplace(Entity g) { if (g != null) GridRobotics.Ships.ShipMotion.Placed.TryRemove(g, out _); }

    /// <summary>A held part taken hold of while a clip plays: the place the clip is played follows the mouse (by as far as
    /// it has moved since it was taken hold of, no faster than the part's drag speed), never under the floor.</summary>
    static void GkPlayDrag(GkCopy c)
    {
        var want = c.PlayOffsetFrom + (c.DragTarget - c.PlayDragFrom);
        if (GkFloorOn(c) && want.Y < 0f) want = new Vector3(want.X, 0f, want.Z);   // (an offset, as GkPlayRoot's)
        var step = (want - c.PlayOffset) * 0.35f;
        float most = MathF.Min(0.5f, Math.Clamp(c.DragMax, 0.01f, 40f) / 60f);
        if (step.Length() > most) step = Vector3.Normalize(step) * most;
        c.PlayOffset += step;
        c.PlayVel += (step * 60f - c.PlayVel) * 0.35f;   // (how fast it is moved: let go free, it keeps that)
    }

    /// <summary>A grid of the copy where it lies, in the editor's space.</summary>
    static Matrix GkPoseOf(GkCopy c, Entity g)
    {
        var r = WorldTransform.GetRelativeTransform(g.Data.GetWorldTransform(), c.Stage);
        return Matrix.CreateFromQuaternion(r.Orientation) * Matrix.CreateTranslation((Vector3)r.Position);
    }
}
