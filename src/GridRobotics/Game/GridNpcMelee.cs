using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Melee: a body swings the Energy Blades on its arms (EnergyBlade.cs) at its target.
/// - An arm a blade is on with no gun or tools of its own is the blade's: it holds the blade on guard at its target and,
///   once the target is in the blade's reach, swings it through it. Swing clips of the player's (Swing1 to Swing4) play
///   in turn or at random (Rig.SwingRandom), over whatever the body does; with none, the dynamic swing: one smooth
///   downward swing (raised overhead, down through the target to low ahead, about a second) and back on guard, the arm
///   turned at its shoulder as a gun arm is aimed (PoseM).
/// - A blade on a gun's or tools' arm rides along: lit while the target is along its line, in its reach.
/// - The mod switches a blade on for its swings and off after them; a blade its player switches off while the mod has it on
///   stays off. Never through anything of a friend's (its own ship EnergyBlade leaves alone). Its program's Melee switch
///   off: no swinging. A body with no gun walks up to its target to swing (MaybeCloseIn). A pilot's blades are their own:
///   they swing them with a blade's Swing slot on the cockpit's hotbar (BladeSwing.cs), one swing a left click.
/// </summary>
public static partial class GridNpc
{
    /// <summary>An Energy Blade on a body's arm.</summary>
    sealed class ArmBlade
    {
        public Entity Block; public int Part;
        public float Length = EnergyBlade.Large.Length; public Vector3 Mouth = EnergyBlade.Large.Mouth;   // its size's blade (m), its emitter's mouth (block space)
        public Vector3 Way0, Mouth0;      // its blade's way and its emitter's mouth as built (design space)
        public Matrix Ready = Matrix.Identity;   // its arm's turn at the shoulder that holds it level ahead (BladeReady)
        public bool ModOn;                // switched on by the mod for its swings: off again after them
        public bool HeldOff;              // switched off by its player while the mod had it on: left off until they switch it on
        public double OffSince = -1, OnAt = -100, SafeT = -100; public string Unsafe; public bool DeadSaid;
    }

    /// <summary>An arm with Energy Blades: the blade's own (Leads: it swings it), or a gun's or tools' arm it rides on.</summary>
    sealed class BladeArm
    {
        public GunArm Arm; public bool Leads;
        public readonly List<ArmBlade> Blades = new();
        // its swing: 0 none, 1 the wind-up, 2 the slash, 3 back on guard; how long each part takes; where the blade began,
        // and its way through the target (the NPC's frame)
        public int Phase, Swings; public double At, NextAt; public float Wind, Cut, Back;
        public Vector3 From = Vector3.Forward, Through = Vector3.Forward; public bool Seen;
        public bool Pilot, PilotAsk;   // its swing is its pilot's (the Swing slot); one asked for, begun next tick
    }

    sealed partial class Body
    {
        public List<BladeArm> BladeArms = new();
        public bool CloseInBlade;   // (its walk-up is to swing a blade: it ends when it may no longer)
        // a swing clip of the player's playing (its state, its clip, how fast; when it began, when it is through) and the
        // swing state played last (in turn: the next after it)
        public string MeleeClip, MeleeClipName; public float MeleeClipRate = 1f; public double MeleeClipAt, MeleeClipEnd = -100;
        public int MeleeTurn = -1; public double MeleeNextAt, MeleeSwungAt = -100, MeleeHoldAt = -100;
        public bool MeleeSaid; public int MeleeClipsSaid;   // (told once: its first dynamic swing; each swing state's first clip swing, a bit each)
        // its pilot's swings (the Swing slot): the clip playing is theirs; one more asked for; the last click; the blades clicked
        public bool MeleePilot, PilotSwingQueued, PilotSwingSaid; public double PilotSwingClickAt = -100;
        public readonly HashSet<Entity> PilotSwingBlades = new();
    }

    /// <summary>The swing states: Swing1 and the three under it.</summary>
    internal static readonly string[] SwingStates = { "swing1", "swing2", "swing3", "swing4" };
    internal static bool RigIsSwing(string s) => s != null && Array.IndexOf(SwingStates, s) >= 0;
    internal static bool RigIsSwingSub(string s) => RigIsSwing(s) && s != "swing1";
    /// <summary>A state's name as the states list shows it (the swing states as).</summary>
    internal static string RigStateTitle(string s) => RigIsSwing(s) ? "Swing" + s[5..] : (s ?? "").Replace('_', ' ');

    /// <summary>How fast a swinging arm's hand may go (m/s; a gun arm's aim: ArmSafeSpeed, a third of it).</summary>
    static float MeleeHandSpeed => Math.Clamp(Tuning.F("grid_npc_melee_hand_speed", 21f), 3f, 60f);
    const float GuardTip = 0.3f, SwingBend = 1.3f, GuardBend = 0.3f, ClipOut = 0.6f, BladeLinger = 0.5f;
    static bool _meleeErrLogged;

    static bool IsBladeBlock(Entity blk) => EnergyBlade.IsBlade(blk);
    /// <summary>The longest blade an arm swings (live ones; none: the 5 m one's).</summary>
    static float BladeLength(Body b, BladeArm ba)
    {
        float most = 0f;
        foreach (var x in ba.Blades) if (BladeLive(b, x)) most = MathF.Max(most, x.Length);
        return most > 0f ? most : EnergyBlade.Large.Length;
    }
    static bool BladeLive(Body b, ArmBlade x) => !b.Detached[x.Part] && Live(x.Block);

    /// <summary>Has it a blade on an arm still on it?</summary>
    static bool HasBlade(Body b) => b.BladeArms.Any(x => !b.Detached[x.Arm.Shoulder] && x.Blades.Any(y => BladeLive(b, y)));
    /// <summary>Has it a blade an arm of its own swings (not one riding on a gun's or tools' arm)?</summary>
    static bool HasSwingBlade(Body b) => b.BladeArms.Any(x => x.Leads && !b.Detached[x.Arm.Shoulder] && x.Blades.Any(y => BladeLive(b, y)));
    /// <summary>... and may it swing them by itself (its program's Melee on, no pilot)?</summary>
    static bool CanBlade(Body b) => b.BladeArms.Count > 0 && !b.Piloted && b.Act.Melee && HasSwingBlade(b);
    static bool ArmHasBlade(Body b, GunArm a) => b.BladeArms.Any(x => x.Arm == a && x.Blades.Count > 0);
    /// <summary>Is the arm its blade's own (it swings it)?</summary>
    static bool BladeLeads(Body b, GunArm a) => b.BladeArms.Any(x => x.Arm == a && x.Leads && x.Blades.Count > 0);
    /// <summary>The part of the blade an arm of its own carries (PoseOnJoints aims it on its joints); -1: none.</summary>
    static int BladeEnd(Body b, GunArm a)
    {
        foreach (var x in b.BladeArms) if (x.Arm == a && x.Leads && x.Blades.Count > 0) return x.Blades[0].Part;
        return -1;
    }

    /// <summary>May it swing its blades by itself now: no pilot, a mind of its own, on its own feet's frame (not riding a
    /// ship, no foot locked on, not held by the rig editor), its program's Melee on, not told to be passive.</summary>
    static bool MeleeMay(Body b) => !b.Piloted && !b.Mindless && !b.Riding && !b.Rooted && !b.RigHold && b.Act.Melee && !(b.Ally && Humanoids.IsPassive(b.Npc));

