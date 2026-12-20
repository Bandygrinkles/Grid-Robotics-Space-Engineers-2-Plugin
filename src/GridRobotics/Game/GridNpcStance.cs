using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The puppet's standing pose. The blueprint's joints don't set it: each thigh points as the puppet's own thigh bone does
/// in its rest pose (the NPC's skeleton: the walk turns each part from there, so a limb built pointing elsewhere was
/// animated wrong; straight down until a puppet has been seen, kept in npcs/puppet_stance.json after), shins straight down,
/// the part carrying the foot square on the ground (its sole flat, under its hip), feet flat, arms hanging, head up, hip
/// and shoulder rotators turned so their hinge swings forward and back. Each joint turns only about its own axis (a hinge
/// can't do more), parents first. Joints the puppet has no bone for (a part riding along, not a shoulder or hips) stay as
/// built. Off: tuning grid_npc_puppet_stance=false (joints as kept on their hinges, else as they lie).
/// </summary>
public static partial class GridNpc
{
    static bool PuppetStanceOn => Tuning.B("grid_npc_puppet_stance", true);

    // ---- the puppet's leg bones at rest (model space = the design frame: Y up, -Z forward, +X its right) ----
    public sealed class PuppetBindDirs { public float[] ThighL, ShinL, ThighR, ShinR; }
    static volatile PuppetBindDirs _bind;
    static string BindFile => Path.Combine(Dir, "puppet_stance.json");

    /// <summary>Plugin start: the puppet's leg directions seen before (else straight down until one is seen).</summary>
    static void LoadPuppetBind()
    {
        try { if (File.Exists(BindFile)) _bind = Sane(JsonSerializer.Deserialize<PuppetBindDirs>(File.ReadAllText(BindFile), Json)); }
        catch (Exception e) { ModLog.Error("grid npcs: the puppet's standing pose file", e); }
    }

    static PuppetBindDirs Sane(PuppetBindDirs b) =>
        b?.ThighL?.Length == 3 && b.ShinL?.Length == 3 && b.ThighR?.Length == 3 && b.ShinR?.Length == 3 &&
        new[] { b.ThighL, b.ShinL, b.ThighR, b.ShinR }.All(v => v[1] < -0.7f) ? b : null;   // (legs pointing down, or not used)

    /// <summary>Client: a puppet's skeleton read (MakeSkel): its legs' rest directions, from its bones' rest places (abs:
    /// every bone's model-space rest transform), kept for every design read after (and in the file).</summary>
    static void NotePuppetBind(Keen.VRage.Animation.Client.Resources.Skeleton sk, Matrix[] abs)
    {
        try
        {
            Vector3? At(string bone) { var b = sk.TryGetBone(bone); return b.HasValue ? abs[b.Value.Index].Translation : null; }
            float[] Dir(Vector3? a, Vector3? b) => a.HasValue && b.HasValue && (b.Value - a.Value).Length() > 0.05f ? V(Vector3.Normalize(b.Value - a.Value)) : null;
            var nb = Sane(new PuppetBindDirs
            {
                ThighL = Dir(At("Hip_L"), At("Knee_L")), ShinL = Dir(At("Knee_L"), At("Ankle_L")),
                ThighR = Dir(At("Hip_R"), At("Knee_R")), ShinR = Dir(At("Knee_R"), At("Ankle_R")),
            });
            if (nb == null) { ModLog.Write("grid npcs: the puppet's legs don't point down at rest: mechs stand with theirs straight down"); return; }
            var old = _bind;
            static string F3(float[] v) => $"({v[0]:0.00}, {v[1]:0.00}, {v[2]:0.00})";
            bool same = old != null && new[] { (old.ThighL, nb.ThighL), (old.ShinL, nb.ShinL), (old.ThighR, nb.ThighR), (old.ShinR, nb.ShinR) }
                .All(t => Vector3.Dot(Vec(t.Item1), Vec(t.Item2)) > 0.9999f);
            _bind = nb;
            if (same) return;
            File.WriteAllText(BindFile, JsonSerializer.Serialize(nb, Json));
            ModLog.Write($"grid npcs: the puppet's legs at rest: thighs {F3(nb.ThighL)} / {F3(nb.ThighR)}, shins {F3(nb.ShinL)} / {F3(nb.ShinR)}: mechs stand on theirs so (designs read from now on)");
        }
        catch (Exception e) { ModLog.Error("grid npcs: the puppet's standing pose", e); }
    }

