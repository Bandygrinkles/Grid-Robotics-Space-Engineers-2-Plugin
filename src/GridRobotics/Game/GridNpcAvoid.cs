using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A mech's own AI finding its way (its screenshot: one pressed up under a station's deck, its target on the deck).
///   in the air  the way it's asked to fly is felt ahead along its whole height and width; blocked, it takes the clear
///               way nearest to it (over, round either side, back out from under), held a moment so it doesn't dither;
///               with no headway toward its goal for 2.5 s, the way it was taking is kept off a while and another tried
///   on foot     no headway toward its target for 6 s, out of its guns' reach or sight (or toward the player it follows,
///               8 s), and its thrusters can lift it: it flies there instead
/// Tuning grid_npc_fly_avoid (off: straight at its goal, as before).
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public Vector3 AvoidDir; public double AvoidUntil = -100, AvoidCheckT = -100, AvoidLoggedAt = -100;   // the way round it takes, until when
        public readonly List<(Vector3 Dir, double Until)> Shunned = new();                                  // ways that got it nowhere or into something, kept off
        public float GoalBest = float.MaxValue; public double GoalBestT = -100; public Vector3D GoalSeen;    // headway toward its goal in the air
        public float WalkBest = float.MaxValue; public double WalkBestT = -100; public Entity WalkFor;       // headway on foot toward its target
        public float FollowBest = float.MaxValue; public double FollowBestT = -100;                          // ... toward its place behind the player
        public double WalkStuckLoggedAt = -100;
        public float HalfWidth;
        public float BrakeAccel = 10f;                                                                       // m/s^2 its thrusters brake its motion now
        public Vector3 BackDir; public double BackUntil = -100;                                             // backing off what it hit
        public int Fails; public double FailT = -100, HoldUntil = -100, BumpLoggedAt = -100;                // tries in a row that got nowhere; hovering a while after
        public float AheadFree = float.MaxValue; public Vector3 AheadDir; public double AheadT = -100;        // what it last felt ahead, to slow for it
    }

    static bool AvoidOn => Tuning.B("grid_npc_fly_avoid", true);
    static bool _avoidErrLogged;

    /// <summary>Room it keeps from what's ahead (m): its half width and a little.</summary>
    static float Margin(Body b) => MathF.Max(2f, b.HalfWidth + 1.5f);

    /// <summary>How far it goes before it can stop from this speed (its own thrusters' braking), a margin and half a
    /// second's reaction added.</summary>
    static float StopDist(Body b, float speed) => speed * speed / (2f * MathF.Max(0.5f, b.BrakeAccel)) + speed * 0.5f + Margin(b);

    /// <summary>How far ahead it feels its way: as far as it needs to stop (at least 6 m), at most 200 m, and no farther
    /// than its goal and a little.</summary>
    static float FeelReach(Body b, float speed, float goalDist) => MathF.Max(3f, MathF.Min(Math.Clamp(StopDist(b, speed) + 3f, 6f, 200f), goalDist + Margin(b) + 2f));

    static bool IsShunned(Body b, Vector3 c, double now)
    {
        foreach (var (dir, until) in b.Shunned) if (now < until && Vector3.Dot(c, dir) > 0.8f) return true;
        return false;
    }

    static void Shun(Body b, Vector3 dir, double until)
    {
        if (dir.LengthSquared() < 1e-4f) return;
        b.Shunned.RemoveAll(s => s.Until < until - 60 || Vector3.Dot(s.Dir, dir) > 0.95f);
        b.Shunned.Add((Vector3.Normalize(dir), until));
        if (b.Shunned.Count > 4) b.Shunned.RemoveAt(0);
    }

    /// <summary>A failed try toward its goal (nowhere for a while, or into something): three in a row, it stops trying and
    /// hovers where it is for 8 s before another go.</summary>
    static void Failed(Body b, double now, string why)
    {
        b.Fails = now - b.FailT > 20 ? 1 : b.Fails + 1;
        b.FailT = now;
        if (b.Fails < 3) return;
        b.Fails = 0;
        b.HoldUntil = now + 8;
        b.AvoidUntil = -100;
        ModLog.Write($"grid npcs: a flying '{b.Design.Name}' got nowhere 3 times ({why}): it holds where it is for 8 s, then tries again");
    }

    /// <summary>On the physics its flight met something (FollowPhysics: its torso stopped): its own AI backs off a moment,
    /// keeps off that way and picks another at once.</summary>
    static void Bumped(Body b, Vector3 into, double now)
    {
        if (b.Piloted || into.LengthSquared() < 1e-4f) return;
        into = Vector3.Normalize(into);
        b.BackDir = -into; b.BackUntil = now + 0.6;
        Shun(b, into, now + 6);
        if (now < b.AvoidUntil && Vector3.Dot(b.AvoidDir, into) > 0.3f) Shun(b, b.AvoidDir, now + 6);
        b.AvoidUntil = -100; b.AvoidCheckT = -100;
        Failed(b, now, "it flew into something");
        if (now - b.BumpLoggedAt > 10) { b.BumpLoggedAt = now; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' hit something: it backs off and keeps off that way for 6 s"); }
    }

    /// <summary>The way its AI flies it (want: velocity, world), turned round what's in the way to its goal, and slowed
    /// for what's ahead so it can stop in time (in space nothing slows it but its own thrusters).</summary>
    static Vector3 AvoidInFlight(Session server, Body b, Vector3D where, Vector3 up, Vector3 want, Vector3D goal, double now)
    {
        if (!AvoidOn) return want;
        if (now < b.BackUntil) return b.BackDir * 3f;   // (backing off what it hit)
        if (now < b.HoldUntil) return Vector3.Zero;     // (got nowhere: hovering a while)
        float speed = want.Length();
        float goalDist = (float)(goal - where).Length();
        float vel = b.FlyVel.Length();
        // its drift: in space it keeps going until its thrusters stop it, whichever way it was asked
        if (vel > 2f && now - b.AheadT >= 0.25)
        {
            var vd = b.FlyVel / vel;
            if (speed < 0.5f || Vector3.Dot(vd, want / speed) < 0.9f)
            {
                float r = MathF.Min(200f, StopDist(b, vel) + 3f);
                float f = Clearance(server, b, where, up, vd, r);
                if (f < r) { b.AheadFree = f; b.AheadDir = vd; b.AheadT = now; }
            }
        }
        if (speed < 0.5f) return SlowFor(b, want, now);
        var d = want / speed;
        if (Vector3.Dot(d, up) < -0.5f && b.FlyG.LengthSquared() > 0.0025f) return SlowFor(b, want, now);   // (coming down in gravity: GroundBelow sees to it)
        // headway toward its goal: none for 2.5 s, the way it was taking is kept off a while
        if (goalDist < b.GoalBest - 1f || (goal - b.GoalSeen).LengthSquared() > 25) { b.GoalBest = goalDist; b.GoalBestT = now; b.GoalSeen = goal; }
        else if (now - b.GoalBestT > 2.5 && goalDist > 6f)
        {
            Shun(b, now < b.AvoidUntil ? b.AvoidDir : d, now + 6);
            b.AvoidUntil = -100; b.AvoidCheckT = -100;
            b.GoalBest = goalDist; b.GoalBestT = now;
            Failed(b, now, "no headway");
            if (now - b.AvoidLoggedAt > 10) { b.AvoidLoggedAt = now; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' gets nowhere toward its goal ({goalDist:0} m off): it tries another way"); }
            if (now < b.HoldUntil) return Vector3.Zero;
        }
        float detour = MathF.Min(MathF.Max(speed, 4f), 12f);
        if (now < b.AvoidUntil)
        {
            // on its way round: kept until the way to its goal is clear again (felt 4 times a second) or its time is up
            if (now - b.AvoidCheckT >= 0.25)
            {
                b.AvoidCheckT = now;
                float r = FeelReach(b, MathF.Max(speed, vel), goalDist);
                if (!IsShunned(b, d, now) && Clearance(server, b, where, up, d, r) >= r) { b.AvoidUntil = -100; return SlowFor(b, want, now); }
                float ra = FeelReach(b, detour, float.MaxValue);
                float fa = Clearance(server, b, where, up, b.AvoidDir, ra);
                if (fa < MathF.Min(ra, Margin(b) + 3f)) b.AvoidUntil = -100;   // (its way round is shut too: pick again now)
                else { b.AheadFree = fa; b.AheadDir = b.AvoidDir; b.AheadT = now; }
            }
            if (now < b.AvoidUntil) return SlowFor(b, b.AvoidDir * detour, now);
        }
        else if (now - b.AvoidCheckT < 0.25) return SlowFor(b, want, now);
        b.AvoidCheckT = now;
        float reach = FeelReach(b, MathF.Max(speed, vel), goalDist);
        float free = IsShunned(b, d, now) ? 0f : Clearance(server, b, where, up, d, reach);
        if (free >= reach) return SlowFor(b, want, now);
        b.AheadFree = free; b.AheadDir = d; b.AheadT = now;

        // blocked: the clear way nearest the one asked (round either side, over, under, back out), held 1.5 s
        var flat = d - up * Vector3.Dot(d, up);
        if (flat.LengthSquared() < 0.04f)
        {
            var toGoal = (Vector3)(goal - where); toGoal -= up * Vector3.Dot(toGoal, up);
            flat = toGoal.LengthSquared() > 1f ? toGoal : b.FlyHeading - up * Vector3.Dot(b.FlyHeading, up);
            if (flat.LengthSquared() < 1e-4f) flat = Vector3.Cross(up, Vector3.Transform(Vector3.Right, b.FlyRot));
        }
        flat = Vector3.Normalize(flat);
        bool space = b.FlyG.LengthSquared() < 0.0025f;
        Vector3 Round(float deg) => Vector3.Transform(flat, Quaternion.CreateFromAxisAngle(up, deg * MathF.PI / 180f));
        var ways = new List<Vector3> { flat, Vector3.Normalize(flat + up), up };
        if (space) { ways.Add(Vector3.Normalize(flat - up)); ways.Add(-up); }   // (in space under it is as good as over it)
        foreach (float a in new[] { 35f, -35f, 70f, -70f, 110f, -110f })
        {
            ways.Add(Round(a));
            if (MathF.Abs(a) < 80f) { ways.Add(Vector3.Normalize(Round(a) + up * 0.5f)); if (space) ways.Add(Vector3.Normalize(Round(a) - up * 0.5f)); }
        }
        ways.Add(-flat);
        float look = Math.Clamp(StopDist(b, detour) + 8f, 10f, 40f);
        float h = MathF.Max(1.5f, b.Design.Height);
        bool climbing = Vector3.Dot(d, up) > 0.3f;   // (to get up there: a way out from under what's over it, open above)
        Vector3? best = null; float bestScore = float.MinValue, bestFree = 0f;
        bool recent = now - b.AvoidUntil < 1.0;   // (just off a way round: the same side again, not the other)
        foreach (var c in ways)
        {
            float r = Clearance(server, b, where, up, c, look);
            if (r < look * 0.6f) continue;
            float score = r / look * 1.5f + Vector3.Dot(c, d) + (recent ? 0.5f * Vector3.Dot(c, b.AvoidDir) : 0f)
                          - (IsShunned(b, c, now) ? 3f : 0f) - (vel > 2f ? 0.5f * MathF.Max(0f, -Vector3.Dot(c, b.FlyVel / vel)) : 0f);
            if (climbing && Vector3.Dot(c, up) < 0.7f && Clearance(server, b, where + (Vector3D)(c * (r * 0.8f)), up, up, h + 4f) >= h + 4f) score += 1f;
            if (score > bestScore) { bestScore = score; best = c; bestFree = r; }
        }
        var way = best ?? -d;   // (nothing clear: back the way it came, slowly)
        b.AvoidDir = way; b.AvoidUntil = now + 1.5;
        if (best != null) { b.AheadFree = bestFree; b.AheadDir = way; b.AheadT = now; }
        if (now - b.AvoidLoggedAt > 10)
        {
            b.AvoidLoggedAt = now;
            string how = best == null ? "back the way it came (no clear way)" : Vector3.Dot(way, up) > 0.7f ? "up over it" : Vector3.Dot(way, up) < -0.7f ? "down under it"
                : Vector3.Dot(way, flat) < -0.5f ? "back out" : (Vector3.Dot(way, Vector3.Cross(flat, up)) > 0 ? "round it to the right" : "round it to the left") + (Vector3.Dot(way, up) > 0.2f ? ", climbing" : Vector3.Dot(way, up) < -0.2f ? ", dropping" : "");
            ModLog.Write($"grid npcs: a flying '{b.Design.Name}' meets something in its way ({free:0} m ahead, it looks {reach:0} m ahead at {MathF.Max(speed, vel):0} m/s, braking {b.BrakeAccel:0} m/s^2; its goal {goalDist:0} m off): it goes {how}");
        }
        return SlowFor(b, way * (best == null ? 3f : detour), now);
    }

    /// <summary>Its asked velocity slowed toward what it last felt ahead, so its own thrusters can stop it short of it.</summary>
    static Vector3 SlowFor(Body b, Vector3 want, double now)
    {
        if (now - b.AheadT > 0.6 || b.AheadFree >= float.MaxValue / 2) return want;
        float toward = Vector3.Dot(want, b.AheadDir);
        if (toward <= 0f) return want;
        float room = MathF.Max(0f, b.AheadFree - Margin(b));
        float most = MathF.Sqrt(2f * MathF.Max(0.5f, b.BrakeAccel) * room) * 0.8f;
        return toward > most ? want - b.AheadDir * (toward - most) : want;
    }

    /// <summary>
    /// How far it can go that way (up to reach) before any of it meets something: rays from its feet, middle and top, and
    /// either side of its middle (its own grids and NPC aside, characters too).
    /// </summary>
    static float Clearance(Session server, Body b, Vector3D where, Vector3 up, Vector3 dir, float reach)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return reach;
        float h = MathF.Max(1.5f, b.Design.Height);
        if (b.HalfWidth <= 0)
        {
            float w = 0.75f;
            foreach (var m in b.RestM ?? Array.Empty<Matrix>()) w = MathF.Max(w, MathF.Abs(m.Translation.X) + 0.75f);
            b.HalfWidth = MathF.Min(w, h * 0.6f);
        }
        var across = Vector3.Cross(dir, up);
        if (across.LengthSquared() < 0.01f) across = Vector3.Cross(dir, Vector3.Transform(Vector3.Right, b.FlyRot));
        across = across.LengthSquared() > 1e-6f ? Vector3.Normalize(across) : Vector3.Right;
        // a 3 x 3 of rays over its front: feet, middle and top, each at its middle and either side (5 rays let a beam or a
        // corner slip between them)
        Span<Vector3D> from = stackalloc Vector3D[9];
        float[] heights = { MathF.Min(0.6f, h * 0.2f), h * 0.5f, h - 0.2f };
        int k0 = 0;
        foreach (float y in heights)
            for (int s2 = -1; s2 <= 1; s2++)
                from[k0++] = where + (Vector3D)(up * y + across * (b.HalfWidth * s2));
        using var ignored = default(Buffer<DEntity>);
        foreach (var g in b.Grids ?? Array.Empty<Entity>()) if (Live(g)) ignored.Add(g.DEntity);
        if (Live(b.Npc)) ignored.Add(b.Npc.DEntity);
        float near = reach;
        for (int k = 0; k < from.Length; k++)
        {
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = from[k], Direction = dir * reach, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, default(CollisionPreset));
            for (int i = 0; i < buffer.Count; i++)
            {
                float dist = (float)(buffer[i].Position - from[k]).Length();
                if (dist >= near) continue;
                Entity e = null;
                try { e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, buffer[i].Body)); } catch { }
                var top = e?.GetTopLevelParent() ?? e;
                if (top != null && (top == b.Npc || (b.Grids != null && b.Grids.Contains(top)) ||
                                    top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null)) continue;
                near = dist;
            }
        }
        return near;
    }

    /// <summary>
    /// On foot, no headway toward its target for 6 s while it can't shoot it from there (out of its guns' reach or out of
    /// sight): a deck over it, a wall its NPC's path can't get round. (Landed a moment ago, or close by: not yet.)
    /// </summary>
    static bool WalkStuck(Body b, WorldTransform at, Vector3D target, double now)
    {
        float d = (float)(target - at.Position).Length();
        if (b.Target != b.WalkFor || now - b.LandedAt < 6 || b.Held)
        {
            b.WalkFor = b.Target; b.WalkBest = d; b.WalkBestT = now;
            return false;
        }
        if (d < b.WalkBest - 1.5f || d < 10f || (b.TargetSeen && d <= GunReach(b) * 0.9f))
        {
            b.WalkBest = MathF.Min(b.WalkBest, d); b.WalkBestT = now;
            return false;
        }
        return now - b.WalkBestT > 6;
    }

    /// <summary>An ally following the player: no headway toward its place for 8 s, more than 12 m from it.</summary>
    static bool FollowStuck(Body b, float off, double now)
    {
        if (off < 12f || now - b.LandedAt < 6 || off < b.FollowBest - 1.5f || now - b.FollowBestT > 30)
        {
            b.FollowBest = off; b.FollowBestT = now;
            return false;
        }
        return now - b.FollowBestT > 8;
    }
}
