using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Mechs with more legs, limbs of any shape.
///  - CapLimbs: each side's legs numbered (the number in their name, "Left Leg2"; else front to back), at most 4 a side;
///    at most one arm a side (the highest shoulder). Any more ride along as built.
///  - LegPlan: a body with two or more legs on a side walks on its own gait, not its NPC's two legs. Neighbouring legs
///    take turns (L1 R2 L3 R4 together, then R1 L2 R3 L4). Each hip swings its leg forward and back about the axis that
///    moves it most (StrideAxes); the foot is lifted on the way forward by its knee folding back (a leg hanging down) or
///    by its hip raising the leg (a leg reaching out); its foot is kept level. Before it walks every pair of legs is
///    stepped through a whole cycle and the swing kept short of where any of their blocks would meet (if taking turns
///    can't swing far, a side's legs step one after another back to front, or together, whichever strides furthest).
///    Its steps are as long as that swing reaches: more of them, the faster it goes.
/// </summary>
public static partial class GridNpc
{
    const int MaxLegsASide = 4;
    const float AmpTop = 1.8f;           // the walk's widest swing (Stride's)
    const int ClearSamples = 24;         // poses tried through one cycle, looking for legs meeting
    const float ClearGrow = 0.04f;       // m: each block's box this much bigger (legs kept ~8 cm apart)
    static readonly Regex LegNumberRx = new(@"leg\s*#?\s*([1-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The leg number in a grid's name ("Left Leg2", "Right Leg 3"), else 0.</summary>
    static int LegNumberOf(string grid)
    {
        var m = LegNumberRx.Match(grid ?? "");
        return m.Success ? m.Groups[1].Value[0] - '0' : 0;
    }

    /// <summary>Is the part numbered as a different leg than the part it hangs from (AssignRoles: a leg of its own)?</summary>
    static bool OtherLeg(PartRec p, PartRec parent)
    {
        int a = LegNumberOf(p.Grid), b = LegNumberOf(parent.Grid);
        return a > 0 && b > 0 && a != b;
    }

    /// <summary>Each part's limb top (the first part of its leg or arm: the hip or the hip rotator over it, the shoulder);
    /// -1 for parts on no limb. A leg part that starts again at depth 1 under another leg part is a leg of its own.</summary>
    static int[] LimbRoots(IList<PartRec> parts)
    {
        var root = new int[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            root[i] = -1;
            var p = parts[i];
            if (p.Limb != "leg" && p.Limb != "arm") continue;
            int r = i;
            for (int guard = 0; guard < 64; guard++)
            {
                int up = parts[r].Parent;
                if (up < 0) break;
                var q = parts[up];
                if (q.Limb != p.Limb || q.Side != parts[r].Side) break;
                if (parts[r].Depth == 1 && !q.Twist) break;   // (numbered a leg of its own: its depth started again)
                r = up;
            }
            root[i] = r;
        }
        return root;
    }

    /// <summary>Is part k the part top or under it?</summary>
    static bool Under(IList<PartRec> parts, int k, int top)
    {
        for (int guard = 0; k >= 0 && guard < 64; k = parts[k].Parent, guard++)
            if (k == top) return true;
        return false;
    }

    /// <summary>
    /// Each side's legs numbered and kept to four, its arms to one (see the class): the rest of a side's limbs ride along as
    /// built. Run after AssignRoles (and on a design read back: older designs kept every limb).
    /// </summary>
    static void CapLimbs(Design d)
    {
        var parts = d.Parts;
        if (parts == null || parts.Count < 2) return;
        var root = LimbRoots(parts);
        foreach (var p in parts) p.LegNo = 0;
        var said = new List<string>();
        void Drop(int r, string what)
        {
            for (int i = 0; i < parts.Count; i++)
                if (root[i] == r) { parts[i].Limb = ""; parts[i].Side = ""; parts[i].Depth = 0; parts[i].LegNo = 0; }
            said.Add($"{what} ({(parts[r].Grid.Length > 0 ? parts[r].Grid : $"part {r}")}) rides along");
        }
        float PivotOf(int r, int axis, int depth)
        {
            for (int k = r; k < parts.Count; k++)
                if (root[k] == r && parts[k].Depth == depth && parts[k].Pivot != null) return parts[k].Pivot[axis];
            return parts[r].Pivot != null ? parts[r].Pivot[axis] : 0f;
        }
        var legsSaid = new List<string>();
        foreach (var side in new[] { "left", "right", "" })
        {
            // its legs: front to back (-Z ahead), each numbered as its name says (else the lowest number free), four kept
            var legs = Enumerable.Range(0, parts.Count).Where(i => root[i] == i && parts[i].Limb == "leg" && parts[i].Side == side)
                .OrderBy(r => PivotOf(r, 2, 1)).ToList();
            var number = new Dictionary<int, int>();
            var used = new HashSet<int>();
            foreach (int r in legs)
            {
                int n = 0;
                for (int k = r; k < parts.Count && n == 0; k++) if (root[k] == r) n = LegNumberOf(parts[k].Grid);
                if (n > 0 && used.Add(n)) number[r] = n;
            }
            foreach (int r in legs)
            {
                if (number.ContainsKey(r)) continue;
                int n = 1;
                while (used.Contains(n)) n++;
                used.Add(n); number[r] = n;
            }
            var kept = legs.OrderBy(r => number[r]).ThenBy(r => PivotOf(r, 2, 1)).ToList();
            foreach (int r in kept.Skip(MaxLegsASide)) Drop(r, side.Length > 0 ? $"a {side} leg past {MaxLegsASide}" : $"a leg past {MaxLegsASide}");
            foreach (int r in kept.Take(MaxLegsASide))
                for (int k = 0; k < parts.Count; k++) if (root[k] == r) parts[k].LegNo = number[r];
            if (legs.Count > 0) legsSaid.Add($"{Math.Min(legs.Count, MaxLegsASide)} {(side.Length > 0 ? side : "middle")}");
            // its arms: one a side, the highest shoulder
            var arms = Enumerable.Range(0, parts.Count).Where(i => root[i] == i && parts[i].Limb == "arm" && parts[i].Side == side).ToList();
            if (arms.Count > 1)
            {
                int keep = arms.OrderByDescending(r => PivotOf(r, 1, 1)).ThenBy(r => r).First();
                foreach (int r in arms) if (r != keep) Drop(r, side.Length > 0 ? $"another {side} arm" : "another arm");
            }
        }
        if (said.Count > 0 && FacingLogged.Add($"{d.Name}|limbs|{string.Join(",", said)}"))
            ModLog.Write($"grid npcs: '{d.Name}': at most {MaxLegsASide} legs and one arm a side: {string.Join("; ", said)} (legs {string.Join(", ", legsSaid)})");
    }

    // ================= a body's own gait: two or more legs on a side =================
    /// <summary>A multi-legged body's walk (see the class). Arrays are by part index (a leg's by its top part's).</summary>
    sealed class LegPlan
    {
        public int[] Root;                        // per part: its leg's top part (-1: no leg's)
        public readonly List<int> Legs = new();   // the legs' top parts
        public int[] Hip, Knee, Foot;             // per leg: its hip (depth 1), its knee (folds to lift: -1 none), its foot (kept level: -1 none)
        public float[] Off, Rho, Lift0, SideSign; // its step's place in the cycle; its foot's distance from its hip's swing axis; its lift (radians); which way its side swing goes right
        public bool[] Raise;                      // lifted by its hip raising it (a leg reaching out), not its knee
        public Vector3[] LiftAxis, SideAxis;      // the hip's turn raising it; its turn stepping it aside
        public float Cap = AmpTop, LiftScale = 1f, HipH = 1f, StepCap = float.MaxValue;
        public bool Together;                     // each side's legs step together (taking turns or in a wave, they'd meet)
        public float SideW, SideDir = 1f;         // how far its step is turned aside now (0 ahead .. 1 sideways), to its right (+1) or left
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Matrix[], LegPlan> LegPlans = new();

    sealed partial class Body
    {
        public LegPlan Legs;   // its own gait (two or more legs on a side); null: its NPC's two legs
    }

    /// <summary>A body's own walk when it has two or more legs on a side (null: it walks on its NPC's two legs). parts, restM
    /// and sign as StrideAxes left them (each limb joint's swing axis and which way is forward).</summary>
    static LegPlan MakeLegPlan(IList<PartRec> parts, Matrix[] restM, float[] sign, string name)
    {
        int n = parts.Count;
        var root = LimbRoots(parts);
        var legs = Enumerable.Range(0, n).Where(i => root[i] == i && parts[i].Limb == "leg").ToList();
        if (!legs.GroupBy(r => parts[r].Side).Any(g => g.Count() >= 2)) return null;
        var lp = new LegPlan
        {
            Root = new int[n], Hip = new int[n], Knee = new int[n], Foot = new int[n], Off = new float[n], Rho = new float[n],
            Lift0 = new float[n], SideSign = new float[n], Raise = new bool[n], LiftAxis = new Vector3[n], SideAxis = new Vector3[n],
        };
        Array.Fill(lp.Hip, -1); Array.Fill(lp.Knee, -1); Array.Fill(lp.Foot, -1);
        for (int i = 0; i < n; i++) lp.Root[i] = parts[i].Limb == "leg" ? root[i] : -1;
        lp.HipH = MathF.Max(0.3f, HipHeight(parts));
        Vector3 Pt(int k, Vector3 v) => Vector3.Transform(v, restM[k]);
        int raised = 0, kneed = 0;
        foreach (int r in legs)
        {
            // its hip: its first part that bends (under a hip rotator, the part on its hinge)
            int hip = -1;
            for (int k = r; k < n && hip < 0; k++)
                if (lp.Root[k] == r && parts[k].Depth == 1 && !parts[k].Twist && parts[k].Pivot != null && parts[k].Axis != null) hip = k;
            if (hip < 0) continue;
            var below = Enumerable.Range(hip, n - hip).Where(k => lp.Root[k] == r && Under(parts, k, hip)).ToList();
            // its foot's sole: the lowest point of the leg as it stands
            Vector3 foot = default; float lowY = float.MaxValue; Vector3 c = Vector3.Zero; int cn = 0;
            foreach (int k in below)
                foreach (var v0 in Points(parts[k]))
                {
                    var w = Pt(k, v0);
                    c += w; cn++;
                    if (w.Y < lowY) { lowY = w.Y; foot = w; }
                }
            if (cn == 0) continue;
            c /= cn;
            var pv = Vec(parts[hip].Pivot);
            var v = foot - pv;
            var ax = Vector3.Normalize(Vec(parts[hip].Axis));
            lp.Rho[r] = (v - ax * Vector3.Dot(v, ax)).Length();
            lp.Hip[r] = hip;
            // its knee: the next joint down, if it carries a shin (a third of the way or more to the foot)
            int knee = -1;
            foreach (int k in below)
                if (k != hip && parts[k].Depth == 2 && !parts[k].Twist && parts[k].Pivot != null && parts[k].Axis != null) { knee = k; break; }
            float reachOut = new Vector3(v.X, 0, v.Z).Length();
            bool hangs = reachOut < 0.5f * v.Length();
            bool shin = knee >= 0 && (foot - Vec(parts[knee].Pivot)).Length() > 0.3f * v.Length();
            if (hangs && shin)
            {
                lp.Knee[r] = knee; lp.Lift0[r] = 0.9f; kneed++;   // (folding back as a person's knee does: as the two-legged walk)
            }
            else
            {
                // lifted at the hip: tipped up (reaching out), or swung out to its side (hanging straight, no shin)
                float side = parts[r].Side == "left" ? -1f : 1f;
                Vector3 lax = reachOut > 0.3f * v.Length() ? Vector3.Normalize(Vector3.Cross(new Vector3(v.X, 0, v.Z), Vector3.Up)) : Vector3.Forward;
                float Rise(Vector3 a, float ang) => Vector3.Transform(v, Matrix.CreateFromAxisAngle(a, ang)).Y - v.Y;
                if (reachOut > 0.3f * v.Length()) { if (Rise(lax, 0.2f) < 0) lax = -lax; }
                else if ((Vector3.Transform(v, Matrix.CreateFromAxisAngle(lax, 0.2f)).X - v.X) * side < 0) lax = -lax;
                // as far as lifts its foot a sixth of its drop below the hip (10 cm at least), 0.6 rad at most
                float want = MathF.Max(0.1f, MathF.Max(-v.Y, 0.3f * v.Length()) / 6f), lam = 0.6f;
                for (float t = 0.05f; t <= 0.6f; t += 0.05f) if (Rise(lax, t) >= want) { lam = t; break; }
                lp.Raise[r] = true; lp.LiftAxis[r] = lax; lp.Lift0[r] = lam; raised++;
            }
            // its foot: the first part below its last bending joint (kept level as the leg swings)
            int last = lp.Knee[r] >= 0 ? lp.Knee[r] : hip;
            foreach (int k in below)
                if (parts[k].Parent >= 0 && !parts[k].Twist && parts[k].Pivot != null && parts[k].Axis != null && parts[k].Depth == parts[last].Depth + 1 && Under(parts, k, last))
                { lp.Foot[r] = k; break; }
            // stepping aside: the turn at its hip that moves the leg most to its right (as StrideAxes finds forward)
            var rr = c - pv;
            var sa = Vector3.Cross(rr, Vector3.Right);
            if (sa.LengthSquared() > 0.05f * rr.LengthSquared())
            {
                sa = Vector3.Normalize(sa);
                lp.SideAxis[r] = sa;
                lp.SideSign[r] = Vector3.Transform(v, Matrix.CreateFromAxisAngle(sa, 0.1f)).X - v.X >= 0 ? 1f : -1f;
            }
            lp.Legs.Add(r);
        }
        if (lp.Legs.Count < 2) return null;
        string how = PlanClearance(lp, parts, restM, sign);
        // its steps: no longer than its legs swing (each foot's travel at its widest swing; the shortest of them)
        foreach (int r in lp.Legs)
        {
            if (lp.Rho[r] < 0.05f) continue;
            float th = LegAngle(lp, r, AmpTop);
            lp.StepCap = MathF.Min(lp.StepCap, 2f * lp.Rho[r] * MathF.Sin(th));
        }
        int left = lp.Legs.Count(r => parts[r].Side == "left"), right = lp.Legs.Count(r => parts[r].Side == "right");
        string named = string.Join(" ", lp.Legs.OrderBy(r => parts[r].Side).ThenBy(r => parts[r].LegNo).Select(r => LegName(parts, r)));
        ModLog.Write($"grid npcs: '{name}': {lp.Legs.Count} legs ({left} left, {right} right: {named}) walk on its own gait: {how}; hips swing up to " +
            $"{MathF.Min((float)HipSwing * lp.Cap, 1.3f) * 180f / MathF.PI:0} deg, feet lifted by {(kneed > 0 ? $"{kneed} knee(s)" : "")}{(kneed > 0 && raised > 0 ? " and " : "")}{(raised > 0 ? $"{raised} hip(s) raising the leg" : "")}" +
            $"{(lp.LiftScale < 0.99f ? $" ({lp.LiftScale * 100:0}% of the way: higher, they'd meet)" : "")}, steps up to {(lp.StepCap < 1e6f ? $"{lp.StepCap:0.0} m" : "as long as it likes")}");
        return lp;
    }

    const int StepTurns = 0, StepWave = 1, StepTogether = 2;
    static readonly string[] StepSaid = { "neighbouring legs take turns", "each side's legs step one after another, back to front (a wave)", "each side's legs step together (taking turns, neighbours would meet)" };

    /// <summary>Its legs' steps set, each side's front to back (-Z ahead): taking turns (every other leg), a wave (back to
    /// front, evenly through the cycle) or together; the right side half a cycle after the left.</summary>
    static void SetSteps(LegPlan lp, IList<PartRec> parts, int mode)
    {
        lp.Together = mode == StepTogether;
        foreach (var g in lp.Legs.GroupBy(r => parts[r].Side))
        {
            var ordered = g.OrderBy(r => parts[lp.Hip[r]].Pivot[2]).ToList();
            for (int k = 0; k < ordered.Count; k++)
                lp.Off[ordered[k]] = (g.Key == "right" ? MathF.PI : 0f) + mode switch
                {
                    StepTurns => k % 2 == 1 ? MathF.PI : 0f,
                    StepWave => 2f * MathF.PI * k / ordered.Count,
                    _ => 0f,
                };
        }
    }

    /// <summary>
    /// How far its legs may swing (and lift) without any two meeting: every pair that can reach each other is stepped
    /// through a whole cycle at its widest stride, their blocks as boxes. Taking turns first; together if that strides
    /// clearly further (or legs touch even standing). Returns what it chose, for the log.
    /// </summary>
    static string PlanClearance(LegPlan lp, IList<PartRec> parts, Matrix[] restM, float[] sign)
    {
        int n = parts.Count;
        var boxes = new List<(Vector3 c, Vector3 h)>[n];
        var bound = new (Vector3 c, Vector3 h)[n];
        var legParts = new Dictionary<int, List<int>>();
        foreach (int r in lp.Legs)
        {
            var list = Enumerable.Range(r, n - r).Where(k => lp.Root[k] == r).ToList();
            legParts[r] = list;
            foreach (int k in list)
            {
                boxes[k] = PartBoxes(parts[k]);
                bound[k] = BoundOf(boxes[k]);
            }
        }
        // the pairs that can reach each other: their hips nearer than both legs' reach (from the hip) together
        var reach = new Dictionary<int, float>();
        foreach (int r in lp.Legs)
        {
            var pv = Vec(parts[lp.Hip[r]].Pivot);
            float most = 0f;
            foreach (int k in legParts[r])
                foreach (var (bc, bh) in boxes[k])
                    most = MathF.Max(most, (Vector3.Transform(bc, restM[k]) - pv).Length() + bh.Length());
            reach[r] = most;
        }
        var pairs = new List<(int a, int b)>();
        for (int x = 0; x < lp.Legs.Count; x++)
            for (int y = x + 1; y < lp.Legs.Count; y++)
            {
                int a = lp.Legs[x], b = lp.Legs[y];
                float d = (Vec(parts[lp.Hip[a]].Pivot) - Vec(parts[lp.Hip[b]].Pivot)).Length();
                if (d < reach[a] + reach[b] + 2f * ClearGrow) pairs.Add((a, b));
            }
        var pose = new Matrix[n];
        var delta = new Matrix[n];
        void PoseLegs(double ph)
        {
            foreach (int r in lp.Legs)
                foreach (int k in legParts[r])
                {
                    var own = LegTurn(lp, parts, sign, k, ph, AmpTop);
                    int up = parts[k].Parent;
                    delta[k] = up >= 0 && lp.Root[up] == r ? own * delta[up] : own;
                    pose[k] = restM[k] * delta[k];
                }
        }
        bool Meets(int a, int b)
        {
            foreach (int i in legParts[a])
            {
                if (boxes[i].Count == 0) continue;
                var bi = Place(bound[i], pose[i]);
                foreach (int j in legParts[b])
                {
                    if (boxes[j].Count == 0) continue;
                    if (!Overlap(bi, Place(bound[j], pose[j]))) continue;
                    foreach (var x in boxes[i])
                    {
                        var ox = Place(x, pose[i]);
                        foreach (var y in boxes[j]) if (Overlap(ox, Place(y, pose[j]))) return true;
                    }
                }
            }
            return false;
        }
        var skip = new HashSet<(int, int)>();
        bool Clash(float cap, float lift)
        {
            lp.Cap = cap; lp.LiftScale = lift;
            for (int s = 0; s < ClearSamples; s++)
            {
                PoseLegs(s * 2 * Math.PI / ClearSamples);
                foreach (var pr in pairs) if (!skip.Contains(pr) && Meets(pr.a, pr.b)) return true;
            }
            return false;
        }
        // legs touching standing still (built so): left out, every side's legs stepping together
        lp.Cap = 0f; lp.LiftScale = 0f;
        SetSteps(lp, parts, StepTurns);
        PoseLegs(0);
        foreach (var pr in pairs) if (Meets(pr.a, pr.b)) skip.Add(pr);
        string touching = skip.Count > 0 ? $"{skip.Count} pair(s) of legs touch standing ({string.Join(", ", skip.Select(pr => $"{LegName(parts, pr.Item1)}/{LegName(parts, pr.Item2)}"))}): left as they are" : null;
        (float cap, float lift) Search(int mode)
        {
            SetSteps(lp, parts, mode);
            float lift = 1f;
            if (Clash(0f, 1f))
            {
                float lo = 0f, hi = 1f;
                for (int k = 0; k < 6; k++) { float mid = (lo + hi) * 0.5f; if (Clash(0f, mid)) hi = mid; else lo = mid; }
                lift = lo;
            }
            if (!Clash(AmpTop, lift)) return (AmpTop, lift);
            float a0 = 0f, a1 = AmpTop;
            for (int k = 0; k < 7; k++) { float mid = (a0 + a1) * 0.5f; if (Clash(mid, lift)) a1 = mid; else a0 = mid; }
            return (a0, lift);
        }
        static float Score((float cap, float lift) x) => x.cap * (0.6f + 0.4f * x.lift);
        // taking turns, unless that keeps their swing short: then a wave (three or more a side) or together, if one of those
        // strides clearly further (legs touching standing: together)
        int mode = skip.Count > 0 ? StepTogether : StepTurns;
        (float cap, float lift) pick = Search(mode);
        if (mode == StepTurns && (pick.cap < AmpTop * 0.55f || pick.lift < 0.99f))
        {
            float best = Score(pick);
            if (lp.Legs.GroupBy(r => parts[r].Side).Any(g => g.Count() >= 3))
            {
                var wave = Search(StepWave);
                if (Score(wave) * 0.87f > best) { pick = wave; mode = StepWave; best = Score(wave) * 0.87f; }
            }
            var with = Search(StepTogether);
            if (Score(with) * 0.77f > best) { pick = with; mode = StepTogether; }
        }
        SetSteps(lp, parts, mode);
        lp.Cap = pick.cap >= AmpTop ? AmpTop : pick.cap * 0.92f;   // (a little short of where they'd meet)
        lp.LiftScale = pick.lift;
        string how = StepSaid[mode];
        if (pick.cap < AmpTop) how += ", swing kept short of where legs would meet";
        return touching != null ? $"{how}; {touching}" : how;
    }

    static string LegName(IList<PartRec> parts, int r) => $"{(parts[r].Side.Length > 0 ? char.ToUpperInvariant(parts[r].Side[0]) : 'M')}{(parts[r].LegNo > 0 ? parts[r].LegNo.ToString() : $"p{r}")}";

    /// <summary>A leg's hip swing at its widest now (radians): its foot travelling as far as a two-legged body's of the same
    /// hip height would at this amplitude (Stride's step), no further than its plan lets it.</summary>
    static float LegAngle(LegPlan lp, int r, double amp)
    {
        float th = (float)(HipSwing * Math.Clamp(amp, 0.0, AmpTop));
        float rho = lp.Rho[r];
        if (rho > 0.05f) th = MathF.Asin(MathF.Min(0.95f, lp.HipH / rho * MathF.Sin(th)));
        return MathF.Min(th, (float)HipSwing * lp.Cap);
    }

    /// <summary>A leg's hip turn now (no place): forward and back about its swing axis, turned aside as far as it steps
    /// sideways.</summary>
    static Matrix HipTurn(LegPlan lp, IList<PartRec> parts, float[] sign, int r, double ph, float th)
    {
        int h = lp.Hip[r];
        float s = (float)Math.Sin(ph) * th;
        var turn = Matrix.CreateFromAxisAngle(Vector3.Normalize(Vec(parts[h].Axis)), s * sign[h] * (1f - lp.SideW));
        if (lp.SideW > 1e-3f && lp.SideAxis[r] != Vector3.Zero)
            turn *= Matrix.CreateFromAxisAngle(lp.SideAxis[r], s * lp.SideSign[r] * lp.SideDir * lp.SideW);
        return turn;
    }

    /// <summary>
    /// A multi-legged body's leg part's turn at its joint now (as PoseM's: about its pivot; Identity for the parts its walk
    /// doesn't turn): its hip swinging (and raising it), its knee folding, its foot kept level.
    /// </summary>
    static Matrix LegTurn(LegPlan lp, IList<PartRec> parts, float[] sign, int i, double phase, double amp)
    {
        int r = lp.Root[i];
        var part = parts[i];
        if (r < 0 || lp.Hip[r] < 0 || part.Pivot == null || part.Axis == null || part.Twist) return Matrix.Identity;
        bool hip = i == lp.Hip[r], knee = i == lp.Knee[r], foot = i == lp.Foot[r];
        if (!hip && !knee && !foot) return Matrix.Identity;
        double ph = phase + lp.Off[r];
        float th = LegAngle(lp, r, amp);
        // its foot off the ground on the way forward (cos > 0: the hip swinging forward), as much as it is walking
        float up = (float)(Math.Clamp(amp, 0.0, 1.0) * Math.Max(0.0, Math.Cos(ph))) * lp.LiftScale;
        Matrix hipTurn = HipTurn(lp, parts, sign, r, ph, th);
        if (lp.Raise[r] && up > 0) hipTurn *= Matrix.CreateFromAxisAngle(lp.LiftAxis[r], lp.Lift0[r] * up);
        Matrix KneeTurn() => Matrix.CreateFromAxisAngle(Vector3.Normalize(Vec(parts[lp.Knee[r]].Axis)), -lp.Lift0[r] * up * sign[lp.Knee[r]]);
        Matrix turn;
        if (hip) turn = hipTurn;
        else if (knee) turn = KneeTurn();
        else
        {
            // its foot: turned back about its own joint by as much as the joints above turned it about that way
            var a = Vector3.Normalize(Vec(part.Axis));
            var above = lp.Knee[r] >= 0 && Under(parts, i, lp.Knee[r]) ? KneeTurn() * hipTurn : hipTurn;
            var q = Quaternion.CreateFromRotationMatrix(above);
            float t = 2f * MathF.Atan2(q.X * a.X + q.Y * a.Y + q.Z * a.Z, q.W);
            if (MathF.Abs(t) < 1e-4f) return Matrix.Identity;
            turn = Matrix.CreateFromAxisAngle(a, -t);
        }
        var pv = Vec(part.Pivot);
        return Matrix.CreateTranslation(-pv) * turn * Matrix.CreateTranslation(pv);
    }

    /// <summary>Has it lost its legs (it can't stand)? Every leg on a side gone (any part of a leg off it): with one left
    /// on each side it still walks on them. Until then more than half a side's legs, or of all of them, put it
    /// down.</summary>
    static bool ManyLegsGone(Body b)
    {
        var lp = b.Legs;
        int lost = 0;
        var bySide = new Dictionary<string, (int lost, int all)>();
        foreach (int r in lp.Legs)
        {
            bool gone = false;
            for (int k = r; k < b.Parts.Length && !gone; k++) if (lp.Root[k] == r && b.Detached[k]) gone = true;
            if (gone) lost++;
            var s = b.Parts[r].Side;
            var had = bySide.TryGetValue(s, out var x) ? x : (0, 0);
            bySide[s] = (had.Item1 + (gone ? 1 : 0), had.Item2 + 1);
        }
        return lost >= lp.Legs.Count || bySide.Values.Any(v => v.all > 0 && v.lost >= v.all);
    }

    // ---- no arms to fight with
    /// <summary>Which way its fixed guns off the arms point now, on average (radians about up from the front of `at`, + to
    /// the left): those on its upper body only (turning with its torso on its waist), or all of them. Null: none working, or
    /// they point every way (or straight up or down).</summary>
    static float? GunsWay(Body b, WorldTransform at, bool upper)
    {
        var sum = Vector3.Zero; int n = 0;
        var inv = Quaternion.Inverse(at.Orientation);
        foreach (var g in b.BodyGuns)
        {
            if (b.Detached[g.Part] || (upper && b.Lower != null && g.Part < b.Lower.Length && b.Lower[g.Part])) continue;
            try
            {
                var w = g.Weapon;
                if (!LiveChain(w?.Entity)) continue;
                var pt = w.GetProjectileTransform();
                var f0 = Vector3.Transform(Vector3.Transform(Vector3.Forward, pt.Orientation), Quaternion.Inverse(g.Offset));   // (its barrel's own way)
                var f = Vector3.Transform(Vector3.Transform(f0, w.Entity.Data.GetWorldTransform().Orientation), inv);
                f.Y = 0;
                if (f.LengthSquared() < 0.04f) continue;
                sum += Vector3.Normalize(f); n++;
            }
            catch { }
        }
        if (n == 0 || sum.Length() < 0.3f * n) return null;
        return MathF.Atan2(-sum.X, -sum.Z);
    }

    /// <summary>Has it a fixed gun off its arms or a turret still on it, working?</summary>
    static bool CanFireBody(Body b)
    {
        foreach (var g in b.BodyGuns) if (!b.Detached[g.Part] && LiveChain(g.Weapon?.Entity)) return true;
        foreach (var (blk, part) in b.Turrets) if (!b.Detached[part] && Live(blk)) return true;
        return false;
    }

    // ---- blocks as boxes (a part's grid space), placed and tested for meeting ----
    /// <summary>A part's blocks as boxes (centre, half size) in its grid's space; many blocks: as voxels about an eighth of
    /// its size (0.5 m at least), each row's runs merged.</summary>
    static List<(Vector3 c, Vector3 h)> PartBoxes(PartRec p)
    {
        var half = new Vector3(CubeGridCoords.HALF_CELL_SIZE);
        Vector3 Cell(int[] a) => CubeGridCoords.GridToLocal(new Vector3I(a[0], a[1], a[2]));
        var raw = new List<(Vector3 lo, Vector3 hi)>();
        foreach (var b in p.Blocks)
            raw.Add(b.Min != null && b.Max != null ? (Cell(b.Min) - half, Cell(b.Max) + half) : (Vec(b.P) - half, Vec(b.P) + half));
        if (p.Armor != null) foreach (var a in p.Armor) raw.Add((Cell(a.Min) - half, Cell(a.Max) + half));
        var result = new List<(Vector3 c, Vector3 h)>();
        if (raw.Count == 0) return result;
        if (raw.Count <= 24)
        {
            foreach (var (lo0, hi0) in raw) result.Add(((lo0 + hi0) * 0.5f, (hi0 - lo0) * 0.5f));
            return result;
        }
        Vector3 lo = raw[0].lo, hi = raw[0].hi;
        foreach (var (a, b) in raw)
        {
            lo = new Vector3(MathF.Min(lo.X, a.X), MathF.Min(lo.Y, a.Y), MathF.Min(lo.Z, a.Z));
            hi = new Vector3(MathF.Max(hi.X, b.X), MathF.Max(hi.Y, b.Y), MathF.Max(hi.Z, b.Z));
        }
        var size = hi - lo;
        float cell = MathF.Max(0.5f, MathF.Max(size.X, MathF.Max(size.Y, size.Z)) / 8f);
        int nx = Math.Clamp((int)MathF.Ceiling(size.X / cell), 1, 32), ny = Math.Clamp((int)MathF.Ceiling(size.Y / cell), 1, 32), nz = Math.Clamp((int)MathF.Ceiling(size.Z / cell), 1, 32);
        var on = new bool[nx, ny, nz];
        static int At(float v, float from, float cell, int count) => Math.Clamp((int)MathF.Floor((v - from) / cell), 0, count - 1);
        foreach (var (a, b) in raw)
            for (int x = At(a.X, lo.X, cell, nx); x <= At(b.X - 1e-4f, lo.X, cell, nx); x++)
                for (int y = At(a.Y, lo.Y, cell, ny); y <= At(b.Y - 1e-4f, lo.Y, cell, ny); y++)
                    for (int z = At(a.Z, lo.Z, cell, nz); z <= At(b.Z - 1e-4f, lo.Z, cell, nz); z++)
                        on[x, y, z] = true;
        for (int z = 0; z < nz; z++)
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    if (!on[x, y, z]) continue;
                    int x2 = x;
                    while (x2 + 1 < nx && on[x2 + 1, y, z]) x2++;
                    var bl = lo + new Vector3(x * cell, y * cell, z * cell);
                    var bh = lo + new Vector3((x2 + 1) * cell, (y + 1) * cell, (z + 1) * cell);
                    bh = new Vector3(MathF.Min(bh.X, hi.X), MathF.Min(bh.Y, hi.Y), MathF.Min(bh.Z, hi.Z));
                    result.Add(((bl + bh) * 0.5f, (bh - bl) * 0.5f));
                    x = x2;
                }
        return result;
    }

    static (Vector3 c, Vector3 h) BoundOf(List<(Vector3 c, Vector3 h)> boxes)
    {
        if (boxes.Count == 0) return (Vector3.Zero, Vector3.Zero);
        Vector3 lo = boxes[0].c - boxes[0].h, hi = boxes[0].c + boxes[0].h;
        foreach (var (c, h) in boxes)
        {
            lo = new Vector3(MathF.Min(lo.X, c.X - h.X), MathF.Min(lo.Y, c.Y - h.Y), MathF.Min(lo.Z, c.Z - h.Z));
            hi = new Vector3(MathF.Max(hi.X, c.X + h.X), MathF.Max(hi.Y, c.Y + h.Y), MathF.Max(hi.Z, c.Z + h.Z));
        }
        return ((lo + hi) * 0.5f, (hi - lo) * 0.5f);
    }

    /// <summary>A box placed (an oriented box): centre, its three axes, half sizes (grown by ClearGrow).</summary>
    struct Obb { public Vector3 C, X, Y, Z, H; }

    static Obb Place((Vector3 c, Vector3 h) b, Matrix m) => new()
    {
        C = Vector3.Transform(b.c, m),
        X = Vector3.TransformNormal(Vector3.UnitX, m), Y = Vector3.TransformNormal(Vector3.UnitY, m), Z = Vector3.TransformNormal(Vector3.UnitZ, m),
        H = b.h + new Vector3(ClearGrow),
    };

    /// <summary>Do two placed boxes meet (no axis of the fifteen separates them)?</summary>
    static bool Overlap(in Obb a, in Obb b)
    {
        var d = b.C - a.C;
        if (Apart(a, b, d, a.X) || Apart(a, b, d, a.Y) || Apart(a, b, d, a.Z)) return false;
        if (Apart(a, b, d, b.X) || Apart(a, b, d, b.Y) || Apart(a, b, d, b.Z)) return false;
        Vector3 ax0 = a.X, ax1 = a.Y, ax2 = a.Z, bx0 = b.X, bx1 = b.Y, bx2 = b.Z;
        return !(Apart(a, b, d, Vector3.Cross(ax0, bx0)) || Apart(a, b, d, Vector3.Cross(ax0, bx1)) || Apart(a, b, d, Vector3.Cross(ax0, bx2)) ||
                 Apart(a, b, d, Vector3.Cross(ax1, bx0)) || Apart(a, b, d, Vector3.Cross(ax1, bx1)) || Apart(a, b, d, Vector3.Cross(ax1, bx2)) ||
                 Apart(a, b, d, Vector3.Cross(ax2, bx0)) || Apart(a, b, d, Vector3.Cross(ax2, bx1)) || Apart(a, b, d, Vector3.Cross(ax2, bx2)));
    }

    static bool Apart(in Obb a, in Obb b, Vector3 d, Vector3 l)
    {
        if (l.LengthSquared() < 1e-6f) return false;
        float ra = a.H.X * MathF.Abs(Vector3.Dot(a.X, l)) + a.H.Y * MathF.Abs(Vector3.Dot(a.Y, l)) + a.H.Z * MathF.Abs(Vector3.Dot(a.Z, l));
        float rb = b.H.X * MathF.Abs(Vector3.Dot(b.X, l)) + b.H.Y * MathF.Abs(Vector3.Dot(b.Y, l)) + b.H.Z * MathF.Abs(Vector3.Dot(b.Z, l));
        return MathF.Abs(Vector3.Dot(d, l)) > ra + rb;
    }
}
