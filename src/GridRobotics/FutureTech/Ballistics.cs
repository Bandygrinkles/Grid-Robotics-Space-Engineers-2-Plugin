using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;

namespace GridRobotics.FutureTech;

/// <summary>
/// Artillery arcs (feature artillery_arcs, in the Future Tech module). A round falls if its definition says it's affected
/// by bullet drop (SimulatedProjectileDefinition.IsAffectedByBulletDrop: the game itself never reads it, so without the
/// plugin such a round flies straight like any other; Future Tech marks those four turrets' shells). In flight
/// (ShellFlight) its velocity gains the gravity it's in each tick and its nose turns along it (the game sweeps a round
/// along its nose), and in gravity it flies up to Reach before it bursts in the air (its Range is a straight line's). It
/// flies straight for the first StraightFraction of its Range, and only in gravity (a field pulls only inside its reach).
/// Its turrets aim for the arc (ArtilleryAim): on their own at a target's block with the flattest arc that meets it,
/// leading it and their own ship's motion; at their controls bent onto what the crosshair is on. Gravity is looked up on
/// the server's frame (ServerTick), never in the game's jobs: each shell and turret flies with what it felt the tick
/// before.
/// </summary>
public static class Ballistics
{
    // (times the gravity felt: 5; a fast shell's drop at 1 g lagged the planet's curve, so it never came down)
    public static float GravityScale => Tuning.F("artillery_gravity", 5f);
    public static float Reach => Tuning.F("artillery_reach_m", 20000f);      // (m flown in gravity before it bursts in the air)
    public static float StraightFraction => Math.Clamp(Tuning.F("artillery_straight_fraction", 0.5f), 0f, 1f);   // (of its Range flown straight before it falls)
    const float MinGravity = 0.05f;   // m/s2: less than this is space (the round flies as the game flies it)

    /// <summary>How far (m, the game's DistanceCovered) a round flies straight before it starts to fall.</summary>
    public static float StraightFor(SimulatedProjectileDefinition def) => def == null ? 0f : def.Range * StraightFraction;

    /// <summary>Does this round fall under gravity?</summary>
    public static bool Arcs(ProjectileDefinition def) => def is SimulatedProjectileDefinition { IsAffectedByBulletDrop: true };

    // ---------------------------------------------------------------- gravity, looked up on the server's own frame
    sealed class Probe { public Vector3D Pos; public Vector3 G; public long Seen; }
    static readonly ConcurrentDictionary<DEntity, Probe> Shells = new();
    static readonly ConcurrentDictionary<object, Probe> Turrets = new(ReferenceEqualityComparer.Instance);
    static GravityGeneratorComponent[] _generators = Array.Empty<GravityGeneratorComponent>();
    static long _generatorsAt;
    static bool _toldGenerators;

    static long Now => Environment.TickCount64;

    /// <summary>The gravity a shell felt last tick (zero the first), its place noted for the next.</summary>
    internal static Vector3 ShellGravity(DEntity shell, Vector3D pos)
    {
        var p = Shells.GetOrAdd(shell, _ => new Probe());
        p.Pos = pos;
        p.Seen = Now;
        return p.G;
    }

    /// <summary>The gravity a turret felt last tick (zero the first), its muzzle noted for the next.</summary>
    internal static Vector3 TurretGravity(object turret, Vector3D pos)
    {
        var p = Turrets.GetOrAdd(turret, _ => new Probe());
        p.Pos = pos;
        p.Seen = Now;
        return p.G;
    }

    /// <summary>The server's frame, before its jobs: gravity where each shell and turret was.</summary>
    public static void ServerTick(Session s)
    {
        long now = Now;
        if (now >= _generatorsAt)
        {
            _generatorsAt = now + 2000;
            _generators = s.GetEntitiesOfType<GravityGeneratorComponent>().Select(e => e.TryGet<GravityGeneratorComponent>()).Where(c => c != null).ToArray();
            if (!_toldGenerators && _generators.Length > 0) { _toldGenerators = true; ModLog.Write($"artillery arcs: {_generators.Length} gravity field(s) found"); }
        }
        if (Shells.IsEmpty && Turrets.IsEmpty) return;
        foreach (var kv in Shells)
            if (now - kv.Value.Seen > 1500) Shells.TryRemove(kv.Key, out _);
            else kv.Value.G = GravityAt(kv.Value.Pos);
        foreach (var kv in Turrets)
            if (now - kv.Value.Seen > 5000) Turrets.TryRemove(kv.Key, out _);
            else kv.Value.G = GravityAt(kv.Value.Pos);
        ArtilleryAim.Prune(now);
    }

