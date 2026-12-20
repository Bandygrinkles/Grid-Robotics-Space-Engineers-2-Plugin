using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A mech warped.
/// - Where it leaves: a portal opens upright in front of it. Its parts come off one at a time, the outermost first (the
///   lightning flashing as each lets go), float about it, and are drawn back into the portal one after another, the
///   torso last; the portal shuts. That is the arrival played backwards (Reverse).
/// - Where it arrives: a portal opens in front of where it will stand and pushes its parts out one after another, the
///   torso first, then out along each limb; each floats out to swirl round where the body will stand, the lightning
///   running between each part and the one it hangs from, and is drawn into place and welded on (the plain reassembly's
///   bolts and sparks). The portal shuts after the last part is out; the body stands up when the last is in place.
/// The portal is drawn with Future Tech's photon orb (a copy of Grid Robotics' own: Game/WarpPortalFx.cs). Parts not out of
/// the portal yet (or already in) wait far under it. Where it leaves, the portal opens at its Grid Warper and grows round
/// the whole body, its parts drawn into that point; the tendrils and beams of the gravity gun's beam are the client's. A
/// seated pilot's part comes out first, already out, and with a pilot aboard the mech isn't drawn into the portal where it
/// leaves (it warps at once, as before). Tuning grid_npc_warp_portal (on): off, the plain warp and reassembly.
/// </summary>
public static partial class GridNpc
{
    static bool WarpPortalOn => Tuning.B("grid_npc_warp_portal", true);
    const float PortalOpenS = 0.9f, PortalOutS = 0.6f, PortalGlideS = 0.9f, PortalPullS = 1.35f, PortalShutS = 0.8f;
    const float HiddenDepth = 400f;   // m under the portal: where a part waits that isn't out of it (or is back in)

    sealed partial class Body
    {
        public WorldTransform? WarpOutTo;   // warped while powered on: drawn into a portal here first, then out of one there
        public bool WarpInPortal;           // warped in: it comes out of a portal (else its parts scattered round its place)
    }

    sealed partial class Assembly
    {
        public bool Portal, Reverse;                         // through a warp portal; Reverse: drawn into it (the arrival backwards)
        public bool Engulf;                                  // Reverse, from its Grid Warper: the portal grows round the body from that point
        public Vector3D PortalAt; public Vector3 PortalN, PortalUp; public float PortalR;   // its middle, its face (toward the body), its up, its radius
        public float[] Emerge, Out, Glide, Ext;              // each part: starts out of it, is out, reaches its swirl (fractions); its reach
        public Vector3D[] EnterAt, ExitAt;                   // each part: where it starts behind the portal's face, where it comes out to (its own way)
        public bool[] Seated;
        public float OpenEnd, CloseFrom, CloseEnd;           // the portal opening, shutting (fractions of the flight)
        public WorldTransform? WarpTo; public WorldTransform WarpFrom; public Sleeper Sleeper;   // Reverse: where it goes, from where
    }

    sealed partial class ArcFrame { public bool Portal, Suck; public Vector3D PortalAt; public Vector3 PortalN, PortalUp; public float PortalR, PortalOpen; public float[] Aura, Size; }