    /// <summary>
    /// Its Energy Blades on its arms (as it is made ready, after its tools; gravity guns and hand gears found after ride on a
    /// blade's arm as on any). A blade on an arm with a gun or tools rides on it; else the arm is the blade's (ArmFor).
    /// </summary>
    static void MakeBladeArms(Body b)
    {
        b.BladeArms.Clear();
        for (int i = 0; i < b.Parts.Length; i++)
        {
            if (b.Parts[i].Limb != "arm" || !Live(b.Grids[i])) continue;
            var g = b.Grids[i];
            foreach (var blk in BlocksOf(g))
            {
                if (!IsBladeBlock(blk)) continue;
                var gw = g.Data.GetWorldTransform();
                var bw = blk.Data.GetWorldTransform();
                var fwd = Vector3.Transform(Vector3.Forward, bw.Orientation);
                var rel = WorldTransform.GetRelativeTransform(bw, gw);
                var kind = EnergyBlade.KindOf(blk);
                var mouth = (Vector3)rel.Position + Vector3.Transform(kind.Mouth, rel.Orientation);
                var bl = new ArmBlade
                {
                    Block = blk, Part = i, Length = kind.Length, Mouth = kind.Mouth,
                    Way0 = Vector3.Normalize(Vector3.TransformNormal(Vector3.Transform(fwd, Quaternion.Inverse(gw.Orientation)), b.RestM[i])),
                    Mouth0 = Vector3.Transform(mouth, b.RestM[i]),
                };
                int sh = ShoulderOf(b, i);
                var arm = b.GunArms.FirstOrDefault(a => a.Shoulder == sh) ?? b.ToolArms.FirstOrDefault(a => a.Shoulder == sh);
                var ba = arm != null ? b.BladeArms.FirstOrDefault(x => x.Arm == arm) : null;
                if (ba == null)
                {
                    bool leads = arm == null;
                    arm ??= ArmFor(b, b.ToolArms, i, blk, g, fwd);
                    ba = new BladeArm { Arm = arm, Leads = leads, NextAt = ServerClock.Elapsed.TotalSeconds + Rng.NextDouble() * 0.4 };
                    b.BladeArms.Add(ba);
                }
                bl.Ready = BladeReady(b, ba.Arm, bl.Way0);
                ba.Blades.Add(bl);
            }
        }
        if (b.BladeArms.Count > 0)
            ModLog.Write($"grid npcs: '{b.Design.Name}' has {b.BladeArms.Sum(x => x.Blades.Count)} Energy Blade(s) on its arms: " +
                         string.Join(", ", b.BladeArms.Select(x => $"{x.Arm.Name} ({(x.Leads ? "the arm swings it" : x.Arm.Weapons.Count > 0 ? "on its gun's arm: lit while its target is along it" : "beside its tools: lit while its target is along it")})")) +
                         "; with its program's Melee on it swings them at a target in their reach (its Swing1-4 clips, or the dynamic swing), switching them on for it");
    }

    // ================= where the blade goes =================
    /// <summary>How the part an arm hangs from is moved from as built, as the body was last posed (none yet: as built).</summary>
    static Matrix ArmBase(Body b, GunArm arm)
    {
        int up = b.Parts[arm.Shoulder].Parent;
        var pm = b.RigLastPm;
        return pm != null && up >= 0 && up < pm.Length && pm.Length == b.RestM.Length ? Matrix.Invert(b.RestM[up]) * pm[up] : Matrix.Identity;
    }

    /// <summary>Where a blade's mouth is (the NPC's frame) with its arm turned at its shoulder so the blade points `way`, as
    /// PoseM turns an arm aimed at its shoulder (based: how the part it hangs from is moved, ArmBase).</summary>
    static Vector3 MouthFor(Body b, GunArm arm, ArmBlade bl, Vector3 way, Matrix based)
    {
        var s = Vec(b.Parts[arm.Shoulder].Pivot);
        var inv = Matrix.Invert(based);
        var t0 = Vector3.Normalize(Vector3.TransformNormal(way, inv));
        var upL = Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, inv));
        var b0 = Vector3.Normalize(Vector3.TransformNormal(bl.Way0, bl.Ready));
        var own = Matrix.CreateTranslation(-s) * bl.Ready * TurretTurn(b0, t0, upL) * Matrix.CreateTranslation(s);
        return Vector3.Transform(Vector3.Transform(bl.Mouth0, own), based);
    }

    /// <summary>
    /// The way a blade must point (the NPC's frame) for its line to run through tn: from its mouth as the arm then holds it,
    /// a few rounds (the mouth moves with the arm: a blade across the hand runs well below its shoulder's line). along: how
    /// far out along the blade tn is; miss: how far off its line it stays.
    /// </summary>
    static Vector3 BladeWay(Body b, GunArm arm, ArmBlade bl, Vector3 tn, Matrix based, out float along, out float miss)
    {
        var t = tn - Vector3.Transform(Vec(b.Parts[arm.Shoulder].Pivot), based);
        t = t.LengthSquared() > 1e-4f ? Vector3.Normalize(t) : Vector3.Forward;
        var mouth = MouthFor(b, arm, bl, t, based);
        for (int k = 0; k < 6; k++)
        {
            var to = tn - mouth;
            if (to.LengthSquared() < 0.04f) break;
            var nt = Vector3.Normalize(to);
            bool done = Vector3.Dot(nt, t) > 0.99995f;
            t = nt;
            mouth = MouthFor(b, arm, bl, t, based);
            if (done) break;
        }
        var rel = tn - mouth;
        along = Vector3.Dot(rel, t);
        miss = (rel - t * along).Length();
        return t;
    }

    /// <summary>A way held to the arm's own side of its torso (KeepToSide, the torso as it is turned now).</summary>
    static Vector3 KeepSide(Body b, GunArm arm, Vector3 way, Quaternion torsoTurn) =>
        Vector3.Transform(KeepToSide(Vector3.Transform(way, Quaternion.Inverse(torsoTurn)), b.Parts[arm.Shoulder].Pivot[0]), torsoTurn);