    /// <summary>Every gravity field's pull at a point, summed (the planets', any gravity generator's, each only inside its reach), times GravityScale.</summary>
    static Vector3 GravityAt(Vector3D p)
    {
        var sum = Vector3.Zero;
        foreach (var gen in _generators)
        {
            sum += GravityField.Pull(gen, p);   // (zero outside its reach: no drop in space)
        }
        return sum * GravityScale;
    }

    // ---------------------------------------------------------------- the arc
    /// <summary>
    /// The direction to fire a round at speed (m/s) from a point so that, keeping the shooter's velocity, flying straight
    /// for its first `straight` m and then falling at g, it meets a point moving at targetVel: the flattest arc that does,
    /// or the steepest (high). False: none reaches. The round's flight: from + (dir speed + shooterVel) t + g tf^2 / 2 =
    /// at + targetVel t, tf = max(0, t - t0), t0 = straight / |dir speed + shooterVel| (the game counts DistanceCovered by
    /// that velocity), so with R = at - from and V = targetVel - shooterVel, |R + V t - g tf^2 / 2| = speed t; its roots in
    /// t are found by a scan and halving. t0 depends on dir only through the shooter's velocity: solved again with it.
    /// </summary>
    public static bool Solve(Vector3D from, Vector3D at, float speed, Vector3 shooterVel, Vector3 targetVel, Vector3 g, bool high,
                             float straight, out Vector3 dir, out float time)
    {
        if (!SolveFrom(from, at, speed, shooterVel, targetVel, g, high, straight / Math.Max(1f, speed), out dir, out time)) return false;
        if (straight <= 0 || shooterVel.LengthSquared() < 0.25f) return true;
        float u = (dir * speed + shooterVel).Length();
        if (SolveFrom(from, at, speed, shooterVel, targetVel, g, high, straight / Math.Max(1f, u), out var dir2, out var time2))
        {
            dir = dir2;
            time = time2;
        }
        return true;
    }

    static bool SolveFrom(Vector3D from, Vector3D at, float speed, Vector3 shooterVel, Vector3 targetVel, Vector3 g, bool high,
                          double t0, out Vector3 dir, out float time)
    {
        dir = default;
        time = 0;
        if (speed <= 1f) return false;
        var r = (Vector3)(at - from);
        var v = targetVel - shooterVel;
        double s2 = (double)speed * speed;
        double rx = r.X, ry = r.Y, rz = r.Z, vx = v.X, vy = v.Y, vz = v.Z, gx = 0.5 * g.X, gy = 0.5 * g.Y, gz = 0.5 * g.Z;
        double F(double t)
        {
            double tf = t > t0 ? t - t0 : 0, f2 = tf * tf;
            double qx = rx + vx * t - gx * f2, qy = ry + vy * t - gy * f2, qz = rz + vz * t - gz * f2;
            return qx * qx + qy * qy + qz * qz - s2 * t * t;
        }
        double gl = g.Length(), dist = r.Length();
        double tMax = Math.Min(900.0, t0 + (gl > MinGravity ? 2.0 * speed / gl : 0) + 4.0 * dist / Math.Max(1.0, speed - v.Length()) + 2.0);
        const int steps = 400;
        double lo = 0, flo = F(0), first = -1, last = -1;
        for (int i = 1; i <= steps; i++)
        {
            double t = tMax * i / steps, ft = F(t);
            if ((flo > 0) != (ft > 0))
            {
                double a = lo, b = t, fa = flo;
                for (int k = 0; k < 50; k++)
                {
                    double m = 0.5 * (a + b), fm = F(m);
                    if ((fa > 0) == (fm > 0)) { a = m; fa = fm; } else b = m;
                }
                double root = 0.5 * (a + b);
                if (first < 0) first = root;
                last = root;
            }
            lo = t;
            flo = ft;
        }
        double tt = high ? last : first;
        if (tt <= 0) return false;
        double ft2 = tt > t0 ? (tt - t0) * (tt - t0) : 0;
        var q = r + v * (float)tt - g * (float)(0.5 * ft2);
        float len = q.Length();
        if (len < 1e-4f) return false;
        dir = q / len;
        time = (float)tt;
        return true;
    }