    /// <summary>Where a leg segment points standing: a thigh as the puppet's thigh bone (its side by where it hangs, as the
    /// walk picks its bone: Retarget), else straight down. (Not the puppet's shin: it slopes back 10 deg, over a foot that
    /// reaches forward from its ankle; a mech's shin carrying its foot stood with its feet 0.5 m behind its hips, soles
    /// tipped, leaning forward. The walk turns it from there the same.)</summary>
    static Vector3 LegRest(PartRec p)
    {
        var b = _bind;
        if (b == null || p.Pivot == null || p.Depth != 1) return -Vector3.Up;
        return Vector3.Normalize(Vec(p.Pivot[0] > 0 ? b.ThighR : b.ThighL));
    }

    /// <summary>
    /// The turn about a part's joint (ax) that stands its grid square, one of its own axes upright (a sole built flat lies
    /// flat), the one nearest `near` within `within` radians; else `near`.
    /// </summary>
    static float SquareTurn(PartRec p, Vector3 ax, float near, float within)
    {
        var r = Rest(p); r.Translation = Vector3.Zero;
        var upP = Vector3.Up - ax * Vector3.Dot(Vector3.Up, ax);
        if (upP.LengthSquared() < 1e-4f) return near;   // (its joint upright: no turn tips it)
        upP = Vector3.Normalize(upP);
        float result = near, bestD = within;
        foreach (var g0 in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            foreach (var sgn in new[] { 1f, -1f })
            {
                var g = Vector3.TransformNormal(g0 * sgn, r);
                var gp = g - ax * Vector3.Dot(g, ax);
                if (gp.LengthSquared() < 0.5f) continue;   // (along its joint: no turn stands it up)
                gp = Vector3.Normalize(gp);
                float a = MathF.Atan2(Vector3.Dot(ax, Vector3.Cross(gp, upP)), Vector3.Dot(gp, upP));
                float dd = MathF.Abs(Wrap(a - near));
                if (dd < bestD) { bestD = dd; result = Wrap(a); }
            }
        return result;
    }

    /// <summary>
    /// The body square with its torso: the design's frame came from its cockpit, and a cockpit on the head sits on the
    /// head's joint, whose slack or tilt rolled the whole body. Up is the torso grid's own axis nearest its
    /// shoulders-over-hips line (the joints on the torso carrying arms and head over those carrying legs; else nearest the
    /// cockpit's up), forward the torso axis across it nearest the cockpit's forward: the whole design is turned so (a
    /// cockpit on the torso itself: no turn). True: it was turned.
    /// </summary>
    static bool SquareToTorso(Design d, string npcName, bool quiet)
    {
        if (!PuppetStanceOn || d.Parts.Count == 0) return false;
        // (its cockpit on the torso itself: its frame is the torso's already.)
        if (d.Parts[0].Blocks.Any(b => b.Seat)) return false;
        var r0 = Rest(d.Parts[0]); r0.Translation = Vector3.Zero;
        var axes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }.Select(a => Vector3.Normalize(Vector3.TransformNormal(a, r0)))
            .SelectMany(a => new[] { a, -a }).ToArray();
        // its shoulders over its hips
        var upRef = Vector3.Up;
        if (d.Parts.Count >= 3)
        {
            var legsBelow = LegsBelow(d);
            Vector3 lo = Vector3.Zero, hi = Vector3.Zero; int nl = 0, nh = 0;
            for (int i = 1; i < d.Parts.Count; i++)
            {
                var p = d.Parts[i];
                if (p.Parent != 0 || p.Pivot == null) continue;
                if (legsBelow[i]) { lo += Vec(p.Pivot); nl++; }
                else if (Below(d, i).Any(k => d.Parts[k].Limb == "arm" || d.Parts[k].Limb == "head")) { hi += Vec(p.Pivot); nh++; }
            }
            if (nl > 0 && nh > 0 && (hi / nh - lo / nl).Length() > 0.3f) upRef = Vector3.Normalize(hi / nh - lo / nl);
        }
        var up = axes.OrderByDescending(a => Vector3.Dot(a, upRef)).First();
        var fRef = Vector3.Forward - up * Vector3.Dot(Vector3.Forward, up);
        if (fRef.LengthSquared() < 1e-4f) fRef = Vector3.Cross(up, Vector3.Right);
        var fwd = axes.Where(a => MathF.Abs(Vector3.Dot(a, up)) < 0.5f).OrderByDescending(a => Vector3.Dot(a, fRef)).First();
        // the turn taking (fwd, up) onto (forward, up): whichever way round the library builds it
        var q = Quaternion.CreateFromForwardUp(fwd, up);
        Matrix m = Matrix.CreateFromQuaternion(Quaternion.Inverse(q));
        float Fit(Matrix x) => Vector3.Dot(Vector3.TransformNormal(up, x), Vector3.Up) + Vector3.Dot(Vector3.TransformNormal(fwd, x), Vector3.Forward);
        var mq = Matrix.CreateFromQuaternion(q);
        if (Fit(mq) > Fit(m)) m = mq;
        if (Fit(m) < 1.99f) return false;   // (neither: leave it)
        float deg = MathF.Acos(Math.Clamp(Vector3.Dot(up, Vector3.Up), -1f, 1f)) * 180f / MathF.PI;
        // (never stood on end when its legs stand under it already: a body built level, its legs below it, a spider's or a
        // walker's, is upright as it is)
        if (deg > 45f && LegsUnder(d))
        {
            if (!quiet && FacingLogged.Add($"{npcName}|level"))
                ModLog.Write($"grid npcs: '{npcName}': its legs stand under it: left level as built (its torso's axes said up was {deg:0} deg off)");
            return false;
        }
        float turnDeg = MathF.Acos(Math.Clamp((m.M11 + m.M22 + m.M33 - 1f) * 0.5f, -1f, 1f)) * 180f / MathF.PI;
        if (turnDeg < 0.3f) return false;
        var at = Vec(d.Parts[0].RestP);
        var turn = Matrix.CreateTranslation(-at) * m * Matrix.CreateTranslation(at);
        foreach (var p in d.Parts)
        {
            var mm = Rest(p) * turn;
            p.RestP = V(mm.Translation);
            p.RestQ = Q(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(mm)));
            if (p.Pivot != null) p.Pivot = V(Vector3.Transform(Vec(p.Pivot), turn));
            if (p.Axis != null) p.Axis = V(Vector3.Normalize(Vector3.TransformNormal(Vec(p.Axis), turn)));
        }
        if (!quiet && FacingLogged.Add($"{npcName}|square|{turnDeg:0}"))
            ModLog.Write($"grid npcs: '{npcName}': stood square with its torso (its frame was {turnDeg:0.0} deg off it, {deg:0.0} deg of that a lean; the cockpit's part is on a joint)");
        return true;
    }

    /// <summary>Every joint turned to the puppet's standing pose (see the class). allJoints: a design read back from its
    /// file (which joints are pistons isn't kept: every jointed part counts as turning).</summary>
    static void PuppetStance(Design d, string npcName, bool quiet, bool allJoints = false)
    {
        if (!PuppetStanceOn || d.Parts.Count < 2) return;
        int n = d.Parts.Count;
        var legsBelow = LegsBelow(d);
        int turned = 0; float most = 0;
        for (int i = 1; i < n; i++)
        {
            var p = d.Parts[i];
            if (p.Parent < 0 || p.Pivot == null || p.Axis == null || (!p.PivotFull && !allJoints)) continue;
            if (p.Slides) continue;   // (a piston's part: a sliding joint doesn't turn)
            var piv = Vec(p.Pivot);
            var ax = Vec(p.Axis);
            if (ax.LengthSquared() < 1e-6f) continue;
            ax = Vector3.Normalize(ax);
            var kids = Enumerable.Range(i + 1, n - i - 1).Where(k => d.Parts[k].Parent == i).ToList();
            Func<float, float> score = null;

            if (p.Twist)
            {
                // a hip or shoulder rotator (a wrist's roll): its hinge below swings forward and back (its axis across the body).
                // (A waist's turn or a neck's: as AlignTorso and the facing set them)
                if (p.Limb != "leg" && p.Limb != "arm") continue;
                var kidAxes = kids.Where(k => d.Parts[k].Axis != null && !d.Parts[k].Twist).Select(k => Vector3.Normalize(Vec(d.Parts[k].Axis))).ToList();
                if (kidAxes.Count == 0) continue;
                score = a => kidAxes.Sum(k => MathF.Abs(Turned(k, ax, a).X));
            }
            else if (p.Limb == "leg" && p.Depth >= 3)
            {
                // a foot: flat (its blocks spread least up and down), under its ankle, not upside down
                var pts = Below(d, i).SelectMany(k => Points(d.Parts[k]).Select(v => Vector3.Transform(v, Rest(d.Parts[k])))).Select(v => v - piv).ToList();
                if (pts.Count == 0) continue;
                score = a =>
                {
                    float lo = float.MaxValue, hi = float.MinValue, sum = 0;
                    foreach (var v in pts) { float y = Turned(v, ax, a).Y; lo = MathF.Min(lo, y); hi = MathF.Max(hi, y); sum += y; }
                    return -(hi - lo) - 0.5f * sum / pts.Count;
                };
            }
            else if (p.Limb.Length == 0 && !legsBelow[i] && kids.Any(k => d.Parts[k].Limb == "arm" && d.Parts[k].Axis != null))
            {
                // a shoulder piece riding along (an arm hangs from it): turned so the arm's hinge lies level (it swings the
                // arm down to the body's side)
                var armAxes = kids.Where(k => d.Parts[k].Limb == "arm" && d.Parts[k].Axis != null).Select(k => Vector3.Normalize(Vec(d.Parts[k].Axis))).ToList();
                score = a => armAxes.Sum(k => 1f - MathF.Abs(Turned(k, ax, a).Y));
            }
            else
            {
                // a leg or an arm hangs straight down (a hips grid carrying legs too); a head stands up
                Vector3 want;
                if (p.Limb == "leg") want = LegRest(p);
                else if (p.Limb == "arm" || (p.Limb.Length == 0 && legsBelow[i])) want = -Vector3.Up;
                else if (p.Limb == "head") want = Vector3.Up;
                else continue;   // (a part riding along: as its joint keeps it)
                var same = kids.Where(k => p.Limb.Length > 0 ? d.Parts[k].Limb == p.Limb && d.Parts[k].Side == p.Side : legsBelow[k]).ToList();
                Vector3 end;
                if (same.Count > 0) end = same.Aggregate(Vector3.Zero, (s, k) => s + Vec(d.Parts[k].Pivot ?? d.Parts[k].RestP)) / same.Count;
                else
                {
                    var own = Points(p).Select(v => Vector3.Transform(v, Rest(p))).ToList();
                    if (own.Count == 0) continue;
                    end = own.Aggregate(Vector3.Zero, (s, v) => s + v) / own.Count;
                }
                var seg = end - piv; seg -= ax * Vector3.Dot(seg, ax);
                var tw = want - ax * Vector3.Dot(want, ax);
                // its axis along that way (it can't point there): an arm's or a leg's segment points forward (a hand's
                // fingers, a foot's toes; never as the blueprint left it); a leg's top on a joint turning about the
                // vertical (a spider's hip) reaches straight out to its own side
                if (tw.Length() < 0.05f && (p.Limb == "arm" || p.Limb == "leg"))
                {
                    want = p.Limb == "leg" && p.Depth == 1 ? new Vector3(p.Side == "left" ? -1f : 1f, 0f, 0f) : Vector3.Forward;
                    tw = want - ax * Vector3.Dot(want, ax);
                }
                if (seg.Length() < 0.05f || tw.Length() < 0.05f) continue;
                seg = Vector3.Normalize(seg);
                score = a => Vector3.Dot(Turned(seg, ax, a), want);
            }

            float best = BestTurn(score);
            // a leg's last part (its foot on it, or itself the foot's ankle part with no foot below): square on the ground,
            // the sole flat as built, the nearest such turn to the one found
            if (p.Limb == "leg" && p.Depth <= 2 && !kids.Any(k => d.Parts[k].Limb == "leg"))
                best = SquareTurn(p, ax, best, 20f * MathF.PI / 180f);
            if (MathF.Abs(best) < 1f * MathF.PI / 180f) continue;
            TurnPart(d, i, best);
            turned++; most = MathF.Max(most, MathF.Abs(best));
        }
        if (turned > 0 && !quiet && FacingLogged.Add($"{npcName}|stance|{turned}"))
            ModLog.Write($"grid npcs: '{npcName}': stood as the puppet stands ({turned} joint(s) turned, up to {most * 180 / MathF.PI:0} deg: legs and arms hanging, feet flat, head up)");
    }

    /// <summary>The best turn for a score: tried all round, then finer about the best; the smallest turn among equals
    /// (penalty: what each radian of turn costs).</summary>
    static float BestTurn(Func<float, float> score, float penalty = 0.02f)
    {
        float best = 0, bestS = score(0);
        for (int s = 1; s < 144; s++)
        {
            float a = Wrap(s * 2f * MathF.PI / 144f);
            float v = score(a) - penalty * MathF.Abs(a);
            if (v > bestS + 1e-4f) { bestS = v; best = a; }
        }
        for (float step = 2f * MathF.PI / 288f; step > 1e-3f; step *= 0.5f)
            foreach (var a in new[] { best - step, best + step })
            {
                float v = score(a) - penalty * MathF.Abs(a);
                if (v > bestS) { bestS = v; best = a; }
            }
        return best;
    }

    /// <summary>
    /// The head holding the cockpit looks straight ahead, as the puppet's does: turned on its neck (the nearest joint up
    /// the head that turns about the vertical) until the cockpit faces the body's front. Squared to its torso, a head
    /// left turned on its neck (as blueprinted, or flailing when powered down) kept that turn, and the pilot's view
    /// looked that far off where the body faces (SB23's cockpit sat 24.5 deg to the right).
    /// </summary>
    static void HeadToFront(Design d, string npcName, bool quiet)
    {
        if (!PuppetStanceOn || d.Parts.Count < 2) return;
        int sp = -1; BlockRec seat = null;
        for (int i = 0; i < d.Parts.Count && seat == null; i++)
            foreach (var bl in d.Parts[i].Blocks)
                if (bl.Seat && bl.Q != null) { sp = i; seat = bl; break; }
        if (seat == null || sp <= 0) return;   // (none, or on the torso: the torso is the front)
        int neck = sp;
        while (neck > 0)
        {
            var p = d.Parts[neck];
            if (p.Axis != null && p.Pivot != null && !p.Slides && MathF.Abs(Vector3.Normalize(Vec(p.Axis)).Y) > 0.8f) break;   // (a neck that turns, never a piston)
            neck = p.Parent;
            if (neck <= 0 || d.Parts[neck].Limb != "head") return;   // (no neck turning about the vertical on its head)
        }
        if (neck <= 0) return;
        var ax = Vector3.Normalize(Vec(d.Parts[neck].Axis));
        var f0 = Vector3.TransformNormal(Vector3.Transform(Vector3.Forward, Quat(seat.Q)), Rest(d.Parts[sp]));
        float Flat(float a)
        {
            var t = Turned(f0, ax, a); t.Y = 0;
            return t.LengthSquared() > 1e-6f ? Vector3.Dot(Vector3.Normalize(t), Vector3.Forward) : -1f;
        }
        float best = BestTurn(Flat, 0.0005f);   // (exact: a smallest-turn bias would leave the view off by a degree)
        if (MathF.Abs(best) < 1f * MathF.PI / 180f) return;
        TurnPart(d, neck, best);
        if (!quiet && FacingLogged.Add($"{npcName}|headfront|{best * 180 / MathF.PI:0}"))
            ModLog.Write($"grid npcs: '{npcName}': its head (the cockpit) turned {best * 180 / MathF.PI:0} deg on its neck to look straight ahead (the pilot's view down the body's front)");
    }

    /// <summary>A direction turned about a unit axis (as TurnPart turns a part).</summary>
    static Vector3 Turned(Vector3 v, Vector3 axis, float angle) => Vector3.TransformNormal(v, Matrix.CreateFromAxisAngle(axis, angle));

    /// <summary>A part and every part joined below it.</summary>
    static IEnumerable<int> Below(Design d, int part)
    {
        for (int i = part; i < d.Parts.Count; i++)
            for (int k = i; k >= 0; k = d.Parts[k].Parent)
                if (k == part) { yield return i; break; }
    }

    /// <summary>Which parts carry a leg (are one, or have one below them).</summary>
    /// <summary>Do its legs stand under it: the joints its legs hang from below its torso's middle, their feet lower still?</summary>
    static bool LegsUnder(Design d)
    {
        if (d.Parts.Count < 2 || d.Parts[0].RestP == null) return false;
        float cy = Vec(d.Parts[0].RestP).Y, sum = 0f; int n = 0;
        for (int i = 1; i < d.Parts.Count; i++)
            if (d.Parts[i].Parent == 0 && d.Parts[i].Limb == "leg" && d.Parts[i].Pivot != null) { sum += d.Parts[i].Pivot[1]; n++; }
        return n > 0 && sum / n < cy;
    }

    static bool[] LegsBelow(Design d)
    {
        var r = new bool[d.Parts.Count];
        for (int i = d.Parts.Count - 1; i >= 0; i--)
        {
            if (d.Parts[i].Limb == "leg") r[i] = true;
            int p = d.Parts[i].Parent;
            if (r[i] && p >= 0) r[p] = true;
        }
        r[0] = false;   // (the torso carries everything)
        return r;
    }
}