    // ================= where it leaves =================
    /// <summary>
    /// The body's step after a warp was asked with a portal: quietly powered down where it stands, its grids held (moved by
    /// the mod, colliding with nothing) and drawn into a portal in front of it (Reverse); then they are taken to where it
    /// warps to and come out of a portal there (WarpThrough). False: not done (it carries on, not warped).
    /// </summary>
    static bool WarpOutStart(Session server, Body b, double now)
    {
        var to = b.WarpOutTo.Value; b.WarpOutTo = null;
        var main = b.Main; var name = b.Design.Name;
        if (!Live(main) || b.Grids == null) return false;
        if (b.Riding || BodyTied(b) || !MayChangeMotion(b, now))
        {
            ModLog.Write($"grid npcs: a '{name}' was to warp through its portal, but something ties it again: not warped (warp it again)");
            Notices.Enqueue($"'{Hud.Name(name)}' didn't warp: a lock holds it");
            return false;
        }
        var was = b.Npc.Data.GetWorldTransform();
        var at = b.LastAt;
        // its grids still on it, in its design's order (their parents among them)
        var idx = new List<int>();
        for (int i = 0; i < b.Grids.Length; i++) if (!b.Detached[i] && Live(b.Grids[i])) idx.Add(i);
        if (idx.Count == 0) return false;
        var grids = idx.Select(i => b.Grids[i]).ToList();
        var stand = grids.Select(g => g.Data.GetWorldTransform()).ToArray();
        var parent = new int[idx.Count];
        for (int k = 0; k < idx.Count; k++)
        {
            int p = b.Parts[idx[k]].Parent;
            while (p >= 0 && idx.IndexOf(p) < 0) p = b.Parts[p].Parent;   // (a part shot off between: the next one up)
            parent[k] = p >= 0 ? idx.IndexOf(p) : -1;
        }
        // its Grid Warper (the beacon it warps by): the portal opens there and grows round it
        Vector3D? beacon = null;
        foreach (var g in grids)
        {
            foreach (var blk in BlocksOf(g)) if (ShipWarp.IsWarper(blk)) { beacon = blk.Data.GetWorldTransform().Position; break; }
            if (beacon.HasValue) break;
        }
        PowerDown(server, b, now, quiet: true);
        if (!Sleepers.TryGetValue(main, out var sl)) return true;
        foreach (var g in grids)
        {
            if (!Live(g)) continue;
            OffPhysics(g);
            if (GhostBodies) ToGhostLayer(server, g);
        }
        for (int k = 0; k < grids.Count; k++) if (Live(grids[k])) grids[k].Data.SetWorldTransform(stand[k]);
        var a = DepartureAssembly(main, name, grids, parent, stand, at);
        a.WarpTo = to; a.WarpFrom = was; a.Sleeper = sl;
        PortalAssembly(a, reverse: true, beacon);
        foreach (var g in grids) Assembling.Add(g);
        a.Start = ServerClock.Elapsed.TotalSeconds;
        Assemblies.Add(a);
        Notices.Enqueue($"'{Hud.Name(name)}' warps");
        ModLog.Write($"grid npcs: a '{name}' warps: drawn up into a portal over it ({grids.Count} grid(s), {a.Length:0.0} s, the outermost first), then out of one {(to.Position - was.Position).Length():0} m away");
        return true;
    }

