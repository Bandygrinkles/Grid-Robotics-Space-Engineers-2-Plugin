using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Forward dynamic kinematics. With it on (Rig.Fdk), an arm with a gun or tool that the player's "aim" clip poses isn't
/// aimed at its shoulder with the rest of it held as built: its hand aims it. The hand is the joint nearest the gun, or
/// the part of the arm the player made a leading point (Rig.Hands, the editor's Limb Menu); it turns from however the clip
/// poses the arm so the barrel points where the body aims. The arm's joints above it (those in the hand's group, if it is
/// in one) then follow: each turns a share of the hand's turn about its own axis, a beat behind and the further up the
/// slower, inside its joint's range, so the hand never has the whole turn to itself. The torso follows where the arms
/// point (GridNpc.cs, its twist), and a body left to itself leads into its turning with its torso, its legs stepping round
/// after. Off, or with no "aim" clip on the arm, or flying: the arm aims as it always did.
/// </summary>
public static partial class GridNpc
{
    static bool _fdkErrLogged;

    /// <summary>Is forward dynamic kinematics on for this body now (not while the rig editor holds it)?</summary>
    static bool RigFdkOn(Body b) => !b.RigHold && RigNows.TryGetValue(b.RestM, out var rn) && rn.Rig != null && (rn.Rig.Fdk || (rn.Rig.Ddk != null && rn.Rig.Ddk.Count > 0)) && !rn.All;

    /// <summary>Is DDK on for this arm: on the whole body (the old switch), or on its limb (one of the arm's parts, or
    /// of the parts it hangs from in the same limb, is in Rig.Ddk)?</summary>
    static bool RigDdkOn(Body b, RigNow rn, GunArm arm)
    {
        var rig = rn.Rig;
        if (rig == null) return false;
        if (rig.Fdk) return true;
        if (rig.Ddk == null || rig.Ddk.Count == 0 || rn.Keys == null) return false;
        foreach (var key in rig.Ddk)
        {
            int k = Array.IndexOf(rn.Keys, key);
            if (k < 0) continue;
            if (k == arm.Shoulder || arm.Chain.Contains(k)) return true;
            for (int up = b.Parts[arm.Shoulder].Parent, guard = 0; up > 0 && guard < 16; up = b.Parts[up].Parent, guard++) if (up == k) return true;
        }
        return false;
    }

    /// <summary>Where its aiming arms point now, about its vertical (+ to the left, its NPC's frame); null: none aims.</summary>
    static float? RigArmsYaw(Body b)
    {
        float x = 0f, z = 0f; int n = 0;
        var arms = b.GunArms.Count > 0 ? b.GunArms : b.ToolArms;
        foreach (var arm in arms)
        {
            if (arm.LimpW >= 0.5f || arm.Shoulder < 0 || arm.Shoulder >= b.Detached.Length || b.Detached[arm.Shoulder]) continue;
            var a = arm.Aim;
            float h = a.X * a.X + a.Z * a.Z;
            if (h < 0.09f) continue;   // (pointing nearly straight up or down: no way round to speak of)
            float inv = 1f / MathF.Sqrt(h);
            x += a.X * inv; z += a.Z * inv; n++;
        }
        return n > 0 && x * x + z * z > 1e-4f ? MathF.Atan2(-x, -z) : null;
    }

    /// <summary>Does an arm of it lead its torso now: aimed by its hand (DDK on that arm, an "aim" clip posing it)? An
    /// arm aimed the plain way (at its shoulder) follows the torso, never leads it.</summary>
    static bool RigArmsLead(Body b)
    {
        if (b.RigHold || b.Flying || b.JointBlend > 0f) return false;
        if (!RigNows.TryGetValue(b.RestM, out var rn) || rn.Rig == null || rn.All || rn.AimW == null) return false;
        var arms = b.GunArms.Count > 0 ? b.GunArms : b.ToolArms;
        int n = rn.AimW.Length;
        foreach (var arm in arms)
        {
            if (arm.LimpW >= 0.5f || arm.Shoulder < 0 || arm.Shoulder >= b.Detached.Length || b.Detached[arm.Shoulder] || !RigDdkOn(b, rn, arm)) continue;
            if (arm.Shoulder < n && rn.AimW[arm.Shoulder] > 0f) return true;
            foreach (int k in arm.Chain) if (k >= 0 && k < n && rn.AimW[k] > 0f) return true;
        }
        return false;
    }

