using System;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Game;

/// <summary>
/// Flight's own animation states. A flying body is in one of them by the way it moves against where it faces; a state
/// the player gave no clip (and no further clips) plays what "fly" plays, as before.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public string RigFly = "hover", RigFlyWant = "hover"; public double RigFlyWantAt = -100;
    }

    internal static bool RigIsFlySub(string state) => state == "hover" || (state != null && state.StartsWith("fly_", StringComparison.Ordinal));

    /// <summary>The flight state a flying body is in: hovering under 2 m/s, else the way it moves most (a change counts
    /// once it has lasted a quarter second).</summary>
    static string RigFlyState(Body b, double now)
    {
        var v = b.FlyVel; var up = b.FlyUp.LengthSquared() > 0.5f ? Vector3.Normalize(b.FlyUp) : Vector3.Up;
        var fwd = b.FlyHeading - up * Vector3.Dot(b.FlyHeading, up);
        if (fwd.LengthSquared() < 1e-4f) { fwd = Vector3.Transform(Vector3.Forward, b.LastAt.Orientation); fwd -= up * Vector3.Dot(fwd, up); }
        string want = "hover";
        if (v.Length() >= 2f && fwd.LengthSquared() > 1e-4f)
        {
            fwd = Vector3.Normalize(fwd);
            var right = Vector3.Cross(fwd, up);
            float vu = Vector3.Dot(v, up), vf = Vector3.Dot(v, fwd), vr = Vector3.Dot(v, right);
            float au = MathF.Abs(vu), af = MathF.Abs(vf), ar = MathF.Abs(vr);
            want = af >= au && af >= ar ? (vf >= 0 ? "fly_forward" : "fly_back") : au >= ar ? (vu >= 0 ? "fly_up" : "fly_down") : (vr >= 0 ? "fly_right" : "fly_left");
        }
        if (want != b.RigFlyWant) { b.RigFlyWant = want; b.RigFlyWantAt = now; }
        if (want != b.RigFly && now - b.RigFlyWantAt >= 0.25) b.RigFly = want;
        return b.RigFly;
    }

    /// <summary>Has the rig anything of its own for a state (a clip, or further clips)?</summary>
    static bool RigHasState(Rig rig, string state)
        => rig != null && ((rig.States.TryGetValue(state, out var n) && !string.IsNullOrEmpty(n) && rig.Clips.ContainsKey(n))
                           || (rig.Rules != null && rig.Rules.TryGetValue(state, out var r) && r != null && r.Count > 0));
}
