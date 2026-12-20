using System;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Loop Throw in GK. As a part is let go, every part moving on the physics is kept as it is that moment: its place, its
/// speed and spin, the joints locked between held parts that fly as one, which parts fly. Every Throw Loop Time seconds
/// after (while nothing is held by the mouse) they are put back exactly so and given those speeds again: the throw plays
/// again on the game's physics, lands on the floor and comes to rest, the same each time. Let go again, the new throw is
/// the one that plays. Held parts that didn't move stay held.
/// </summary>
public static partial class GridNpc
{
    sealed class GkThrowShot
    {
        public WorldTransform?[] At; public Vector3[] V, W; public float?[] Lock; public HashSet<int> Flying;
    }

    sealed partial class GkCopy
    {
        public bool LoopOn; public float LoopTime = 5f;
        public GkThrowShot Throw; public double LoopNext = -1; public int ThrowPending;
    }

    static bool _gkLoopLogged;

    /// <summary>A part let go with Loop Throw on: the throw as it is now is kept, to be played again.</summary>
    static void GkThrowTake(GkCopy c, double now)
    {
        int n = c.Grids.Length;
        var t = new GkThrowShot { At = new WorldTransform?[n], V = new Vector3[n], W = new Vector3[n], Lock = new float?[n], Flying = c.Flying != null ? new HashSet<int>(c.Flying) : null };
        int moving = 0;
        for (int i = 0; i < n; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g) || !g.Data.Has<IsSimulated>()) continue;   // (held still, or frozen: stays as it is)
            t.At[i] = g.Data.GetWorldTransform();
            if (g.Data.TryGet<RigidBodyData>(out var rb)) { t.V[i] = rb.LinearVelocity; t.W[i] = rb.AngularVelocity; }
            moving++;
            if (i == 0 || c.Joints[i] == null || !c.HeldNow[i]) continue;
            try
            {
                var pc = ConstraintOf(c.Joints[i]);
                if (pc != null && pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) t.Lock[i] = h.MinAngularLimit;   // (locked: both its limits at the angle)
            }
            catch { }
        }
        if (moving == 0) { c.Throw = null; c.LoopNext = -1; return; }   // (nothing moves: nothing to play again)
        c.Throw = t; c.LoopNext = now + c.LoopTime; c.ThrowPending = 0;
        if (!_gkLoopLogged)
        {
            _gkLoopLogged = true;
            ModLog.Write($"rig editor (GK): Loop Throw: the throw as it was let go ({moving} part(s) moving) plays again every {c.LoopTime:0.#} s");
        }
    }

    /// <summary>Each tick: a looped throw's speeds given again once its parts are on the physics; its time up (nothing held
    /// by the mouse), it starts over.</summary>
    static void GkLoopTick(GkCopy c, double now)
    {
        if (!c.LoopOn || c.Throw == null) return;
        if (c.DragPart >= 0) { c.LoopNext = now + c.LoopTime; return; }   // (a part held by the mouse: the loop waits; let go, that throw is the new one)
        if (c.ThrowPending > 0)
        {
            // (put back off the physics; on it again (GkHolds), its speeds as it was thrown)
            var t = c.Throw;
            for (int i = 0; i < c.Grids.Length && i < t.At.Length; i++)
            {
                if (t.At[i] == null) continue;
                var g = c.Grids[i];
                if (g == null || !Live(g) || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
                rb.LinearVelocity = t.V[i]; rb.AngularVelocity = t.W[i];
                g.Data.Set(rb);
            }
            c.ThrowPending--;
            return;
        }
        if (now >= c.LoopNext) GkLoopReset(c, now);
    }

    /// <summary>The throw put back where it was let go: its moving parts in their places then, off the physics for a tick (so
    /// nothing carries them on while they are put there), their locked joints at the same angles; then their speeds again.</summary>
    static void GkLoopReset(GkCopy c, double now)
    {
        var t = c.Throw;
        if (t == null) return;
        c.Flying = t.Flying != null ? new HashSet<int>(t.Flying) : null;
        c.FlightSettle = 0; c.ReleasedAt = c.Flying != null ? now : -1; c.RestTicks = 0;
        if (c.PinnedAt == null || c.PinnedAt.Length != c.Grids.Length) c.PinnedAt = new WorldTransform?[c.Grids.Length];
        var placeTo = new WorldTransform?[c.Grids.Length];   // (set there again each tick until all are there: GkPlacing)
        for (int i = 0; i < c.Grids.Length && i < t.At.Length; i++)
        {
            if (t.At[i] is not WorldTransform at) continue;
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            try
            {
                // (one with a docked part locked to it comes off the physics a tick later, and is set there then: GkPlacing,
                // GridNpcGkWeld.cs)
                if (GkSimOff(c, i)) g.Data.SetWorldTransform(in at);
                placeTo[i] = at;
                c.PinnedAt[i] = null;
                if (i == 0 || c.Joints[i] == null) continue;
                var pc = ConstraintOf(c.Joints[i]);
                if (pc == null || !pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) continue;
                if (t.Lock[i] is float a) { h.MaxAngularLimit = float.MaxValue; h.MinAngularLimit = a; h.MaxAngularLimit = a; c.HeldNow[i] = true; }
                else if (c.HeldNow[i]) { h.MinAngularLimit = float.MinValue; h.MaxAngularLimit = c.Limits[i].Max; h.MinAngularLimit = c.Limits[i].Min; c.HeldNow[i] = false; }
            }
            catch { }
        }
        // (nothing on the physics until every part of it is back where it was let go: a part set there part way would be
        // thrown again off its joint. GridNpcGkCalm.cs)
        c.PlaceTo = placeTo; c.PlaceTicks = 0;
        c.ThrowPending = 2;   // (the next two ticks, once the physics has them again: their speeds)
        c.LoopNext = now + c.LoopTime;
    }
}