    /// <summary>The flight of a body's grids as they stand (for a departure): no design needed, only their parents.</summary>
    static Assembly DepartureAssembly(Entity main, string name, List<Entity> grids, int[] parent, WorldTransform[] stand, WorldTransform at, Vector3[] local = null, float? size = null)
    {
        int n = grids.Count;
        var rnd = new Random(unchecked(Environment.TickCount ^ main.GetHashCode()));
        var a = new Assembly
        {
            Main = main, Name = name, Key = "", How = "warp", At = at, Grids = grids, Parent = parent, Length = ReassembleSeconds,
            From = (WorldTransform[])stand.Clone(), To = stand, Local = new Vector3[n],
            Lift = new float[n], LockAt = new float[n], Radius = new float[n], Height = new float[n],
            Speed = new float[n], Phase = new float[n], Spin = new float[n], SpinAxis = new Vector3[n],
        };
        a.Up = Vector3.Normalize(Vector3.Transform(Vector3.Up, at.Orientation));
        a.AxisA = Vector3.Normalize(Vector3.Cross(a.Up, MathF.Abs(a.Up.Y) < 0.9f ? Vector3.Right : Vector3.Forward));
        a.AxisB = Vector3.Cross(a.Up, a.AxisA);
        for (int i = 0; i < n; i++)
        {
            if (local != null && i < local.Length) { a.Local[i] = local[i]; continue; }   // (its middles as they were: the grids are elsewhere now)
            var blocks = BlocksOf(grids[i]);
            var sum = Vector3D.Zero;
            foreach (var blk in blocks) sum += blk.Data.GetWorldTransform().Position;
            a.Local[i] = blocks.Count == 0 ? Vector3.Zero : Vector3.Transform((Vector3)(sum / blocks.Count - stand[i].Position), Quaternion.Inverse(stand[i].Orientation));
        }
        a.JointAt = (Vector3[])a.Local.Clone();
        a.SocketAt = new Vector3[n];
        for (int i = 0; i < n; i++) if (parent[i] >= 0) a.SocketAt[i] = a.Local[parent[i]];
        var ends = new Vector3D[n];
        for (int i = 0; i < n; i++) ends[i] = CentreOf(stand[i], a.Local[i]);
        a.Middle = ends.Aggregate(Vector3D.Zero, (s, p) => s + p) / n;
        a.Size = size ?? Math.Max(1f, (float)ends.Max(p => (p - a.Middle).Length()));
        for (int i = 0; i < n; i++)
        {
            bool torso = parent[i] < 0;
            a.Radius[i] = torso ? 0.25f * a.Size : a.Size * (0.75f + 0.6f * (float)rnd.NextDouble()) + 0.5f;
            a.Height[i] = torso ? 0.1f * a.Size : a.Size * (0.15f + 0.55f * (float)rnd.NextDouble());
            a.Speed[i] = (0.6f + 0.8f * (float)rnd.NextDouble()) * (rnd.Next(2) == 0 ? -1f : 1f);
            var off = (Vector3)(ends[i] - a.Middle);
            a.Phase[i] = MathF.Atan2(Vector3.Dot(off, a.AxisB), Vector3.Dot(off, a.AxisA));
            a.Spin[i] = (0.7f + 1.5f * (float)rnd.NextDouble()) * (torso ? 0.4f : 1f);
            var axis = new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f);
            a.SpinAxis[i] = axis.LengthSquared() < 1e-4f ? a.Up : Vector3.Normalize(axis);
        }
        return a;
    }

    /// <summary>
    /// The end of a departure: its grids (all in the portal now) taken to where it warps to, in their standing places
    /// there, and it is switched back on there: its grids come out of a portal (WakeUp, then PortalAssembly).
    /// </summary>
    static void WarpThrough(Session server, Assembly a)
    {
        var to = a.WarpTo.Value; var was = a.WarpFrom;
        for (int i = 0; i < a.Grids.Count; i++)
        {
            var g = a.Grids[i];
            if (!Live(g)) continue;
            var rel = WorldTransform.GetRelativeTransform(a.To[i], was);
            var w = new RelativeTransform((Vector3)rel.Position, rel.Orientation) * to;
            try { g.Data.SetWorldTransform(w); } catch { }
            BodyGridSpots[g] = (w.Position, ServerClock.Elapsed.TotalSeconds);
        }
        var main = a.Main;
        if (!Sleepers.TryGetValue(main, out var sl))
        {
            ModLog.Write($"grid npcs: a '{a.Name}' went into its portal but was no longer a powered-down body there: left where it arrives");
            foreach (var g in a.Grids) SimulateAgain(g);
            return;
        }
        sl.At = to; sl.MainAt = null; sl.MainDown = null; sl.Pose = null;   // (it stands where the warp puts it)
        WakeUp(server, main, a.Name, sl);
        var arrival = Assemblies.FirstOrDefault(x => x.Main == main && !x.Reverse);
        if (arrival != null) PortalAssembly(arrival, reverse: false);
        ModLog.Write($"grid npcs: a '{a.Name}' {(arrival != null ? "comes out of a portal where it warped to" : "stands up where it warped to")}");
    }

    // ================= the flight through a portal =================
    /// <summary>
    /// An assembly through a portal: the portal upright in front of where the body stands, facing it; each part's times
    /// (seconds, then fractions of the whole): it comes out (the torso first, then out along each limb, a part never
    /// before the one it hangs from), glides out to its swirl, and is drawn in and welded on after the one it hangs from;
    /// the portal shuts once the last part is out. Reverse: the same, played backwards.
    /// </summary>
    static void PortalAssembly(Assembly a, bool reverse, Vector3D? beacon = null)
    {
        int n = a.Grids.Count;
        var rnd = new Random(unchecked(Environment.TickCount ^ a.Main.GetHashCode() ^ 0x2f6b));
        a.Portal = true; a.Reverse = reverse; a.Engulf = false;
        // the portal lies flat over the body, facing down, as wide as it: its parts are drawn up into it from under it, and
        // come down out of it (before, it stood upright in front of the body, or grew round it from its Grid Warper)
        float r = Math.Clamp(a.Size * 0.9f + 2f, 2.4f, 16f);
        a.PortalR = r; a.PortalN = -a.Up; a.PortalUp = a.AxisA;
        a.PortalAt = a.Middle + (Vector3D)(a.Up * OverheadHeight(a));
        a.Emerge = new float[n]; a.Out = new float[n]; a.Glide = new float[n]; a.Ext = new float[n]; a.Seated = new bool[n];
        a.EnterAt = new Vector3D[n]; a.ExitAt = new Vector3D[n];
        var side = Vector3.Cross(a.PortalUp, a.PortalN);
        side = side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : a.AxisA;
        var depth = new int[n];
        for (int i = 0; i < n; i++)
        {
            int k = 0;
            for (int p = a.Parent[i]; p >= 0 && p < n && k < 64; p = a.Parent[p]) k++;
            depth[i] = k;
            // its reach from its middle (it starts that far behind the ring's face)
            float ext = 0.5f;
            var c = CentreOf(a.To[i], a.Local[i]);
            foreach (var blk in BlocksOf(a.Grids[i])) ext = MathF.Max(ext, (float)(blk.Data.GetWorldTransform().Position - c).Length() + 1.25f);
            a.Ext[i] = MathF.Min(ext, a.Size + 1.25f);
            a.Seated[i] = !reverse && Reseats.Any(rs => rs.OldGrid == a.Grids[i]);
            // its own way out: from somewhere on the portal's face, out along a line up to ~50 deg off its axis
            float ang = (float)(rnd.NextDouble() * 2 * Math.PI), rad = (float)rnd.NextDouble() * 0.45f * r;
            var onFace = a.PortalUp * (MathF.Cos(ang) * rad) + side * (MathF.Sin(ang) * rad);
            float ang2 = (float)(rnd.NextDouble() * 2 * Math.PI), spread = 0.25f + 0.95f * (float)rnd.NextDouble();
            var dir = Vector3.Normalize(a.PortalN + a.PortalUp * (MathF.Cos(ang2) * spread) + side * (MathF.Sin(ang2) * spread));
            a.EnterAt[i] = a.PortalAt + (Vector3D)onFace - (Vector3D)(a.PortalN * (a.Ext[i] + 0.2f));
            a.ExitAt[i] = a.PortalAt + (Vector3D)onFace + (Vector3D)(dir * (a.Ext[i] + 1.0f + 2.5f * (float)rnd.NextDouble()));
            // (engulfed: each part drifts out from the body its own way, then is drawn into the Grid Warper's point)
            if (a.Engulf)
            {
                var d3 = new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() * 0.6f - 0.15f, (float)rnd.NextDouble() - 0.5f);
                var way = d3.LengthSquared() < 1e-4f ? a.PortalUp : Vector3.Normalize(a.AxisA * d3.X + a.PortalUp * d3.Y + a.AxisB * d3.Z);
                a.EnterAt[i] = a.PortalAt + (Vector3D)(way * (0.1f * r * (float)rnd.NextDouble()));
                a.ExitAt[i] = a.PortalAt + (Vector3D)(way * (a.Ext[i] + 0.5f * a.Size + 2.5f * (float)rnd.NextDouble()));
            }
        }
        var order = Enumerable.Range(0, n).OrderBy(i => a.Seated[i] ? -1 : depth[i]).ThenBy(i => i).ToArray();
        float stagger = Math.Clamp(3.2f / Math.Max(1, n), 0.22f, 0.5f);
        var e = new float[n]; var lockS = new float[n];
        for (int k = 0; k < n; k++) { int i = order[k]; e[i] = a.Seated[i] ? 0f : PortalOpenS * 0.75f + k * stagger; }
        foreach (int i in order)
        {
            float earliest = e[i] + PortalOutS + PortalGlideS + (a.Parent[i] < 0 ? 0.35f : 0.5f + 0.6f * (float)rnd.NextDouble());
            int p = a.Parent[i];
            if (p >= 0 && p < n) earliest = MathF.Max(earliest, lockS[p] + 0.2f);
            lockS[i] = earliest;
        }
        float lastOut = n > 0 ? order.Max(i => e[i]) + PortalOutS : PortalOpenS;
        float closeFrom = lastOut + 0.25f, closeEnd = closeFrom + (a.Engulf ? 1.8f : PortalShutS);   // (engulfing: it grows round the body over 1.8 s)
        float len = MathF.Max(lockS.DefaultIfEmpty(0f).Max() + 0.4f, closeEnd + 0.1f);
        a.Length = len;
        for (int i = 0; i < n; i++)
        {
            a.Emerge[i] = e[i] / len;
            a.Out[i] = a.Seated[i] ? 0f : (e[i] + PortalOutS) / len;
            a.Glide[i] = (e[i] + (a.Seated[i] ? 0f : PortalOutS) + PortalGlideS) / len;
            a.LockAt[i] = lockS[i] / len;
            // calmer than the plain reassembly: slower round, barely tumbling
            a.Speed[i] *= 0.7f; a.Spin[i] *= 0.35f;
        }
        a.OpenEnd = PortalOpenS / len; a.CloseFrom = closeFrom / len; a.CloseEnd = closeEnd / len;
        for (int i = 0; i < n; i++)
        {
            a.From[i] = reverse ? a.To[i] : a.Seated[i] ? PortalExit(a, i, a.To[i].Orientation) : PortalHidden(a, i);
            if (Live(a.Grids[i])) try { a.Grids[i].Data.SetWorldTransform(a.From[i]); } catch { }
        }
        if (!_portalLogged)
        {
            _portalLogged = true;
            ModLog.Write($"grid npcs: a warp portal ({(reverse ? "drawing a body in" : "putting a body out")}: {n} part(s) one after another, {stagger:0.00} s apart; {len:0.0} s in all; radius {r:0.0} m, flat, {Vector3D.Dot(a.PortalAt - a.Middle, (Vector3D)a.Up):0.0} m over its middle)");
        }
    }
    static bool _portalLogged;

    /// <summary>How high over the body's middle its portal lies: just over its top (its parts' reach), lower under a
    /// ceiling (a ship's deck over it: never in it, where it couldn't be seen) but never under its middle.</summary>
    static float OverheadHeight(Assembly a)
    {
        float h = a.Size + 2.5f;
        var server = World.Server;
        if (server == null) return h;
        if (GroundFrom(server, a.Middle, -a.Up, h + 1f, a.Grids) is Vector3D hit)
        {
            float d = (float)Vector3D.Dot(hit - a.Middle, (Vector3D)a.Up);
            if (d > 0f && d < h + 0.5f)
            {
                h = MathF.Max(d - 1f, 1.5f);
                if (!_ceilingLogged) { _ceilingLogged = true; ModLog.Write($"grid npcs: a warp portal kept under a ceiling {d:0.0} m over the body's middle (at {h:0.0} m)"); }
            }
        }
        return h;
    }
    static bool _ceilingLogged;

    /// <summary>
    /// A portal lifted clear of the ground: the ground (or a grid not its own) is felt straight down under its middle and
    /// twelve points round its rim, and it is raised until all of them are half a metre over it.
    /// </summary>
    static void LiftPortal(Assembly a)
    {
        var server = World.Server;
        if (server == null) return;
        float r = a.PortalR;
        var side = Vector3.Cross(a.PortalUp, a.PortalN);
        side = side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : a.AxisA;
        // (felt from the portal's middle height down to each rim point, never from above it: from 30 m over it, inside a
        // ship the ceiling was taken for ground and a mech's portal went 28 m up, out of sight.)
        float raise = 0f;
        var upD = (Vector3D)a.Up;
        for (int k = 1; k <= 12; k++)
        {
            float ang = k * MathF.Tau / 12f;
            var p = a.PortalAt + (Vector3D)((a.PortalUp * MathF.Cos(ang) + side * MathF.Sin(ang)) * r);
            double below = Vector3D.Dot(a.PortalAt - p, upD);   // (how far the rim point is under the middle)
            if (below < 0.25) continue;                         // (at or over the middle: not into the ground)
            var from = p + upD * below;                         // (over the rim point, at the middle's height)
            if (GroundFrom(server, from, a.Up, (float)below + 0.5f, a.Grids) is Vector3D hit)
                raise = MathF.Max(raise, 0.5f - (float)Vector3D.Dot(p - hit, upD));
        }
        if (raise <= 0f) return;
        raise = MathF.Min(raise, r);
        a.PortalAt += (Vector3D)(a.Up * raise);
        if (!_liftLogged) { _liftLogged = true; ModLog.Write($"grid npcs: a warp portal lifted {raise:0.0} m to stand clear of the ground under its rim (radius {r:0.0} m)"); }
    }
    static bool _liftLogged;

    static WorldTransform PortalAtCentre(Assembly a, int i, Vector3D centre, Quaternion q) =>
        new(centre - (Vector3D)Vector3.Transform(a.Local[i], q), q);

    /// <summary>Where a part waits that isn't out of the portal (or is back in): far under it.</summary>
    static WorldTransform PortalHidden(Assembly a, int i) =>
        PortalAtCentre(a, i, a.PortalAt - (Vector3D)(a.Up * (HiddenDepth + 2f * a.Size)), a.To[i].Orientation);

    /// <summary>Where a part is once it is out: its own way out from the portal's face.</summary>
    static WorldTransform PortalExit(Assembly a, int i, Quaternion q) => PortalAtCentre(a, i, a.ExitAt[i], q);

    /// <summary>How far the portal is open at t (0..1).</summary>
    static float PortalOpenAt(Assembly a, double t)
    {
        if (a.Reverse) t = 1 - t;
        if (t >= a.CloseEnd) return 0f;
        if (t >= a.CloseFrom) return 1f - (float)Smooth((t - a.CloseFrom) / Math.Max(1e-4, a.CloseEnd - a.CloseFrom));
        return (float)Smooth(t / Math.Max(1e-4, a.OpenEnd));
    }

    /// <summary>
    /// Where part i is at t through a portal: under it until its turn; pushed out through its face (from behind it, as
    /// it will stand); gliding out to its swirl round where the body stands (tumbling a little); drawn in faster and
    /// faster and welded on (its pull rising: the bolts and sparks); then in place. Reverse: the same backwards.
    /// </summary>
    static WorldTransform PortalFlight(Assembly a, int i, double t, out float pull)
    {
        if (a.Reverse) t = 1 - t;
        var to = a.To[i];
        double lockAt = a.LockAt[i];
        if (t >= lockAt) { pull = (float)Math.Max(0, 1 - (t - lockAt) / 0.06); return to; }
        pull = 0f;
        double em = a.Emerge[i], outAt = a.Out[i], glide = a.Glide[i];
        if (t < em) return PortalHidden(a, i);
        double secs = t * a.Length;
        var q0 = to.Orientation;
        var behind = a.EnterAt[i];
        var exit = a.ExitAt[i];
        if (t < outAt)
        {
            double s = Smooth((t - em) / Math.Max(1e-4, outAt - em));
            return PortalAtCentre(a, i, behind + (exit - behind) * s, q0);
        }
        double since = secs - outAt * a.Length;
        var floating = Quaternion.Normalize(Quaternion.Concatenate(q0, Quaternion.CreateFromAxisAngle(a.SpinAxis[i], (float)(a.Spin[i] * since))));
        double ang = a.Phase[i] + a.Speed[i] * secs;
        var round = a.AxisA * (float)Math.Cos(ang) + a.AxisB * (float)Math.Sin(ang);
        double bob = Math.Sin(secs * 1.3 + a.Phase[i]) * 0.12;
        var orbit = a.Middle + (Vector3D)(round * a.Radius[i]) + (Vector3D)(a.Up * (float)(a.Height[i] + bob));
        double pullFrom = Math.Max(glide, lockAt - PortalPullS / a.Length);
        Vector3D centre; Quaternion q;
        if (t < glide)
        {
            double s = Smooth((t - outAt) / Math.Max(1e-4, glide - outAt));
            centre = exit + (orbit - exit) * s;
            q = Quaternion.Slerp(q0, floating, (float)s);
            pull = 0.12f * (float)s;
        }
        else if (t < pullFrom) { centre = orbit; q = floating; pull = 0.12f; }
        else
        {
            double s = (t - pullFrom) / Math.Max(1e-4, lockAt - pullFrom);
            double ee = s * s * s;
            centre = orbit + (CentreOf(to, a.Local[i]) - orbit) * ee;
            q = Quaternion.Slerp(floating, to.Orientation, (float)Smooth(s * 1.15));
            pull = PullInStart + (1f - PullInStart) * (float)s;
        }
        return PortalAtCentre(a, i, centre, Quaternion.Normalize(q));
    }

    /// <summary>A part's bolt only once both it and the part it hangs from are out of the portal (not from under it); its
    /// aura (the ion flame round it: WarpPortalFx) from the moment it shows, brighter as it is drawn in, gone half a second
    /// after it is welded on; its size for that aura.</summary>
    static void PortalFrame(Assembly a, double t, float[] pull, float[] aura, float[] size)
    {
        if (a.Reverse) t = 1 - t;
        float after = 0.5f / MathF.Max(0.1f, (float)a.Length);   // (half a second, as a fraction of the flight)
        for (int i = 0; i < pull.Length; i++)
        {
            int p = a.Parent[i];
            size[i] = MathF.Max(0.6f, a.Ext[i] - 1.25f);
            aura[i] = t < a.Emerge[i] ? 0f : t < a.LockAt[i] ? 0.4f + 0.6f * pull[i] : MathF.Max(0f, 1f - (float)(t - a.LockAt[i]) / after);
            if (t < a.Out[i] || (p >= 0 && p < pull.Length && t < a.Out[p])) pull[i] = 0f;
        }
    }
}
