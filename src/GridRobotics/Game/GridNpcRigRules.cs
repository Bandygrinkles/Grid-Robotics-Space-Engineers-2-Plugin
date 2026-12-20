using System;
using System.Collections.Generic;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Which clip a state plays.
///
/// A state has its own clip (Rig.States, as before) and may have further ones (Rig.Rules), each under conditions: how
/// much damage the body has taken (its blocks' health against what it had when it stood up; a part lost counts), how
/// fast it moves, how fast one of its joints turns. Each tick the first further clip whose conditions all hold plays in
/// the own clip's place; none: the own clip, or the mod's dynamic animation. Each has its speed (1: as made): a clip
/// played in time runs that much faster; a walking state's clip, which keeps step with the stride, goes that many times
/// through for each stride.
/// </summary>
public static partial class GridNpc
{
    static bool _ruleErrLogged;

    sealed partial class Body
    {
        public float RigDamage; public long RigDamageAt;            // the damage it has taken (%), looked at twice a second
        public float[] RigJointSpeed; public Quaternion[] RigJointWas;   // how fast each part's joint turns (deg/s, smoothed); its turn the tick before
    }

    static float RigRate(float v) => v > 0f ? Math.Clamp(v, 0.1f, 4f) : 1f;

    static RigClip RigClipFor(Body b, Rig rig, string state, out string name, out float rate)
    {
        name = ""; rate = 1f;
        if (rig == null) return null;
        foreach (var s in state == "run" ? new[] { "run", "walk" } : state == "parked" ? new[] { "parked", "idle" } : RigIsFlySub(state) ? new[] { state, "fly" } : new[] { state })
        {
            if (rig.Rules != null && rig.Rules.TryGetValue(s, out var rules) && rules != null)
                foreach (var r in rules)
                {
                    if (r == null || string.IsNullOrEmpty(r.Clip) || !rig.Clips.TryGetValue(r.Clip, out var rc) || rc.T.Count == 0) continue;
                    if (!RigRuleHolds(b, r)) continue;
                    name = r.Clip; rate = RigRate(r.Speed);
                    return rc;
                }
            if (rig.States.TryGetValue(s, out var n) && !string.IsNullOrEmpty(n) && rig.Clips.TryGetValue(n, out var c) && c.T.Count > 0)
            {
                name = n; rate = rig.Rates != null && rig.Rates.TryGetValue(s, out float v) ? RigRate(v) : 1f;
                return c;
            }
        }
        return null;
    }

    static bool RigRuleHolds(Body b, RigRule r)
    {
        try
        {
            if (r.Damage > 0f && RigDamageOf(b) < r.Damage) return false;
            float speed = (float)b.Speed;
            if (r.SpeedMin > 0f && speed < r.SpeedMin) return false;
            if (r.SpeedMax > 0f && speed > r.SpeedMax) return false;
            if (r.JointSpeed > 0f && !string.IsNullOrEmpty(r.Joint) && RigJointSpeedOf(b, r.Joint) < r.JointSpeed) return false;
            return true;
        }
        catch (Exception e)
        {
            if (!_ruleErrLogged) { _ruleErrLogged = true; ModLog.Error("grid npc: a state's clip's conditions", e); }
            return false;
        }
    }

    /// <summary>How much damage a body has taken (%): its attached blocks' health against what it stood up with.</summary>
    static float RigDamageOf(Body b)
    {
        long tick = Environment.TickCount64;
        if (tick - b.RigDamageAt < 500) return b.RigDamage;
        b.RigDamageAt = tick;
        b.RigDamage = b.InitialHealth > 1f ? Math.Clamp(100f * (1f - BodyHealth(b) / b.InitialHealth), 0f, 100f) : 0f;
        return b.RigDamage;
    }

    static float RigJointSpeedOf(Body b, string key)
    {
        if (b.RigJointSpeed == null || !RigNows.TryGetValue(b.RestM, out var rn) || rn.Keys == null) return 0f;
        int i = Array.IndexOf(rn.Keys, key);
        return i >= 0 && i < b.RigJointSpeed.Length ? b.RigJointSpeed[i] : 0f;
    }

    static bool RigWantsJoints(Rig rig)
    {
        if (rig?.Rules == null || rig.Rules.Count == 0) return false;
        foreach (var list in rig.Rules.Values)
            if (list != null) foreach (var r in list) if (r != null && r.JointSpeed > 0f && !string.IsNullOrEmpty(r.Joint)) return true;
        return false;
    }

    /// <summary>Each tick, on the pose just made: how fast each part turns on its joint (only for a body one of whose
    /// states' clips waits on a joint's speed).</summary>
    static void RigJointStep(Body b, Matrix[] pm, double dt)
    {
        if (!RigNows.TryGetValue(b.RestM, out var rn) || !RigWantsJoints(rn.Rig)) { b.RigJointSpeed = null; b.RigJointWas = null; return; }
        int n = b.Parts.Length;
        if (pm == null || pm.Length != n || dt < 1e-4) return;
        bool fresh = b.RigJointSpeed == null || b.RigJointSpeed.Length != n;
        if (fresh) { b.RigJointSpeed = new float[n]; b.RigJointWas = new Quaternion[n]; }
        for (int i = 0; i < n; i++)
        {
            int up = b.Parts[i].Parent;
            if (up < 0 || up >= i) continue;
            var own = Matrix.Invert(b.RestM[i]) * pm[i] * Matrix.Invert(Matrix.Invert(b.RestM[up]) * pm[up]);
            var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(own));
            if (!fresh)
            {
                float dot = MathF.Abs(q.X * b.RigJointWas[i].X + q.Y * b.RigJointWas[i].Y + q.Z * b.RigJointWas[i].Z + q.W * b.RigJointWas[i].W);
                float degs = 2f * MathF.Acos(Math.Clamp(dot, 0f, 1f)) * 180f / MathF.PI / (float)dt;
                if (degs > 2000f) degs = 0f;   // (set at once: a jump, not a turn)
                b.RigJointSpeed[i] += (degs - b.RigJointSpeed[i]) * MathF.Min(1f, (float)dt * 8f);
            }
            b.RigJointWas[i] = q;
        }
    }
}