    /// <summary>An arm's hand: the part on the way from its gun up to its shoulder that the player made a leading point
    /// (the one nearest the gun), else the joint nearest the gun. -1: none.</summary>
    static int RigLeadOf(Body b, RigNow rn, GunArm arm)
    {
        int end = arm.BarrelPart;
        if (end <= 0 || end >= b.Parts.Length || rn.Keys == null) return -1;
        var hands = rn.Rig?.Hands;
        int nearest = -1;
        for (int k = end, guard = 0; k > 0 && guard < 64; k = b.Parts[k].Parent, guard++)
        {
            var p = b.Parts[k];
            if (RigPosable(p) && !p.Slides && !b.Detached[k])
            {
                if (nearest < 0) nearest = k;
                if (hands != null && hands.Count > 0 && hands.Contains(rn.Keys[k])) return k;
            }
            if (k == arm.Shoulder) break;
        }
        return nearest;
    }

    /// <summary>How an arm is aimed by its hand this tick; null: it aims as it always did (FDK off, no "aim" clip on
    /// it, in flight, held by the editor).</summary>
    static ArmAim RigFdkAim(Body b, GunArm arm)
    {
        try
        {
            if (b.RigHold || b.Flying || b.JointBlend > 0f) return null;
            if (!RigNows.TryGetValue(b.RestM, out var rn) || rn.Rig == null || rn.All || rn.AimW == null || !RigDdkOn(b, rn, arm)) return null;
            int n = rn.AimW.Length;
            bool posed = arm.Shoulder >= 0 && arm.Shoulder < n && rn.AimW[arm.Shoulder] > 0f;
            if (!posed) foreach (int k in arm.Chain) if (k >= 0 && k < n && rn.AimW[k] > 0f) { posed = true; break; }
            if (!posed) return null;
            int lead = RigLeadOf(b, rn, arm);
            if (lead <= 0 || b.Parts[lead].Pivot == null) return null;
            if (arm.FdkChain == null || arm.FdkLead != lead)
            {
                arm.FdkLead = lead;
                arm.FdkChain = new HashSet<int>(arm.Chain) { arm.Shoulder };
                arm.FdkChain.Remove(lead);
                arm.FdkLogged = false;
            }
            if (!arm.FdkLogged)
            {
                arm.FdkLogged = true;
                bool made = rn.Rig.Hands != null && rn.Rig.Hands.Contains(rn.Keys[lead]);
                ModLog.Write($"grid npcs: a '{b.Design.Name}''s {arm.Name} is aimed by its hand ({rn.Keys[lead]}: {(made ? "the leading point the player made" : "the joint nearest its gun")}), the arm above following it (DDK, designated dynamic kinematics, is on for this limb)");
            }
            // (a shoulder above the hand that the clip leaves alone hangs down beside the body, as a free arm's: not held out as built)
            bool hangs = lead != arm.Shoulder && !(arm.Shoulder >= 0 && arm.Shoulder < n && rn.AimW[arm.Shoulder] > 0f);
            return new ArmAim { Part = lead, Chain = arm.FdkChain, Barrel0 = arm.Barrel0, Dir = arm.Aim, Ready = Matrix.Identity, Fdk = true, BarrelPart = arm.BarrelPart, Of = arm, Hang = hangs ? arm.Shoulder : -1 };
        }
        catch (Exception e)
        {
            if (!_fdkErrLogged) { _fdkErrLogged = true; ModLog.Error("grid npc: an arm aimed by its hand", e); }
            return null;
        }
    }