    /// <summary>A point's place along an arc at t s: straight for its first `straight` m (at v0), then falling.</summary>
    public static Vector3D Along(Vector3D from, Vector3 v0, Vector3 g, float t, float straight)
    {
        float t0 = straight / MathF.Max(1f, v0.Length()), tf = MathF.Max(0f, t - t0);
        return from + (Vector3D)(v0 * t + g * (0.5f * tf * tf));
    }

    /// <summary>
    /// Does an arc reach its mark without striking anything first? It's followed in Segments straight pieces, each a ray:
    /// the first thing one meets (the shooter's own ship passed by) must be the target's ship, or near enough its mark that
    /// the blast would reach it (Near: 3% of the way, 6 m at least); nothing met at all: clear.
    /// </summary>
    public static bool ArcClear(IPhysics physics, Keen.VRage.DCS.Scenes.Scene scene, Vector3D from, Vector3 v0, Vector3 g, float straight, float time,
                                Vector3D mark, Entity target, Entity own)
    {
        if (physics == null || time <= 0) return false;
        const int segments = 24;
        var targetTop = target?.GetTopLevelParent() ?? target;
        double near = Math.Max(6.0, 0.03 * (mark - from).Length());
        var prev = from;
        for (int i = 1; i <= segments; i++)
        {
            var p = Along(from, v0, g, time * i / segments, straight);
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = prev, Direction = (Vector3)(p - prev) };
            physics.CastRay(hits, in args, default(CollisionPreset));
            double best = double.MaxValue;
            Entity first = null;
            Vector3D at = default;
            bool any = false;
            for (int k = 0; k < buffer.Count; k++)
            {
                var h = buffer[k];
                Entity e = null;
                try { e = Entity.TryGetFromDataEntity(new DEntityContext(scene, h.Body)); } catch { }
                var top = e?.GetTopLevelParent() ?? e;
                if (top != null && own != null && top == own) continue;
                double d = (h.Position - prev).LengthSquared();
                if (d >= best) continue;
                best = d;
                first = top;
                at = h.Position;
                any = true;
            }
            if (any) return (first != null && first == targetTop) || (at - mark).Length() <= near;
            prev = p;
        }
        return true;
    }

    /// <summary>A ship's velocity (its top grid's), or zero.</summary>
    public static Vector3 VelocityOf(Entity e)
    {
        try
        {
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && top.Data.TryGet<RigidBodyData>(out RigidBodyData rb)) return rb.LinearVelocity;
        }
        catch { }
        return Vector3.Zero;
    }
}

/// <summary>
/// Shells in flight (server): before the game moves its flying rounds each tick, every round that falls gains the gravity
/// it's in and turns its nose along its velocity (ProjectileSystemSessionComponent.SimulateProjectiles: a round moves by
/// its velocity and the shooter's it kept, and sweeps for hits along its nose as far as its own velocity takes it, so the
/// game's own hits, explosions and range all follow the arc). Its data are a private struct of the game's: reached
/// through a method made for that type at the first tick (Step).
/// </summary>
public static class ShellFlight
{
    static AccessTools.FieldRef<ProjectileSystemSessionComponent, HashSet<DEntityContext>> _active;
    static readonly HashSet<SimulatedProjectileDefinition> Told = new();

