using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Whole cycles of the NPC's gait only. A cycle ran from one forward crossing of the left thigh to the next; a wobble
/// near the crossing counted twice, and half a cycle (one step: 0.42 s where a run's is 0.85) was learned and played as
/// the whole loop, and taken into clips the same way. Now the thigh must swing well back before the next crossing
/// counts, both legs must be back where the cycle began, its pace steady, and it like the cycle before it (or like the
/// one it has); what little is left between its end and its beginning is spread over the cycle, so it loops without a
/// jump.
/// </summary>
public static partial class GridNpc
{
    const float GaitArmSwing = 0.08f, StrafeArmSwing = 0.03f, GaitCloseMax = 0.35f;

    sealed partial class Body
    {
        public bool GaitArmed, StrafeArmed;                          // the thigh swung well back (out) since the cycle began
        public double GaitRecSpeed, StrafeRecSpeed;                  // its speed as the cycle began
        public readonly double[] GaitLastPeriod = new double[3], StrafeLastPeriod = new double[2];   // the last whole cycle measured
        public int GaitLeftOut;                                       // cycles left out (logged a few times)
    }

    /// <summary>
    /// A cycle just ended (end: the frame that begins the next): the gait to keep, or null when it isn't a whole cycle
    /// (its legs not back where they began, its pace changed) or isn't confirmed yet (no cycle like it before it, and
    /// none like it kept).
    /// </summary>
    static Gait WholeCycle(Body b, List<(double t, AnimFrame f)> rec, double start, AnimFrame end, double speedAtStart, Gait had, ref double lastPeriod, string what)
    {
        double period = end.T - start;
        if (rec.Count < 8 || period < 0.4 || period > 3.0) return null;
        string why = null;
        float gap = 0f;
        var first = rec[0].f;
        foreach (int bone in new[] { 1, 2, 4, 5 })   // (each thigh and knee)
            if (bone < first.D.Length && bone < end.D.Length) gap = MathF.Max(gap, TurnBetween(first.D[bone], end.D[bone]));
        if (gap > GaitCloseMax) why = $"its legs ended {gap * 180f / MathF.PI:0} deg from where they began (not a whole cycle)";
        else if (Math.Abs(b.Speed - speedAtStart) > 0.3 * Math.Max(1.0, speedAtStart)) why = $"its pace changed ({speedAtStart:0.0} to {b.Speed:0.0} m/s)";
        if (why != null)
        {
            lastPeriod = 0;
            if (b.GaitLeftOut++ < 3) ModLog.Write($"grid npcs: a '{b.Design.Name}''s {what} cycle of {period:0.00} s left out: {why}");
            return null;
        }
        // (none of its own yet: its first whole cycle is kept at once, so it strides with it a cycle and a half into its
        // walk; one it has is replaced only by a cycle like it, or like the one before: a piloted walk never went
        // straight long enough for two alike, and its legs followed the puppet's steps flattened)
        bool confirmed = had == null || (lastPeriod > 0 && Math.Abs(period - lastPeriod) <= 0.15 * period) || Math.Abs(period - had.Period) <= 0.2 * had.Period;
        lastPeriod = period;
        return confirmed ? MakeGait(rec, start, end, period, speedAtStart) : null;
    }

    /// <summary>How far one turn is from another (radians).</summary>
    static float TurnBetween(Matrix a, Matrix c)
    {
        var qa = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(a));
        var qc = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(c));
        float d = MathF.Abs(qa.X * qc.X + qa.Y * qc.Y + qa.Z * qc.Z + qa.W * qc.W);
        return 2f * MathF.Acos(Math.Clamp(d, 0f, 1f));
    }

    /// <summary>A cycle's frames as a gait that loops without a jump: each pelvis and leg bone turned, a growing share of
    /// the way through the cycle, by what takes its end to its beginning (none at the start, all of it at the end).</summary>
    static Gait MakeGait(List<(double t, AnimFrame f)> rec, double start, AnimFrame end, double period, double speed)
    {
        int n = rec.Count;
        var first = rec[0].f;
        int bones = Math.Min(7, Math.Min(first.D.Length, end.D.Length));
        var close = new Quaternion[bones];
        for (int i = 0; i < bones; i++)
        {
            var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.Invert(end.D[i]) * first.D[i]));
            close[i] = q.W < 0 ? Quaternion.Negate(q) : q;
        }
        float dyClose = first.RootDy - end.RootDy;
        var g = new Gait { U = new float[n], F = new AnimFrame[n], Period = period, Speed = speed };
        for (int k = 0; k < n; k++)
        {
            var (t, f) = rec[k];
            float u = (float)Math.Clamp((t - start) / period, 0.0, 1.0);
            var d = (Matrix[])f.D.Clone();
            for (int i = 0; i < bones && i < d.Length; i++)
                d[i] = f.D[i] * Matrix.CreateFromQuaternion(Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, close[i], u)));
            g.U[k] = u;
            g.F[k] = new AnimFrame { D = d, RootDy = f.RootDy + dyClose * u, SkelHip = f.SkelHip, T = f.T };
        }
        return g;
    }
}