    /// <summary>
    /// PoseM, the joint that points an arm, with the player's "aim" clip on that arm: the clip poses the whole arm, the
    /// pointing joint too; the joint then turns on from there by just what brings the barrel onto the aim. ready: the
    /// joint's turn the aiming starts from (the clip's, if it has the joint); barrel: the barrel as the clip turns the
    /// parts between the joint and the gun; exact: how far onto the aim it is brought (RigNow.AimExact). An arm the clip
    /// has no part of is left as it was.
    /// </summary>
    static void RigAimBase(RigNow rn, IList<PartRec> parts, ArmAim aim, int joint, ref Matrix ready, ref Vector3 barrel, ref float exact)
    {
        if (rn.All || rn.AimW == null || aim.BarrelPart < 0 || aim.BarrelPart >= parts.Count) return;
        int n = rn.AimW.Length;
        bool own = joint < n && rn.AimW[joint] > 0f && !parts[joint].Slides && RigPosable(parts[joint]);
        bool any = own || (aim.Hang >= 0 && aim.Hang < n && rn.AimW[aim.Hang] > 0f);
        if (!any && aim.Chain != null) foreach (int k in aim.Chain) if (k >= 0 && k < n && rn.AimW[k] > 0f) { any = true; break; }
        if (!any && !aim.Fdk) return;
        for (int k = aim.BarrelPart, guard = 0; k > joint && guard < 64; k = parts[k].Parent, guard++)
            barrel = Vector3.TransformNormal(barrel, RigOwn(rn, k, parts[k], Matrix.Identity, true));
        if (own)
        {
            var p = parts[joint];
            ready = Matrix.CreateFromAxisAngle(Vector3.Normalize(Vec(p.JointAxis ?? p.Axis)), rn.AimA[joint]);
            float r = rn.AimR[joint].Length();
            if (r > 1e-5f) ready *= Matrix.CreateFromAxisAngle(rn.AimR[joint] / r, r);
        }
        if (any) exact = rn.AimExact;
    }