    /// <summary>The step for the game's own round data type (SimulatedProjectileData).</summary>
    internal static Action<ProjectileSystemSessionComponent> Make()
    {
        _active = AccessTools.FieldRefAccess<ProjectileSystemSessionComponent, HashSet<DEntityContext>>("_activeSimulatedProjectiles");
        var data = AccessTools.Inner(typeof(ProjectileSystemSessionComponent), "SimulatedProjectileData")
                   ?? throw new MissingMemberException("ProjectileSystemSessionComponent", "SimulatedProjectileData");
        var step = typeof(ShellFlight).GetMethod(nameof(Step), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(data);
        ModLog.Write("artillery arcs: shells in flight followed");
        return step.CreateDelegate<Action<ProjectileSystemSessionComponent>>();
    }

    static class Fields<T> where T : struct
    {
        public static readonly AccessTools.StructFieldRef<T, Vector3> Velocity = AccessTools.StructFieldRefAccess<T, Vector3>("Velocity");
        // (game 4.1.1.84, MaxDistance gone, a round ends at its definition's Lifetime instead: whichever is there)
        public static readonly AccessTools.StructFieldRef<T, float> MaxDistance = Try<float>("MaxDistance");
        public static readonly AccessTools.StructFieldRef<T, TimeSpan> FlightTime = Try<TimeSpan>("FlightTime");
        static AccessTools.StructFieldRef<T, F> Try<F>(string name) { try { return AccessTools.StructFieldRefAccess<T, F>(name); } catch { return null; } }
        public static readonly AccessTools.StructFieldRef<T, float> DistanceCovered = AccessTools.StructFieldRefAccess<T, float>("DistanceCovered");
        public static readonly AccessTools.StructFieldRef<T, ReferenceHandle<SimulatedProjectileDefinition>> Definition =
            AccessTools.StructFieldRefAccess<T, ReferenceHandle<SimulatedProjectileDefinition>>("ProjectileDefinition");
    }

    static void Step<T>(ProjectileSystemSessionComponent sys) where T : unmanaged
    {
        var active = _active(sys);
        if (active == null || active.Count == 0) return;
        foreach (var round in active)
        {
            if (!round.Has<T>()) continue;
            var handle = Fields<T>.Definition(ref Unsafe.AsRef(in round.GetReadPtr<T>()));
            if (handle.IsEmpty) continue;
            var def = handle.Value;
            if (def == null || !def.IsAffectedByBulletDrop) continue;
            var wt = round.Get<WorldTransform>();
            var g = Ballistics.ShellGravity(round.Entity, wt.Position);
            if (g.LengthSquared() < 0.0025f) continue;   // (space, or its first tick: as the game flies it)
            ref T data = ref round.GetWritePtr<T>();
            // (in gravity its arc may carry it past its Range: kept flying until it hits, or Ballistics.Reach)
            if (Fields<T>.MaxDistance != null)
            {
                ref float reach = ref Fields<T>.MaxDistance(ref data);
                if (reach == def.Range) reach = MathF.Max(def.Range, Ballistics.Reach);
            }
            else if (Fields<T>.FlightTime != null && Fields<T>.DistanceCovered(ref data) < Ballistics.Reach)
            {
                ref TimeSpan flown = ref Fields<T>.FlightTime(ref data);
                var frame = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);
                if (flown + frame + frame >= def.Lifetime) flown -= frame;   // (its time held back a frame: it doesn't run out)
            }
            if (Fields<T>.DistanceCovered(ref data) < Ballistics.StraightFor(def)) continue;   // (straight for the first part of its Range)
            ref Vector3 vel = ref Fields<T>.Velocity(ref data);
            vel += g * (1f / 60f);
            float speed = vel.Length();
            if (speed < 1e-3f) continue;
            var nose = wt.Orientation.GetForward();
            var to = vel / speed;
            if (Vector3.Dot(nose, to) < 0.99999994f)
                round.Set(new WorldTransform(wt.Position, Quaternion.Normalize(Quaternion.CreateFromTwoVectors(nose, to) * wt.Orientation)));
            if (Told.Count < 16 && Told.Add(def)) ModLog.Write($"artillery arcs: a {def.Guid} round falls ({g.Length():0.##} m/s2 here)");
        }
    }
}

[Feature(Features.ArtilleryArcs)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), "SimulateProjectiles")]
static class ShellFlightPatch
{
    static Action<ProjectileSystemSessionComponent> _step;
    static bool _off;

    static void Prefix(ProjectileSystemSessionComponent __instance)
    {
        if (_off) return;
        try { (_step ??= ShellFlight.Make())(__instance); }
        catch (Exception e) { _off = true; ModLog.Error("artillery arcs: shells in flight (stopped for this run)", e); }
    }
}