    static float SwAngle(Vector3 a, Vector3 c) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(c)), -1f, 1f));
    static float SwEase(float u) { u = Math.Clamp(u, 0f, 1f); return u * u * (3f - 2f * u); }
    /// <summary>Eased in and out with no jolt at either end (quintic: its speed and its change both 0 there).</summary>
    static float SwEase5(float u) { u = Math.Clamp(u, 0f, 1f); return u * u * u * (u * (u * 6f - 15f) + 10f); }
    /// <summary>A way tipped up (- down) by an angle.</summary>
    static Vector3 SwTip(Vector3 d, float up)
    {
        var axis = Vector3.Cross(d, Vector3.Up);
        if (axis.LengthSquared() < 1e-6f) axis = Vector3.Right;
        return Vector3.Normalize(Vector3.Transform(d, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), up)));
    }

    // ================= the dynamic swing ================= One smooth downward swing: raised overhead, down through the
    // target to low ahead, then back. Its way is turned by heading and height together (one sweep, no kink at the
    // target), each part eased in and out (SwEase5).

    /// <summary>A way's heading (+ to the left) and height (the NPC's frame).</summary>
    static (float Yaw, float Pitch) SwHp(Vector3 d)
    {
        d = d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : Vector3.Forward;
        return (MathF.Atan2(-d.X, -d.Z), MathF.Asin(Math.Clamp(d.Y, -1f, 1f)));
    }
    static Vector3 SwWay(float yaw, float pitch) { float c = MathF.Cos(pitch); return new Vector3(-MathF.Sin(yaw) * c, MathF.Sin(pitch), -MathF.Cos(yaw) * c); }
    /// <summary>A heading's turn from ya to yc, the short way round (none if either way is straight up or down).</summary>
    static float SwYawTurn(float ya, float pa, float yc, float pc)
    {
        if (MathF.Abs(pa) > 1.5f || MathF.Abs(pc) > 1.5f) return 0f;
        float dy = yc - ya;
        while (dy > MathF.PI) dy -= 2f * MathF.PI;
        while (dy < -MathF.PI) dy += 2f * MathF.PI;
        return dy;
    }
    /// <summary>From a toward c, a share f of the way: heading and height turned together.</summary>
    static Vector3 SwBlend(Vector3 a, Vector3 c, float f)
    {
        var (ya, pa) = SwHp(a); var (yc, pc) = SwHp(c);
        if (MathF.Abs(pa) > 1.5f) ya = yc;   // (straight up or down: no heading of its own)
        return SwWay(ya + SwYawTurn(ya, pa, yc, pc) * f, pa + (pc - pa) * f);
    }
    /// <summary>How far (rad) a hand goes from a to c along SwBlend.</summary>
    static float SwSpan(Vector3 a, Vector3 c)
    {
        var (ya, pa) = SwHp(a); var (yc, pc) = SwHp(c);
        float dy = SwYawTurn(ya, pa, yc, pc) * MathF.Cos((pa + pc) * 0.5f);
        return MathF.Sqrt(dy * dy + (pc - pa) * (pc - pa));
    }

    // A sword's cut, as a person swings one: the hand raised high over the arm's own shoulder with the elbow cocked, the
    // blade lying back over the shoulder, the torso turned that way; then the torso turns the other way as the arm
    // straightens, the blade coming down diagonally through the target at its quickest, on to low across the body by the
    // other hip; then back on guard.
    const float TwistBack = 0.35f, TwistThrough = 0.55f;   // rad: the torso turned toward the arm's own side on the wind-up, away from it after the cut

    /// <summary>Where the swing is raised to (high over the arm's own shoulder) and followed through to (low across the body,
    /// toward its other hip), from the blade's way through its target (side: + its right).</summary>
    static (Vector3 Raise, Vector3 After) SwingEnds(Vector3 through, float side)
    {
        var (y, p) = SwHp(through);
        return (SwWay(y - side * 0.35f, Math.Clamp(p + 1.25f, 0.9f, 1.3f)), SwWay(y + side * 0.9f, MathF.Max(p - 0.95f, -1.2f)));
    }

    /// <summary>A heading's difference, the short way round.</summary>
    static float SwWrap(float a)
    {
        while (a > MathF.PI) a -= 2f * MathF.PI;
        while (a < -MathF.PI) a += 2f * MathF.PI;
        return a;
    }

    /// <summary>The cut's way at s (0 raised, 1 followed through): one smooth curve (heading and height) through the
    /// target's way at its middle, where the hand is quickest.</summary>
    static Vector3 SwCut(Vector3 raise, Vector3 through, Vector3 after, float s)
    {
        var (yt, pt) = SwHp(through); var (yr, pr) = SwHp(raise); var (ya, pa) = SwHp(after);
        float dr = SwWrap(yr - yt), da = SwWrap(ya - yt);
        float cy = -(dr + da) * 0.5f, cp = 2f * pt - (pr + pa) * 0.5f;   // (the curve's middle point: the target's way)
        float a = (1f - s) * (1f - s), m = 2f * s * (1f - s), c = s * s;
        return SwWay(yt + a * dr + m * cy + c * da, a * pr + m * cp + c * pa);
    }

    /// <summary>A swing's way kept out of the torso: on the arm's own side, though it may reach across in front of it as
    /// far as it is ahead (the cut follows through across the body); not straight up or down (KeepToSide's). The torso
    /// guard (DriveBody) turns it further ahead if it still touches.</summary>
    static Vector3 SwingSide(Body b, GunArm arm, Vector3 way, Quaternion torsoTurn)
    {
        var w = Vector3.Transform(way, Quaternion.Inverse(torsoTurn));
        if (w.LengthSquared() < 1e-6f) return Vector3.Transform(Vector3.Forward, torsoTurn);
        w = Vector3.Normalize(w);
        float sx = MathF.Sign(b.Parts[arm.Shoulder].Pivot[0]);
        float across = 0.1f + 0.9f * MathF.Max(0f, -w.Z);
        if (sx != 0 && w.X * sx < -across) { w.X = -across * sx; w = Vector3.Normalize(w); }
        if (w.Y < -0.97f || w.Y > 0.94f)
        {
            float y = Math.Clamp(w.Y, -0.97f, 0.94f);
            var h = new Vector3(w.X, 0, w.Z);
            h = h.LengthSquared() > 1e-6f ? Vector3.Normalize(h) : Vector3.Forward;
            w = h * MathF.Sqrt(1 - y * y) + new Vector3(0, y, 0);
        }
        return Vector3.Transform(w, torsoTurn);
    }

    /// <summary>
    /// The blade's way t seconds into a swing: raised from where it was (its heading turned to the raise early, so the hand
    /// comes up in front, not out at its side; the elbow cocked as it goes, the blade back over the shoulder), cut down
    /// through its target at its quickest (the elbow straight before it gets there) and on to low across, back (guard, the
    /// elbow a little bent); phase 1 to 3, 0 once it is over. Each part starts and ends at rest, eased (SwEase5). bend: the
    /// elbow's.
    /// </summary>
    static Vector3 SwingWay(Vector3 from, Vector3 through, Vector3 guard, float side, float wind, float cut, float back, float t, out float bend, out int phase)
    {
        var (raise, after) = SwingEnds(through, side);
        bend = GuardBend;
        if (t < wind)
        {
            phase = 1;
            float u = SwEase5(t / wind), uh = SwEase5(MathF.Min(1f, t / wind * 1.6f));
            bend = GuardBend + (SwingBend - GuardBend) * u;
            var (yf, pf) = SwHp(from); var (yr, pr) = SwHp(raise);
            if (MathF.Abs(pf) > 1.5f) yf = yr;
            return SwWay(yf + SwWrap(yr - yf) * uh, pf + (pr - pf) * u);
        }
        t -= wind;
        if (t < cut)
        {
            phase = 2;
            float u = t / cut;
            bend = SwingBend * (1f - SwEase5(u / 0.45f));
            return SwCut(raise, through, after, SwEase5(u));
        }
        t -= cut;
        phase = t < back ? 3 : 0;
        bend = GuardBend * SwEase5(t / back);
        return SwBlend(after, guard, SwEase5(t / back));
    }

    /// <summary>How far the torso is turned on its waist (+ to the left) t seconds into a swing: toward the arm's own side
    /// on the wind-up (its shoulder back), then round the other way through the cut (its shoulder forward, the arm reaching
    /// across in front of it), back square on guard.</summary>
    static float SwingTwistAt(BladeArm ba, float side, float t)
    {
        float own = -side;
        if (t < 0f) return 0f;
        if (t < ba.Wind) return own * TwistBack * SwEase5(t / ba.Wind);
        t -= ba.Wind;
        if (t < ba.Cut) return own * (TwistBack - (TwistBack + TwistThrough) * SwEase5(t / ba.Cut));
        t -= ba.Cut;
        return t < ba.Back ? -own * TwistThrough * (1f - SwEase5(t / ba.Back)) : 0f;
    }

    /// <summary>The torso's turn its dynamic swing adds now (a little ahead: the body leads the arm), and is one swinging.</summary>
    static float SwingTwist(Body b, double now, out bool on)
    {
        on = false;
        foreach (var ba in b.BladeArms)
        {
            if (!ba.Leads || ba.Phase == 0 || b.Parts[ba.Arm.Shoulder].Pivot == null) continue;
            on = true;
            return SwingTwistAt(ba, b.Parts[ba.Arm.Shoulder].Pivot[0] < 0 ? -1f : 1f, (float)(now + 0.12 - ba.At));
        }
        return 0f;
    }

    /// <summary>How the part an arm hangs from will be moved when its cut meets the target: as now, turned on the waist by
    /// the swing's turn then (its shoulder forward), so the way through the target is aimed from where the shoulder will be.</summary>
    static Matrix SwingBase(Body b, GunArm arm, Matrix based, float side, float already)
    {
        if (!b.WaistAt.HasValue) return based;
        var w = b.WaistAt.Value;
        float at = -side * (TwistBack - (TwistBack + TwistThrough) * 0.5f) - already;   // (halfway through the cut, less what it has turned so far)
        return based * Matrix.CreateTranslation(-w) * Matrix.CreateRotationY(at) * Matrix.CreateTranslation(w);
    }

    /// <summary>How long a swing's wind-up, slash and return take: about a second to the end of the slash (a bigger body's a
    /// little slower); its hand no faster than MeleeHandSpeed (an eased turn peaks at 1.875 times its mean), back on guard
    /// half that; in the air its joints' own 3 rad/s.</summary>
    static void SwingTimes(Body b, BladeArm ba, Vector3 guard, float side)
    {
        var (raise, after) = SwingEnds(ba.Through, side);
        float size = Math.Max(1f, b.Design.Height / 1.8f);
        float k = Math.Clamp(0.85f + 0.1f * MathF.Sqrt(size), 0.95f, 1.3f);
        float reach = MathF.Max(0.5f, ba.Arm.Reach), hand = MeleeHandSpeed;
        float aw = SwSpan(ba.From, raise), ac = SwSpan(raise, ba.Through) + SwSpan(ba.Through, after), ab = SwSpan(after, guard);
        const float peak = 1.875f;
        ba.Wind = MathF.Max(0.6f * k, peak * aw * reach / hand);
        ba.Cut = MathF.Max(0.55f * k, peak * ac * reach / hand);
        ba.Back = MathF.Max(0.6f * k, peak * ab * reach / (hand * 0.5f));
        if (b.Flying || b.OnPhysics)
        {
            ba.Wind = MathF.Max(ba.Wind, peak * aw / 2.8f); ba.Cut = MathF.Max(ba.Cut, peak * ac / 2.8f); ba.Back = MathF.Max(ba.Back, peak * ab / 2.8f);
        }
    }

    static double SwingGap() => 0.15 + Rng.NextDouble() * 0.35;

    /// <summary>The arm's aim as its swing has it: turned at its shoulder as a gun arm is (PoseM) so its blade points `way`,
    /// its elbow cocked by bend.</summary>
    static ArmAim SwingAim(Body b, GunArm arm, ArmBlade bl, Vector3 way, float bend)
    {
        int el = bend > 1e-3f && arm.Elbow >= 0 && arm.Elbow != arm.Shoulder && b.Parts[arm.Elbow].BendAxis != null ? arm.Elbow : -1;
        return new ArmAim { Of = arm, BarrelPart = bl.Part, Part = arm.Shoulder, Chain = arm.Chain, Barrel0 = bl.Way0, Dir = way, Ready = bl.Ready, Elbow = el, Bend = el >= 0 ? bend : 0f };
    }

    /// <summary>
    /// A blade arm's ready turn at its shoulder: swung forward or back about the body's side axis (as a shoulder swings)
    /// until its blade is level ahead, then turned the little its blade leans out to a side. Turned like a turret straight
    /// from how it was built, a blade leaning back (a body turned round to face its legs' way) was yawed round 170 degrees
    /// first: the arm spun in its socket, and its swings crossed through the torso.
    /// </summary>
    /// <remarks>
    /// An arm that hangs from a shoulder of its own (most): its hanging turn (the arm down at its side, a little out, its
    /// elbow bending forward: StrideAxes), then raised level ahead about the body's side axis, so the elbow bends up, as a
    /// person's does with the arm held out ahead; aimed from there like a turret, the arm never rolls over. The blade's way
    /// as built went first: an arm built held out to its side and a little back was rolled 150 degrees over about its side
    /// axis to bring its blade ahead, so its swing went round out at its side and into its torso (whose guard then turned
    /// it out to the side).
    /// </remarks>
    static Matrix BladeReady(Body b, GunArm arm, Vector3 way0)
    {
        var sp = arm != null && arm.Shoulder >= 0 && arm.Shoulder < b.Parts.Length ? b.Parts[arm.Shoulder] : null;
        if (sp != null && sp.ArmJoint == 1 && sp.Pivot != null)
        {
            var hang = sp.HangAxis != null ? Matrix.CreateFromAxisAngle(Vec(sp.HangAxis), sp.HangAngle) : Matrix.Identity;
            return hang * Matrix.CreateRotationX(MathF.PI * 0.5f);
        }
        return BladeReady(way0);
    }

    static Matrix BladeReady(Vector3 way0)
    {
        if (way0.LengthSquared() < 1e-8f) return Matrix.Identity;
        var b0 = Vector3.Normalize(way0);
        var yz = new Vector3(0f, b0.Y, b0.Z);
        if (yz.LengthSquared() < 0.05f) return TurretTurn(b0, Vector3.Forward, Vector3.Up);   // (a blade straight out to a side: turned in)
        yz = Vector3.Normalize(yz);
        float pitch = MathF.Atan2(Vector3.Dot(Vector3.Right, Vector3.Cross(yz, Vector3.Forward)), Vector3.Dot(yz, Vector3.Forward));
        var rx = Matrix.CreateFromAxisAngle(Vector3.Right, pitch);
        var b1 = Vector3.Normalize(Vector3.TransformNormal(b0, rx));
        return rx * TurretTurn(b1, Vector3.Forward, Vector3.Up);
    }

    // ================= each tick =================
    /// <summary>
    /// ToolArmsTick, each arm of tools first: is it its Energy Blade's now (true: posed here, its tools still driven)? An arm
    /// that is the blade's own, with a target and its program's Melee on, holds the blade on guard a little above the target
    /// and swings it through the target once it is in reach. With no target (or a pilot, no mind of its own, its gravity gun
    /// on freight, its hand gear holding on) the tools' way has it.
    /// </summary>
    static bool MeleeArmTick(Session server, Body b, GunArm arm, WorldTransform at, Vector3D? chest, Quaternion torsoTurn, bool reacted, List<ArmAim> aims, double now, double dt)
    {
        BladeArm ba = null;
        foreach (var x in b.BladeArms) if (x.Arm == arm && x.Leads) { ba = x; break; }
        if (ba == null) return false;
        ArmBlade bl = null;
        foreach (var x in ba.Blades) if (BladeLive(b, x) && !x.HeldOff) { bl = x; break; }
        if (b.Piloted) return PilotArmTick(server, b, ba, bl, arm, at, torsoTurn, aims, now, dt);
        if (ba.Pilot || ba.PilotAsk) { ba.Pilot = ba.PilotAsk = false; ba.Phase = 0; }   // (its pilot got out mid-swing)
        bool clipOn = b.MeleeClip != null && now < b.MeleeClipEnd;
        bool may = bl != null && !b.Detached[arm.Shoulder] && b.Parts[arm.Shoulder].Pivot != null && MeleeMay(b) && FreightAim(b, arm) == null && !GearHolds(arm);
        bool sees = may && chest.HasValue && b.Target != null && (b.TargetSeen || NearTarget(b, at));
        if (!may || (!sees && ba.Phase == 0 && !clipOn)) { ba.Phase = 0; ba.Seen = false; return false; }
        float side = b.Parts[arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
        var based = ArmBase(b, arm);
        bool inReach = false;
        if (sees)
        {
            var tn = Vector3.Transform((Vector3)(chest.Value - at.Position), Quaternion.Inverse(at.Orientation));
            // (aimed from where its shoulder will be as the cut meets it, the torso turned; held once the cut has begun)
            var aimBase = ba.Phase == 0 ? SwingBase(b, arm, based, side, 0f) : ba.Phase == 1 ? SwingBase(b, arm, based, side, SwingTwistAt(ba, side, (float)(now - ba.At))) : based;
            var thr = BladeWay(b, arm, bl, tn, aimBase, out float along, out float miss);
            if (ba.Phase <= 1) ba.Through = thr;
            ba.Seen = true;
            float pad = b.Target.TryGet<CharacterLifeComponent>() != null ? 1.2f : 2.5f;
            float near = (tn - Vector3.Transform(Vec(b.Parts[arm.Shoulder].Pivot), based)).Length();
            inReach = (along > -0.5f && along < bl.Length * 0.92f && miss < pad) || near < arm.Reach + pad;
        }
        else if (!ba.Seen) { ba.Through = arm.Aim; ba.Seen = true; }   // (its target lost mid-swing: it swings on where it was)
        var guard = KeepSide(b, arm, SwTip(ba.Through, GuardTip), torsoTurn);
        if (ba.Phase == 0 && !clipOn && sees && inReach && reacted && now - b.AcquiredAt > 0.7 && now >= ba.NextAt && now >= b.MeleeNextAt)
        {
            StartSwing(server, b, ba, bl, at, based, guard, side, torsoTurn, now);
            clipOn = b.MeleeClip != null && now < b.MeleeClipEnd;
        }
        float limpWas = arm.LimpW, bend = GuardBend;   // (on guard: its elbow a little bent, as a swing begins and ends)
        Limp(b, arm, false, false, dt);   // (aimed: eased up from hanging limp, as a tool arm is)
        if (clipOn)
        {
            // the player's swing clip has its arms: eased over to it (RigSwingOwn poses them)
            arm.LimpW = MathF.Min(1f, limpWas + (float)Math.Max(0, dt) / LimpEase);
            ba.Phase = 0;
            b.OnSince = now; b.MeleeSwungAt = now;
        }
        else if (ba.Phase != 0)
        {
            var way = SwingWay(ba.From, ba.Through, guard, side, ba.Wind, ba.Cut, ba.Back, (float)(now - ba.At), out bend, out int phase);
            ba.Phase = phase;
            if (phase == 0) ba.NextAt = now + SwingGap();
            arm.Aim = SwingSide(b, arm, way, torsoTurn); arm.Speed = 0f;
            b.OnSince = now; b.MeleeSwungAt = now;   // (its target is being fought: not set aside, and a walk-up to it goes on)
        }
        else
        {
            // on guard: turned at the arm's own pace (a tool arm's), held still a moment as it first sees its target
            var want = reacted ? guard : arm.Aim;
            float size = Math.Max(1f, b.Design.Height / 1.8f);
            float maxRate = MathF.Min(MathF.Max(1.2f, 3.6f / MathF.Sqrt(size)), ArmSafeSpeed / MathF.Max(0.5f, arm.Reach));
            float off = SwAngle(arm.Aim, want);
            arm.Speed += Math.Clamp(MathF.Min(off * 3.5f, maxRate) - arm.Speed, -8f * (float)dt, 8f * (float)dt);
            arm.Aim = TurnToward(arm.Aim, want, 1f, MathF.Max(0, arm.Speed) * (float)dt);
        }
        if (arm.LimpW < 1f)
        {
            if (RigFdkAim(b, arm) is ArmAim fdk) aims.Add(fdk);   // (DDK on this arm: its "aim" clip poses it, its hand aims it)
            else aims.Add(SwingAim(b, arm, bl, arm.Aim, bend));
        }
        foreach (var t in arm.Tools) DriveTool(server, b, arm, t, chest, now);
        return true;
    }

    /// <summary>
    /// A swing begins, if nothing of a friend's is in its sweep: the next of the player's swing clips (in turn, or at random:
    /// SwingClipNext), its blade arms given over to it (the rest of the body as it was); with none, the arm's own dynamic swing, its other blade arms
    /// waiting their turn.
    /// </summary>
    static void StartSwing(Session server, Body b, BladeArm ba, ArmBlade bl, WorldTransform at, Matrix based, Vector3 guard, float side, Quaternion torsoTurn, double now)
    {
        var rig = RigOf(b);
        string clipState = SwingClipNext(b, rig, false, out _, out _);
        // its sweep (a clip's isn't known: the dynamic swing's, as a guide)
        var lines = new List<(Vector3D A, Vector3D B)>();
        SweepLines(b, ba, bl, at, based, ba.Arm.Aim, guard, side, torsoTurn, lines);
        var shoulder = WorldTransform.Transform((Vector3D)Vector3.Transform(Vec(b.Parts[ba.Arm.Shoulder].Pivot), based), in at);
        string hurts;
        try { hurts = SweepHurts(server, b, lines, shoulder, ba.Arm.Reach + bl.Length + 1f); }
        catch (Exception e) { hurts = "?"; if (!_meleeErrLogged) { _meleeErrLogged = true; ModLog.Error("grid npc: what its blade's sweep would cut", e); } }
        if (hurts != null)
        {
            ba.NextAt = now + 0.5;
            if (now - b.MeleeHoldAt > 10) { b.MeleeHoldAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' holds its swing: {hurts} is in its Energy Blade's sweep"); }
            return;
        }
        if (clipState != null && rig != null)
        {
            clipState = SwingClipNext(b, rig, true, out var name, out float rate);
            if (clipState != null && rig.Clips.TryGetValue(name, out var clip))
            {
                float len = Math.Clamp(clip.Length / MathF.Max(0.1f, rate), 0.3f, 6f);
                b.MeleeClip = clipState; b.MeleeClipName = name; b.MeleeClipRate = rate; b.MeleeClipAt = now; b.MeleeClipEnd = now + len;
                b.MeleeNextAt = now + len + SwingGap();
                int bit = 1 << Math.Max(0, Array.IndexOf(SwingStates, clipState));
                if ((b.MeleeClipsSaid & bit) == 0)
                {
                    b.MeleeClipsSaid |= bit;
                    ModLog.Write($"grid npcs: a '{b.Design.Name}' swings its Energy Blade(s) with its own {RigStateTitle(clipState)} clip ('{name}', {len:0.00} s; its swing clips play {(rig.SwingRandom ? "at random" : "in turn")})");
                }
                return;
            }
        }
        ba.Phase = 1; ba.At = now; ba.From = ba.Arm.Aim; ba.Swings++;
        SwingTimes(b, ba, guard, side);
        foreach (var o in b.BladeArms) if (o != ba && o.Leads) o.NextAt = Math.Max(o.NextAt, now + ba.Wind + ba.Cut * 0.6);   // (one after the other)
        if (!b.MeleeSaid)
        {
            b.MeleeSaid = true;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' swings the Energy Blade on its {ba.Arm.Name} at its target: the dynamic swing (overhead and down through it: " +
                         $"wind-up {ba.Wind:0.00} s, slash {ba.Cut:0.00} s, back on guard {ba.Back:0.00} s), its blade switched on for it");
        }
    }

    /// <summary>
    /// The swing state whose clip plays next (its clip's name and speed, as RigClipFor gives them: its further clips
    /// too): in turn, the first with a clip after the last one played (round again); at random, any with a clip but the last
    /// one (unless it is the only one). Null: none has a clip (the dynamic swing). commit: it is taken as played.
    /// </summary>
    static string SwingClipNext(Body b, Rig rig, bool commit, out string clipName, out float rate)
    {
        clipName = null; rate = 1f;
        if (rig == null) return null;
        var have = new List<(int I, string Name, float Rate)>();
        for (int i = 0; i < SwingStates.Length; i++)
            if (RigClipFor(b, rig, SwingStates[i], out var n, out float r) != null) have.Add((i, n, r));
        if (have.Count == 0) return null;
        (int I, string Name, float Rate) pick;
        if (rig.SwingRandom)
        {
            var others = have.Count > 1 ? have.Where(h => h.I != b.MeleeTurn).ToList() : have;
            pick = others[Rng.Next(others.Count)];
        }
        else
        {
            pick = have.FirstOrDefault(h => h.I > b.MeleeTurn);
            if (pick.Name == null) pick = have[0];
        }
        if (commit) b.MeleeTurn = pick.I;
        clipName = pick.Name; rate = pick.Rate;
        return SwingStates[pick.I];
    }

    /// <summary>The lines a blade sweeps through in a swing (the world's), each a few degrees on from the last.</summary>
    static void SweepLines(Body b, BladeArm ba, ArmBlade bl, WorldTransform at, Matrix based, Vector3 from, Vector3 guard, float side, Quaternion torsoTurn, List<(Vector3D A, Vector3D B)> into)
    {
        var (raise, after) = SwingEnds(ba.Through, side);
        var ways = new List<Vector3>();
        for (int k = 1; k <= 3; k++) ways.Add(SwBlend(from, raise, k / 3f));
        int n = Math.Clamp((int)MathF.Ceiling((SwSpan(raise, ba.Through) + SwSpan(ba.Through, after)) / 0.17f), 4, 16);   // (about every 10 degrees through the slash)
        for (int k = 1; k <= n; k++) ways.Add(SwCut(raise, ba.Through, after, (float)k / n));
        for (int k = 1; k <= 2; k++) ways.Add(SwBlend(after, guard, k / 2f));
        foreach (var w0 in ways)
        {
            var w = SwingSide(b, ba.Arm, w0, torsoTurn);
            var m = MouthFor(b, ba.Arm, bl, w, based);
            into.Add((WorldTransform.Transform((Vector3D)m, in at), WorldTransform.Transform((Vector3D)(m + w * bl.Length), in at)));
        }
    }

    /// <summary>
    /// What of a friend's a blade sweeping along these lines would cut (never its own body: EnergyBlade leaves its own ship
    /// alone): a friendly grid or body, or an unowned grid that isn't its target (as a grinder's reach is checked: HurtsFriend).
    /// Characters it doesn't cut. Null: nothing.
    /// </summary>
    static string SweepHurts(Session server, Body b, List<(Vector3D A, Vector3D B)> lines, Vector3D near, double far)
    {
        if (lines.Count == 0) return null;
        const double pad = 1.6;   // (a large block's half size and a little: its cells, not its middle, meet the blade)
        var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
        Entity targetGrid = b.Target != null && b.Target.TryGet<CharacterLifeComponent>() == null ? b.Target : null;
        double within = (far + pad) * (far + pad);
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (gr == targetGrid || b.Grids.Contains(gr) || GkGrids.Contains(gr)) continue;
            if ((gr.Data.GetWorldTransform().Position - near).LengthSquared() > 300.0 * 300.0) continue;
            var other = BodyGrids.Contains(gr) ? Bodies.FirstOrDefault(x => x.Grids != null && x.Grids.Contains(gr)) : null;
            bool unowned = false, friendly;
            if (other != null) friendly = other.Npc != b.Target && (spawner == null || spawner.GetRelationship(b.Npc, other.Npc) != Keen.VRage.AI.Perception.Relationship.Hostile);
            // (an unowned grid is spared by the player's own mechs; a hostile one cuts through wrecks and debris)
            else { unowned = b.Ally && Find<OwnershipComponent>(gr)?.Owner == null; friendly = unowned || FriendlyGrid(server, b, gr); }
            if (!friendly || !NearLines(gr, lines, pad)) continue;   // (its box nowhere near the sweep: its blocks not looked at)
            foreach (var blk in BlocksOf(gr))
            {
                var p = blk.Data.GetWorldTransform().Position;
                if ((p - near).LengthSquared() > within) continue;
                foreach (var (a, c) in lines)
                    if (SegDist2(p, a, c) < pad * pad) return other != null ? "a friendly body" : unowned ? "an unowned grid" : "a friendly grid";
            }
        }
        return null;
    }

    static double SegDist2(Vector3D p, Vector3D a, Vector3D c)
    {
        var ab = c - a;
        double len2 = ab.LengthSquared();
        double t = len2 > 1e-9 ? Math.Clamp(Vector3D.Dot(p - a, ab) / len2, 0.0, 1.0) : 0.0;
        return (p - (a + ab * t)).LengthSquared();
    }

    /// <summary>
    /// Each tick, after its arms: its blades switched (an arm's own on through its swing; one riding on a gun's or tools' arm
    /// while its target is along it), a swing clip that is through ended, arms that came off let go.
    /// </summary>
    static void MeleeTick(Session server, Body b, WorldTransform at, Vector3D? chest, double now)
    {
        bool may = MeleeMay(b);
        bool pilot = b.Piloted && !b.RigHold;   // (its pilot's swings: the Swing slot)
        if (!b.Piloted) b.PilotSwingQueued = false;
        if (b.MeleeClip != null)
        {
            if (!(may || (pilot && b.MeleePilot)) && now < b.MeleeClipEnd) b.MeleeClipEnd = now;   // (stopped: it fades out from where it is)
            if (now >= b.MeleeClipEnd + ClipOut) { b.MeleeClip = null; b.MeleePilot = false; }
        }
        if (pilot && b.PilotSwingQueued && !PilotSwingBusy(b, now)) { b.PilotSwingQueued = false; PilotSwingStart(b, now); }
        if (!b.PilotSwingQueued && b.MeleeClip == null && !b.BladeArms.Any(x => x.Pilot || x.PilotAsk)) b.PilotSwingBlades.Clear();
        bool clipOn = b.MeleeClip != null && now < b.MeleeClipEnd;
        for (int i = b.BladeArms.Count - 1; i >= 0; i--)
        {
            var ba = b.BladeArms[i];
            if (b.Detached[ba.Arm.Shoulder]) { foreach (var x in ba.Blades) BladeOff(x); b.BladeArms.RemoveAt(i); continue; }
            foreach (var bl in ba.Blades)
            {
                if (!BladeLive(b, bl)) continue;
                bool want = pilot ? (ba.Leads && ba.Pilot && ba.Phase != 0) || (clipOn && b.MeleePilot && (ba.Leads || b.PilotSwingBlades.Contains(bl.Block)))
                                  : may && (ba.Leads ? ba.Phase != 0 || clipOn : Bayonet(server, b, bl, at, chest, now));
                SwitchBlade(b, ba, bl, want, now);
            }
        }
    }

    /// <summary>A blade riding on a gun's or tools' arm (the arm aims its gun or tool): lit while its target is along its
    /// line, in its reach, and nothing of a friend's is.</summary>
    static bool Bayonet(Session server, Body b, ArmBlade bl, WorldTransform at, Vector3D? chest, double now)
    {
        if (!chest.HasValue || b.Target == null || bl.HeldOff || !(b.TargetSeen || NearTarget(b, at)) || now - b.AcquiredAt < 0.7) return false;
        var w = bl.Block.Data.GetWorldTransform();
        var f = Vector3.Transform(Vector3.Forward, w.Orientation);
        var mouth = w.Position + (Vector3D)Vector3.Transform(bl.Mouth, w.Orientation);
        var rel = (Vector3)(chest.Value - mouth);
        float along = Vector3.Dot(rel, f), miss = (rel - f * along).Length();
        float pad = b.Target.TryGet<CharacterLifeComponent>() != null ? 1.2f : 2.5f;
        if (along < -0.5f || along > bl.Length * 0.95f || miss > pad) return false;
        if (now - bl.SafeT > 0.25)
        {
            bl.SafeT = now;
            try { bl.Unsafe = SweepHurts(server, b, new List<(Vector3D A, Vector3D B)> { (mouth, mouth + (Vector3D)(f * bl.Length)) }, mouth, bl.Length + 1.0); }
            catch { bl.Unsafe = "?"; }
        }
        return bl.Unsafe == null;
    }

    /// <summary>
    /// A blade on or off, the mod's way (soft): it switches one that is off on for its swings and off again after them
    /// (a moment later: no flicker between swings). Its player's own switch wins: one they switch off while the mod has it on
    /// stays off (and isn't swung) until they switch it on again; one they leave on is theirs and stays on.
    /// </summary>
    static void SwitchBlade(Body b, BladeArm ba, ArmBlade bl, bool want, double now)
    {
        var pb = Find<PowerableBlockComponent>(bl.Block);
        if (pb == null) return;
        bool on;
        try { on = pb.Enabled; } catch { return; }
        if (bl.ModOn && !on)
        {
            bl.ModOn = false; bl.HeldOff = true; bl.OffSince = -1;
            ModLog.Write($"grid npcs: a '{b.Design.Name}''s Energy Blade on its {ba.Arm.Name} was switched off by its player: it stays off, and isn't swung, until they switch it on again");
        }
        else if (bl.HeldOff && on) bl.HeldOff = false;
        if (want && !bl.HeldOff)
        {
            bl.OffSince = -1;
            if (!on)
            {
                try { pb.Enabled = true; bl.ModOn = true; bl.OnAt = now; }
                catch (Exception e) { if (!_meleeErrLogged) { _meleeErrLogged = true; ModLog.Error("grid npc: switching its Energy Blade on", e); } }
            }
            else if (bl.ModOn && !bl.DeadSaid && now - bl.OnAt > 1.0 && !OrbitalRelay.Working(bl.Block))
            {
                bl.DeadSaid = true;
                ModLog.Write($"grid npcs: a '{b.Design.Name}''s Energy Blade on its {ba.Arm.Name} is switched on for its swing but doesn't work ({OrbitalRelay.WhyNotWorking(bl.Block) ?? "?"}): it draws {EnergyBlade.PowerOf(bl.Block):0}, more than its grid may have");
            }
        }
        else if (bl.ModOn)
        {
            if (bl.OffSince < 0) bl.OffSince = now;
            else if (now - bl.OffSince >= BladeLinger) BladeOff(bl);
        }
    }

    /// <summary>A blade the mod switched on, off again (its player's own on is left alone).</summary>
    static void BladeOff(ArmBlade bl)
    {
        if (!bl.ModOn) return;
        bl.ModOn = false; bl.OffSince = -1;
        try { if (Live(bl.Block) && Find<PowerableBlockComponent>(bl.Block) is { } pb && pb.Enabled) pb.Enabled = false; } catch { }
    }

    /// <summary>Its blades the mod switched on, off (powered down, gone); no swing goes on.</summary>
    static void BladesOff(Body b)
    {
        foreach (var ba in b.BladeArms) { ba.Phase = 0; ba.Pilot = ba.PilotAsk = false; foreach (var bl in ba.Blades) BladeOff(bl); }
        b.MeleeClip = null; b.MeleePilot = false; b.PilotSwingQueued = false;
    }

    /// <summary>A part fell off: its blades are let go (off, if the mod had them on), arms left with none forgotten.</summary>
    static void DropBlades(Body b, int part)
    {
        foreach (var ba in b.BladeArms)
        {
            foreach (var bl in ba.Blades) if (bl.Part == part) BladeOff(bl);
            ba.Blades.RemoveAll(x => x.Part == part);
            if (ba.Blades.Count == 0) ba.Phase = 0;
        }
        b.BladeArms.RemoveAll(x => x.Blades.Count == 0 || b.Detached[x.Arm.Shoulder]);
    }

    /// <summary>
    /// MaybeCloseIn, a body with no gun to fire: true (its tools' walk-up isn't looked at) once it has a blade arm to swing
    /// with, walking it up (UpdateCloseIn) to where its blade reaches the target: as far out as its arm and nearly half its
    /// blade, from where it stands.
    /// </summary>
    static bool MeleeCloseIn(Session server, Body b, WorldTransform at, Vector3D chest, double now)
    {
        if (b.BladeArms.Count == 0 || !MeleeMay(b)) return false;
        var ba = b.BladeArms.Where(x => x.Leads && !b.Detached[x.Arm.Shoulder] && b.Parts[x.Arm.Shoulder].Pivot != null && x.Blades.Any(y => BladeLive(b, y) && !y.HeldOff))
                            .OrderByDescending(x => x.Arm.Reach).FirstOrDefault();
        if (ba == null) return false;
        var sp = b.Parts[ba.Arm.Shoulder].Pivot;
        float side = MathF.Sqrt(sp[0] * sp[0] + sp[2] * sp[2]);
        b.CloseInStop = MathF.Max(1.5f, side + ba.Arm.Reach + BladeLength(b, ba) * 0.45f);
        if (b.Act.Tools && ToolCloseIn(b, out _, out _, out float toolStop)) b.CloseInStop = MathF.Min(b.CloseInStop, toolStop);   // (a grinder or drill too: near enough for it as well)
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var rel = (Vector3)(chest - at.Position); rel -= up * Vector3.Dot(rel, up);
        float d = rel.Length();
        if (d <= b.CloseInStop || d > CloseInFar) return true;
        if (!ClearBehind(server, b, at, rel / d)) { b.CloseInNext = now + 2; return true; }
        // (begun as MaybeCloseIn begins it: its own AI resting, the mod walks it)
        try { Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc)?.Stop(); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        b.ClosingIn = true; b.CloseInFrom = b.Target; b.CloseInAt = b.CloseInCheckT = now; b.CloseInCheckD = d; b.CloseInTries = 0; b.CloseInBlade = true;
        if (now - b.CloseInLoggedAt > 10)
        {
            b.CloseInLoggedAt = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' walks up to its target ({d:0.0} m off) to swing the Energy Blade on its {ba.Arm.Name} (in reach at {b.CloseInStop:0.0} m; its own AI rests meanwhile)");
        }
        return true;
    }

    /// <summary>Does a grid's box (a ball round its middle) come within pad of any of the lines?</summary>
    static bool NearLines(Entity gr, List<(Vector3D A, Vector3D B)> lines, double pad)
    {
        if (!gr.Data.TryGet<BoundingBoxData>(out var bb) || bb.BoundingBox.Size == Vector3.Zero) return true;
        var mid = CubeGridCoords.LocalToWorld((bb.BoundingBox.Min + bb.BoundingBox.Max) * 0.5f, gr.Data.GetWorldTransform());
        double rad = bb.BoundingBox.Size.Length() * 0.5 + pad;
        foreach (var (a, c) in lines) if (SegDist2(mid, a, c) < rad * rad) return true;
        return false;
    }

    // ================= its pilot's swings ================= The Swing slot (BladeSwing.cs): a left click with it picked
    // swings: the next of its swing clips (in turn, or at random), else the dynamic swing once, toward the cockpit's
    // reticle. A click during a swing holds one more for after it.

    /// <summary>A left click on a blade's Swing slot reached the server (its toolbar ran it on this blade; server thread).</summary>
    internal static void PilotSwingAsk(Entity blade)
    {
        if (blade == null) return;
        double now = ServerClock.Elapsed.TotalSeconds;
        foreach (var b in Bodies)
        {
            if (b.BladeArms == null) continue;
            ArmBlade hit = null;
            foreach (var ba in b.BladeArms) foreach (var x in ba.Blades) if (x.Block == blade) hit = x;
            if (hit == null) continue;
            if (!b.Piloted || b.RigHold) return;   // (only its pilot's click; the rig editor holds it still)
            hit.HeldOff = false;   // (clicked: theirs to swing)
            b.PilotSwingBlades.Add(blade);
            if (now - b.PilotSwingClickAt < 0.1) return;   // (the same click: another blade on the slot)
            b.PilotSwingClickAt = now;
            if (PilotSwingBusy(b, now)) { b.PilotSwingQueued = true; return; }
            PilotSwingStart(b, now);
            return;
        }
        if (!_pilotSwingNoBodySaid) { _pilotSwingNoBodySaid = true; ModLog.Write("grid npcs: a blade's Swing slot was clicked, but the blade isn't on a mech's arm (nothing swings it)"); }
    }
    static bool _pilotSwingNoBodySaid;

    /// <summary>Is its pilot's swing still going: a clip of theirs playing, a dynamic swing asked for or not yet through its slash?</summary>
    static bool PilotSwingBusy(Body b, double now) =>
        (b.MeleePilot && b.MeleeClip != null && now < b.MeleeClipEnd) || b.BladeArms.Any(x => x.PilotAsk || (x.Pilot && x.Phase is 1 or 2));

    /// <summary>Its pilot's swing begins: the next of its swing clips (SwingClipNext), else the dynamic swing on the arm of a
    /// blade they clicked (or its first blade arm), begun by PilotArmTick.</summary>
    static void PilotSwingStart(Body b, double now)
    {
        var rig = RigOf(b);
        string st = SwingClipNext(b, rig, true, out var name, out float rate);
        if (st != null && rig.Clips.TryGetValue(name, out var clip))
        {
            float len = Math.Clamp(clip.Length / MathF.Max(0.1f, rate), 0.3f, 6f);
            b.MeleeClip = st; b.MeleeClipName = name; b.MeleeClipRate = rate; b.MeleeClipAt = now; b.MeleeClipEnd = now + len;
            b.MeleePilot = true;
            foreach (var x in b.BladeArms) { x.Pilot = x.PilotAsk = false; x.Phase = 0; }
            if (!b.PilotSwingSaid) { b.PilotSwingSaid = true; ModLog.Write($"grid npcs: the pilot swings a '{b.Design.Name}''s Energy Blade(s): its {RigStateTitle(st)} clip ('{name}', {len:0.00} s; its swing clips play {(rig.SwingRandom ? "at random" : "in turn")}, one a click)"); }
            return;
        }
        BladeArm pick = null;
        foreach (var x in b.BladeArms)
        {
            if (!x.Leads || b.Detached[x.Arm.Shoulder] || b.Parts[x.Arm.Shoulder].Pivot == null || !x.Blades.Any(y => BladeLive(b, y) && !y.HeldOff)) continue;
            if (pick == null || x.Blades.Any(y => b.PilotSwingBlades.Contains(y.Block))) pick = x;
        }
        if (pick == null)
        {
            if (!b.PilotSwingSaid) { b.PilotSwingSaid = true; ModLog.Write($"grid npcs: the pilot's Swing on a '{b.Design.Name}' does nothing: it has no swing clips, and no arm of its swings a blade (they ride on a gun's or tools' arm)"); }
            return;
        }
        pick.PilotAsk = true;
    }

    /// <summary>
    /// ToolArmsTick, piloted: a blade's own arm swung for its pilot (true: posed here). Their clip swing has the arms
    /// (RigSwingOwn); their dynamic swing is raised from where the arm hangs, down through the reticle's way (its height
    /// kept between 35 degrees down and 15 up, as far out as the middle of the blade) and back down at its side. Else the
    /// tools' way has it (held down at its side).
    /// </summary>
    static bool PilotArmTick(Session server, Body b, BladeArm ba, ArmBlade bl, GunArm arm, WorldTransform at, Quaternion torsoTurn, List<ArmAim> aims, double now, double dt)
    {
        ba.Seen = false;
        bool ok = bl != null && !b.Detached[arm.Shoulder] && b.Parts[arm.Shoulder].Pivot != null && !b.RigHold;
        bool clipOn = b.MeleePilot && b.MeleeClip != null && now < b.MeleeClipEnd;
        if (!ok || !(clipOn || ba.PilotAsk || (ba.Pilot && ba.Phase != 0))) { ba.Phase = 0; ba.Pilot = false; if (!ok) ba.PilotAsk = false; return false; }
        float limpWas = arm.LimpW, bend = 0f;
        Limp(b, arm, false, false, dt);
        if (clipOn)
        {
            arm.LimpW = MathF.Min(1f, limpWas + (float)Math.Max(0, dt) / LimpEase);   // (the clip has its arms: RigSwingOwn)
            ba.Phase = 0; ba.Pilot = ba.PilotAsk = false;
        }
        else
        {
            float side = b.Parts[arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
            var guard = SideDown(b, arm, torsoTurn);
            if (ba.PilotAsk)
            {
                var based = ArmBase(b, arm);
                var s = Vector3.Transform(Vec(b.Parts[arm.Shoulder].Pivot), based);
                var dir = Vector3.Transform(Vector3.Forward, torsoTurn);
                if (b.PilotAim.HasValue)
                {
                    var to = Vector3.Transform((Vector3)(b.PilotAim.Value - at.Position), Quaternion.Inverse(at.Orientation)) - s;
                    if (to.LengthSquared() > 0.01f) dir = Vector3.Normalize(to);
                }
                var (y, p) = SwHp(dir);
                dir = SwWay(y, Math.Clamp(p, -0.6f, 0.26f));
                ba.Through = BladeWay(b, arm, bl, s + dir * (MathF.Max(0.5f, arm.Reach) + bl.Length * 0.5f), SwingBase(b, arm, based, side, 0f), out _, out _);
                ba.PilotAsk = false; ba.Pilot = true; ba.Phase = 1; ba.At = now; ba.From = arm.Aim; ba.Swings++;
                SwingTimes(b, ba, guard, side);
                if (!b.PilotSwingSaid)
                {
                    b.PilotSwingSaid = true;
                    ModLog.Write($"grid npcs: the pilot swings the Energy Blade on a '{b.Design.Name}''s {arm.Name}: the dynamic swing (no swing clips; wind-up {ba.Wind:0.00} s, slash {ba.Cut:0.00} s, back down {ba.Back:0.00} s), one a click");
                }
            }
            var way = SwingWay(ba.From, ba.Through, guard, side, ba.Wind, ba.Cut, ba.Back, (float)(now - ba.At), out bend, out int phase);
            ba.Phase = phase;
            if (phase == 0) ba.Pilot = false;
            arm.Aim = SwingSide(b, arm, way, torsoTurn); arm.Speed = 0f;
        }
        if (arm.LimpW < 1f)
        {
            if (RigFdkAim(b, arm) is ArmAim fdk) aims.Add(fdk);
            else aims.Add(SwingAim(b, arm, bl, arm.Aim, bend));
        }
        foreach (var t in arm.Tools) DriveTool(server, b, arm, t, null, now);
        return true;
    }

    // ================= saves =================
    static readonly List<PowerableBlockComponent> _saveOff = new();
    static bool _saveBladesLogged;

    /// <summary>The world about to be saved: blades the mod switched on for a swing are saved off (a load can't tell them
    /// from the player's own, and one saved on would stay on for good), and switched on again once it is taken.</summary>
    internal static void SaveBladesBegin()
    {
        _saveOff.Clear();
        if (Environment.CurrentManagedThreadId != _serverThread) return;
        foreach (var b in Bodies)
        {
            if (b.BladeArms == null) continue;
            foreach (var ba in b.BladeArms)
                foreach (var bl in ba.Blades)
                {
                    if (!bl.ModOn || !Live(bl.Block)) continue;
                    try { if (Find<PowerableBlockComponent>(bl.Block) is { } pb && pb.Enabled) { pb.Enabled = false; _saveOff.Add(pb); } } catch { }
                }
        }
        if (_saveOff.Count > 0 && !_saveBladesLogged)
        {
            _saveBladesLogged = true;
            ModLog.Write($"grid npcs: the world is saved mid-swing: {_saveOff.Count} Energy Blade(s) the mod switched on are saved off, then switched on again");
        }
    }

    internal static void SaveBladesEnd()
    {
        foreach (var pb in _saveOff) { try { pb.Enabled = true; } catch { } }
        _saveOff.Clear();
    }

    // ================= the player's swing clips =================
    /// <summary>
    /// UpdateRig, last: the swing clip playing (MeleeArmTick began it) sampled for RigSwingOwn, played once at its state's
    /// speed, eased in over a tenth of a second; once through, its last pose held as it fades out (ClipOut) while the arms
    /// ease back on guard. Only its blade arms are played (the rest of the body as it was).
    /// </summary>
    static void RigSwingStep(Body b, Rig rig, RigNow rn, double now)
    {
        RigClip clip = null;
        if (b.MeleeClip == null || rig == null || rn.All || rn.Keys == null || !rig.Clips.TryGetValue(b.MeleeClipName ?? "", out clip) || clip == null || clip.T.Count == 0)
        {
            rn.SwingW = null;
            return;
        }
        int n = b.Parts.Length;
        if (rn.SwingW == null || rn.SwingW.Length != n) { rn.SwingA = new float[n]; rn.SwingW = new float[n]; rn.SwingR = new Vector3[n]; }
        float len = MathF.Max(0.05f, clip.Length);
        float t = (float)Math.Clamp((now - b.MeleeClipAt) * b.MeleeClipRate, 0.0, len - 1e-3);
        float w = SwEase((float)((now - b.MeleeClipAt) / 0.12));
        if (now > b.MeleeClipEnd) w *= 1f - SwEase((float)((now - b.MeleeClipEnd) / ClipOut));
        // only the arms that swing a blade (each from the hinge piece it hangs from out to its hand): the rest of the body
        // walks, runs, flies and aims on as it was, and the clip's whole-body channels aren't played
        var swung = new HashSet<int>();
        foreach (var ba in b.BladeArms)
        {
            if (!ba.Leads || b.Detached[ba.Arm.Shoulder]) continue;
            swung.Add(ba.Arm.Shoulder);
            foreach (int k in ba.Arm.Chain) swung.Add(k);
            if (ba.Arm.Joints != null) foreach (int k in ba.Arm.Joints) swung.Add(k);
        }
        for (int i = 0; i < n && i < rn.Keys.Length; i++)
        {
            rn.SwingW[i] = 0f;
            if (!swung.Contains(i) || !RigPosable(b.Parts[i]) || !clip.Ch.TryGetValue(rn.Keys[i], out var ch)) continue;
            float a = RigSample(clip, ch, t, RigRound(b, i));
            rn.SwingA[i] = clip.Free || b.RigMin == null || i >= b.RigMin.Length ? a : Math.Clamp(a, b.RigMin[i], b.RigMax[i]);
            rn.SwingR[i] = RigResAt(clip, rn.Keys[i], t);
            rn.SwingW[i] = w;
        }
    }

    /// <summary>PoseM, after RigOwn: a part the swing clip drives (not an aiming arm's: that one aims) turned as the clip has
    /// it, over whatever the body does (a head looking somewhere stays the look's, as RigOwn has it).</summary>
    static Matrix RigSwingOwn(RigNow rn, int i, PartRec part, Matrix own, bool aimed)
    {
        var w = rn.SwingW;
        if (w == null || i >= w.Length || aimed || rn.All || part.Parent < 0 || !RigPosable(part)) return own;
        float k = w[i];
        if (k <= 0f) return own;
        if (part.Limb == "head" && !rn.HeadCustom)
        {
            float d = rn.HeadDynW * rn.HeadDynW * (3f - 2f * rn.HeadDynW);
            k *= 1f - d;
            if (k <= 0.001f) return own;
        }
        var custom = part.Slides ? RigSlideM(part, rn.SwingA[i]) : RigJointM(Vec(part.Pivot), Vector3.Normalize(Vec(part.JointAxis ?? part.Axis)), rn.SwingA[i], rn.SwingR[i]);
        return k >= 0.999f ? custom : BlendPose(own, custom, k);
    }

    /// <summary>
    /// "Custom: from dynamic" on a swing state (RigCapture): the dynamic swing as keys, played once, from on guard back to on
    /// guard, its blade arms swung down through a target straight ahead (as far out as the middle of their blades), the same
    /// swing for each swing state. Null: no arm of its swings a blade.
    /// </summary>
    static Matrix[][] RigSwingPoses(Body b, int keys, AnimFrame live, string state, RigClip clip)
    {
        var arms = b.BladeArms.Where(x => x.Leads && !b.Detached[x.Arm.Shoulder] && b.Parts[x.Arm.Shoulder].Pivot != null && x.Blades.Any(y => BladeLive(b, y))).ToList();
        if (arms.Count == 0 || keys < 2) return null;
        var free = PoseM(b.Parts, b.RestM, b.Sign, 0, 0, 0, 0, null, 0, live, null, 0, b.WaistAt, b.Boundary, null);
        var plans = new List<(BladeArm Ba, ArmBlade Bl, BladeArm Plan, Vector3 Guard, float Side)>();
        float total = 0f;
        foreach (var ba in arms)
        {
            var bl = ba.Blades.First(y => BladeLive(b, y));
            int up = b.Parts[ba.Arm.Shoulder].Parent;
            var based = up >= 0 && up < free.Length ? Matrix.Invert(b.RestM[up]) * free[up] : Matrix.Identity;
            var s = Vector3.Transform(Vec(b.Parts[ba.Arm.Shoulder].Pivot), based);
            var through = BladeWay(b, ba.Arm, bl, s + Vector3.Forward * (ba.Arm.Reach + bl.Length * 0.5f), based, out _, out _);
            float side = b.Parts[ba.Arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
            var guard = KeepToSide(SwTip(through, GuardTip), b.Parts[ba.Arm.Shoulder].Pivot[0]);
            var plan = new BladeArm { Arm = ba.Arm, Through = through, From = guard };
            SwingTimes(b, plan, guard, side);
            plans.Add((ba, bl, plan, guard, side));
            total = MathF.Max(total, plan.Wind + plan.Cut + plan.Back);
        }
        clip.Loop = false; clip.Length = MathF.Max(0.3f, MathF.Round(total * 100f) / 100f);
        var poses = new Matrix[keys][];
        for (int k = 0; k < keys; k++)
        {
            float t = clip.Length * k / (keys - 1);
            var aims = new List<ArmAim>();
            foreach (var (ba, bl, plan, guard, side) in plans)
            {
                var way = SwingWay(guard, plan.Through, guard, side, plan.Wind, plan.Cut, plan.Back, t, out float bend, out _);
                aims.Add(SwingAim(b, ba.Arm, bl, SwingSide(b, ba.Arm, way, Quaternion.Identity), bend));
            }
            poses[k] = PoseM(b.Parts, b.RestM, b.Sign, 0, 0, 0, 0, aims, 0, live, null, 0, b.WaistAt, b.Boundary, null);
        }
        return poses;
    }
}