    /// <summary>
    /// The "aim" state taken as a clip: each key's pose, the arms brought up from how they hang at rest onto their aim
    /// straight ahead. Aimed, an arm is on its own joints: each turned about its own axis, inside its range, from the
    /// shoulder out, until the barrel points ahead, and clear of the torso (aimed a little further out to its own side
    /// until it is). An arm whose joints can't bring its barrel round is aimed as the mod aims it in the world (turned at
    /// its shoulder like a turret), turned out of the torso the same way.
    /// </summary>
    static Matrix[][] RigAimPoses(Body b, int keys, AnimFrame anim)
    {
        int n = b.Parts.Length;
        var free = PoseM(b.Parts, b.RestM, b.Sign, 0, 0, 0, 0, null, 0, anim, null, 0, b.WaistAt, b.Boundary, null);
        var arms = new List<GunArm>();
        foreach (var a in b.GunArms.Concat(b.ToolArms)) if (a.Shoulder > 0 && a.Shoulder < n && !b.Detached[a.Shoulder] && a.Barrel0.LengthSquared() > 1e-6f) arms.Add(a);
        if (arms.Count == 0) return null;
        if (b.RigMin == null || b.RigMin.Length != n) RigLimits(b);
        var delta = new Matrix[n]; var own = new Matrix[n];
        for (int i = 0; i < n; i++)
        {
            delta[i] = Matrix.Invert(b.RestM[i]) * free[i];
            int up = b.Parts[i].Parent;
            own[i] = up < 0 || up >= i ? delta[i] : delta[i] * Matrix.Invert(delta[up]);
        }
        var axis = new Vector3[n]; var pivot = new Vector3[n]; var turns = new bool[n]; var ang = new float[n];
        var solved = new List<GunArm>(); var turret = new List<GunArm>();
        foreach (var arm in arms)
        {
            int end = arm.BarrelPart >= 0 && arm.BarrelPart < n ? arm.BarrelPart : -1;
            var js = new List<int>();
            for (int k = end, guard = 0; k > 0 && guard < 64; k = b.Parts[k].Parent, guard++)
            {
                var p = b.Parts[k];
                if (RigPosable(p) && !p.Slides && !b.Detached[k]) js.Add(k);
                if (k == arm.Shoulder) break;
            }
            js.Reverse();   // (from the shoulder out)
            if (end < 0 || js.Count == 0) { turret.Add(arm); continue; }
            foreach (int k in js) { turns[k] = true; axis[k] = Vector3.Normalize(Vec(b.Parts[k].JointAxis ?? b.Parts[k].Axis)); pivot[k] = Vec(b.Parts[k].Pivot); ang[k] = 0f; }
            float side = b.Parts[arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
            var outward = Vector3.Normalize(new Vector3(side, -0.2f, -0.2f));
            float[] goal = null;
            for (int tries = 0; tries < 7 && goal == null; tries++)
            {
                var to = tries == 0 ? Vector3.Forward : TurnToward(Vector3.Forward, outward, 1f, 0.2f * tries);
                var t = (float[])ang.Clone();
                foreach (int k in js) t[k] = 0f;
                float off = float.MaxValue;
                for (int it = 0; it < 10; it++)
                {
                    foreach (int k in js)
                    {
                        var d = JointDeltas(b, own, turns, t, axis, pivot);
                        var ax = Vector3.Normalize(Vector3.TransformNormal(axis[k], d[b.Parts[k].Parent]));
                        var bar = Vector3.TransformNormal(arm.Barrel0, d[end]);
                        var bp = bar - ax * Vector3.Dot(bar, ax);
                        var tp = to - ax * Vector3.Dot(to, ax);
                        if (bp.LengthSquared() < 1e-4f || tp.LengthSquared() < 1e-4f) continue;
                        t[k] = Wrap(t[k] + MathF.Atan2(Vector3.Dot(ax, Vector3.Cross(bp, tp)), Vector3.Dot(bp, tp)));
                        if (b.RigMax[k] >= b.RigMin[k]) t[k] = Math.Clamp(t[k], b.RigMin[k], b.RigMax[k]);
                    }
                    var dn = JointDeltas(b, own, turns, t, axis, pivot);
                    var now = Vector3.Normalize(Vector3.TransformNormal(arm.Barrel0, dn[end]));
                    off = MathF.Acos(Math.Clamp(Vector3.Dot(now, to), -1f, 1f));
                    if (off < 0.01f) break;
                }
                if (off > 0.14f) continue;   // (its joints don't bring it round to there: 8 degrees off or more)
                var dj = JointDeltas(b, own, turns, t, axis, pivot);
                var test = new Matrix[n];
                for (int i = 0; i < n; i++) test[i] = b.RestM[i] * dj[i];
                if (arm.Pts != null && b.TorsoBoxes != null && ArmInTorso(b, arm, test, Matrix.Invert(test[0]))) continue;
                goal = t;
            }
            if (goal == null) { foreach (int k in js) { turns[k] = false; ang[k] = 0f; } turret.Add(arm); continue; }
            foreach (int k in js) ang[k] = goal[k];
            solved.Add(arm);
        }
        var aimed = new Matrix[n];
        {
            var dj = JointDeltas(b, own, turns, ang, axis, pivot);
            for (int i = 0; i < n; i++) aimed[i] = b.RestM[i] * dj[i];
        }
        if (turret.Count > 0)
        {
            // (as the mod aims them in the world: turned at the shoulder like a turret, and back out of the torso)
            var aims = AimsAhead(b).Where(a => turret.Contains(a.Of)).ToList();
            var pm = PoseM(b.Parts, b.RestM, b.Sign, 0, 0, 0, 0, aims, 0, anim, null, 0, b.WaistAt, b.Boundary, null);
            foreach (var arm in turret)
            {
                var aim = aims.FirstOrDefault(a => ReferenceEquals(a.Of, arm));
                if (aim == null || arm.Pts == null || b.TorsoBoxes == null) continue;
                float side = b.Parts[arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
                var outward = Vector3.Normalize(new Vector3(side, -0.2f, -0.2f));
                for (int k = 0; k < 6 && ArmInTorso(b, arm, pm, Matrix.Invert(pm[0])); k++)
                {
                    aim.Dir = TurnToward(aim.Dir, outward, 1f, 0.15f);
                    pm = PoseM(b.Parts, b.RestM, b.Sign, 0, 0, 0, 0, aims, 0, anim, null, 0, b.WaistAt, b.Boundary, null);
                }
            }
            foreach (var arm in turret)
                for (int i = 0; i < n; i++) if (i == arm.Shoulder || arm.Chain.Contains(i)) aimed[i] = pm[i];
        }
        var inArm = new bool[n];
        foreach (var arm in arms) { inArm[arm.Shoulder] = true; foreach (int k in arm.Chain) if (k >= 0 && k < n) inArm[k] = true; }
        var poses = new Matrix[keys][];
        for (int k = 0; k < keys; k++)
        {
            float u = keys > 1 ? (float)k / (keys - 1) : 1f, w = u * u * (3f - 2f * u);
            var pm = (Matrix[])free.Clone();
            for (int i = 0; i < n; i++) if (inArm[i]) pm[i] = w >= 0.999f ? aimed[i] : w <= 0.001f ? free[i] : BlendPose(free[i], aimed[i], w);
            poses[k] = pm;
        }
        ModLog.Write($"grid npcs: a '{b.Design.Name}''s 'aim' is taken as its arms coming up onto their aim: {solved.Count} arm(s) aimed on their own joints (clear of its torso){(turret.Count > 0 ? $", {turret.Count} turned at the shoulder as the mod aims them (their joints don't bring the barrel round)" : "")}");
        return poses;
    }

    /// <summary>Is its "aim" clip through bringing its arms up (their barrels wholly on their aim)?</summary>
    static bool RigAimSettled(Body b) => !RigNows.TryGetValue(b.RestM, out var rn) || rn.AimW == null || rn.AimExact >= 0.999f;

    /// <summary>
    /// PoseM, the body's own part, with a C.O.M (RigNow.Com) that isn't the body: what the rig turns the joints between
    /// the body and that part, undone (the joints' own turns as the rig has them: the dynamic animation's aren't the
    /// rig's to undo). The body takes that first, so the C.O.M keeps its place and everything else moves round it: with
    /// the hips the C.O.M, a clip turning the waist turns the torso over still legs, not the legs under a still torso.
    /// </summary>
    static Matrix RigComBack(RigNow rn, IList<PartRec> parts)
    {
        var way = Matrix.Identity;
        for (int k = rn.Com, guard = 0; k > 0 && k < parts.Count && guard < 64; k = parts[k].Parent, guard++)
            way *= RigOwn(rn, k, parts[k], Matrix.Identity, false);
        return Matrix.Invert(way);
    }

    static readonly HashSet<string> _armJointsLogged = new();

    /// <summary>
    /// Which of each arm's joints its free swing takes as the shoulder (the arm hangs and swings from it) and which as the
    /// elbow (it bends): PartRec.ArmJoint. The shoulder is the arm's first bending joint. The elbow was always the second.
    /// Now, with three bending joints or more: the one whose block is named an elbow; else, where the names say which are
    /// shoulders, wrists or hands, the first that is none of those; else the one nearest the middle of the arm's length.
    /// Twists and pistons are never either.
    /// </summary>
    static void ArmJoints(IList<PartRec> parts)
    {
        int n = parts.Count;
        for (int i = 0; i < n; i++) parts[i].ArmJoint = 0;
        int Below(int k)
        {
            int deep = 0;
            for (int c = k + 1; c < n; c++) if (parts[c].Parent == k && parts[c].Limb == "arm") deep = Math.Max(deep, 1 + Below(c));
            return deep;
        }
        bool Says(int k, params string[] words)
        {
            string name = (parts[k].Joint ?? "").ToLowerInvariant();
            foreach (var w in words) if (name.Contains(w)) return true;
            return false;
        }
        for (int top = 0; top < n; top++)
        {
            var t = parts[top];
            if (t.Limb != "arm") continue;
            if (t.Parent >= 0 && parts[t.Parent].Limb == "arm" && parts[t.Parent].Side == t.Side) continue;   // (not its arm's first part)
            // the way down the arm: at each part, the one hanging from it with the most arm below it
            var way = new List<int>();
            for (int k = top, guard = 0; k >= 0 && guard < 64; guard++)
            {
                way.Add(k);
                int next = -1, deep = -1;
                for (int c = k + 1; c < n; c++)
                    if (parts[c].Parent == k && parts[c].Limb == "arm" && parts[c].Side == t.Side) { int d = Below(c); if (d > deep) { deep = d; next = c; } }
                k = next;
            }
            var bends = way.Where(k => parts[k].Depth > 0 && parts[k].Pivot != null).ToList();
            if (bends.Count == 0) continue;
            int sh = bends[0], el = bends.Count > 1 ? bends[1] : -1;
            string how = null;
            if (bends.Count > 2)
            {
                int named = bends.Skip(1).FirstOrDefault(k => Says(k, "elbow"), -1);
                if (named >= 0) { el = named; how = "its block is named an elbow"; }
                else
                {
                    var open = bends.Skip(1).Where(k => !Says(k, "shoulder", "wrist", "hand")).ToList();
                    if (open.Count > 0 && bends.Any(k => Says(k, "shoulder", "wrist", "hand"))) { el = open[0]; how = "the first joint below its shoulder that isn't named a shoulder, wrist or hand"; }
                    else if (open.Count > 0)
                    {
                        var from = Vec(parts[sh].Pivot);
                        float len = 0f;
                        foreach (int k in way) if (parts[k].Pivot != null) len = MathF.Max(len, (Vec(parts[k].Pivot) - from).Length());
                        try
                        {
                            var last = parts[way[^1]];
                            var (c, h) = BoundOf(PartBoxes(last));
                            len = MathF.Max(len, (Vector3.Transform(c, Rest(last)) - from).Length() + h.Length() * 0.5f);
                        }
                        catch { }
                        float best = float.MaxValue;
                        foreach (int k in open)
                        {
                            float off = MathF.Abs((Vec(parts[k].Pivot) - from).Length() - len * 0.5f);
                            if (off < best) { best = off; el = k; }
                        }
                        how = "the joint nearest the middle of the arm";
                    }
                }
            }
            parts[sh].ArmJoint = 1;
            if (el >= 0) parts[el].ArmJoint = 2;
            if (how != null && el >= 0 && el != bends[1] && _armJointsLogged.Add($"{parts[0].Grid}|{t.Side}"))
                ModLog.Write($"grid npcs: '{parts[0].Grid}': its {t.Side} arm has {bends.Count} bending joints: it swings from its first ({Role(parts[sh])}) and bends at {Role(parts[el])} ({how}), not at its second ({Role(parts[bends[1]])})");
        }
    }

    /// <summary>A turn as a vector: along its axis, as long as its angle.</summary>
    static Vector3 RigRotVec(Matrix m)
    {
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        float sin = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z), ang = 2f * MathF.Atan2(sin, q.W);
        return sin > 1e-6f ? new Vector3(q.X, q.Y, q.Z) * (ang / sin) : Vector3.Zero;
    }

    /// <summary>
    /// Each tick, on the pose just made: how far each arm's hand is turned from where the "aim" clip has it, and the
    /// joints above it taking up their share of that about their own axes (RigNow.FdkA, played by RigOwn the next tick: so
    /// the hand leads and the arm comes after). The nearest joint takes most and is quickest, the ones further up less
    /// and slower; a bigger body's follow slower. An arm that no longer aims lets its share go again.
    /// </summary>
    static void RigFdkStep(Body b, Matrix[] pm, List<ArmAim> aims, double dt)
    {
        if (!RigNows.TryGetValue(b.RestM, out var rn) || rn.A == null) return;
        int n = b.Parts.Length;
        bool any = false;
        if (aims != null) foreach (var a in aims) if (a.Fdk) { any = true; break; }
        if (!any && rn.FdkA == null) return;
        if (pm == null || pm.Length != n) return;
        if (rn.FdkA == null || rn.FdkA.Length != n) rn.FdkA = new float[n];
        float size = Math.Max(1f, b.Design.Height / 1.8f);
        float rate = Math.Clamp(7f / MathF.Sqrt(size), 2.5f, 7f);   // (1/s: a 9 m body's nearest joint catches up in about a third of a second)
        float fdt = (float)dt;
        bool[] follows = null;
        if (any)
        {
            follows = new bool[n];
            var groups = rn.Rig?.Groups;
            foreach (var aim in aims)
            {
                if (!aim.Fdk || aim.Of == null) continue;
                int lead = aim.Part;
                if (lead <= 0 || lead >= n) continue;
                var lp = b.Parts[lead];
                if (lp.Parent < 0 || lp.Parent >= lead || lp.Pivot == null) continue;
                var above = Matrix.Invert(b.RestM[lp.Parent]) * pm[lp.Parent];
                var own = Matrix.Invert(b.RestM[lead]) * pm[lead] * Matrix.Invert(above);
                // (from where its clip has the hand, if it has it)
                if (rn.AimW != null && lead < rn.AimW.Length && rn.AimW[lead] > 0f)
                    own = Matrix.Invert(RigJointM(Vec(lp.Pivot), Vector3.Normalize(Vec(lp.JointAxis ?? lp.Axis)), rn.AimA[lead], rn.AimR[lead])) * own;
                var turned = Vector3.TransformNormal(RigRotVec(own), above);   // (the body's frame)
                int group = groups != null && groups.TryGetValue(rn.Keys[lead], out int g) ? g : 0;
                int depth = 0;
                for (int k = lp.Parent, guard = 0; k > 0 && guard < 64; k = b.Parts[k].Parent, guard++)
                {
                    if (k != aim.Of.Shoulder && !aim.Of.Chain.Contains(k)) break;
                    var p = b.Parts[k];
                    bool grouped = group == 0 || (groups.TryGetValue(rn.Keys[k], out int gk) && gk == group);   // (a hand in a group: only that group follows it)
                    if (grouped && RigPosable(p) && !p.Slides && !b.Detached[k])
                    {
                        depth++;
                        var axis = Vector3.TransformNormal(Vector3.Normalize(Vec(p.JointAxis ?? p.Axis)), Matrix.Invert(b.RestM[k]) * pm[k]);
                        if (axis.LengthSquared() > 1e-8f)
                        {
                            float about = Vector3.Dot(turned, Vector3.Normalize(axis));
                            float share = depth == 1 ? 0.6f : depth == 2 ? 0.45f : 0.35f;
                            float to = share * (about + rn.FdkA[k]);
                            bool clip = rn.AimW != null && k < rn.AimW.Length && rn.AimW[k] > 0f;
                            float at = clip ? rn.AimA[k] : 0f;
                            if (!(clip && rn.AimFree) && b.RigMin != null && k < b.RigMin.Length && b.RigMax[k] >= b.RigMin[k])
                                to = Math.Clamp(to, b.RigMin[k] - at, b.RigMax[k] - at);   // (inside its joint's own range)
                            to = Math.Clamp(to, -1.2f, 1.2f);
                            rn.FdkA[k] += (to - rn.FdkA[k]) * MathF.Min(1f, fdt * rate / (1f + 0.5f * (depth - 1)));
                            follows[k] = true;
                        }
                    }
                    if (k == aim.Of.Shoulder) break;
                }
            }
        }
        bool left = false;
        for (int k = 0; k < n; k++)
        {
            if (follows != null && follows[k]) { left = true; continue; }
            if (rn.FdkA[k] == 0f) continue;
            rn.FdkA[k] *= MathF.Max(0f, 1f - fdt * rate);
            if (MathF.Abs(rn.FdkA[k]) < 1e-4f) rn.FdkA[k] = 0f; else left = true;
        }
        if (!left) rn.FdkA = null;
    }
}
