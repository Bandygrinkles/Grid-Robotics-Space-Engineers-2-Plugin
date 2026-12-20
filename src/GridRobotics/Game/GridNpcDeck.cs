using System;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A body walks on a ship as on the ground, moving or not.
///
/// Its deck is the loose grid its NPC stands on (the game's own support contact). On one:
/// - its NPC is held to the deck as a player's boots are: never going off it faster than it walks, nor flung up off it;
/// - its grids meet no grid (with grid_npc_walk_hits_grids on; off, they never do): moved by the mod, they would shove the
///   ship under them as if they weighed nothing;
/// - its pace is reckoned on the deck (its legs stride as it walks on it, not as the ship flies);
/// - the fall guard leaves it be (a ship going down isn't the ground giving way).
/// Its feet lock only when told: its pilot's P, the Mech Command Pad's Park, a Grid Warp of the deck (HoldForWarp).
/// </summary>
public static partial class GridNpc
{
    static bool _deckErrLogged, _deckLogged, _deckHoldLogged;
    const double DeckKeep = 0.75;   // s a deck is kept with no contact (a step, a bump: it is still on it)

    sealed partial class Body
    {
        public Entity Deck; public double DeckSeenAt = -100; public int DeckHolds;
        public Entity LastDeck; public double LastDeckAt = -100;   // the deck it was on last, and when
        public Entity FlyRef;                                       // in the air: the ship its dampeners keep it to (its relative dampeners)
        public Vector3 LedgeDir; public double LedgeUntil = -100, LedgeLookAt = -100;   // a drop ahead of it (its own AI walking): no further that way
        public Entity SampleDeck; public Vector3 SampleLocal; public Vector3D SampleDeckPos;   // its pace's last sample, in its deck's frame
    }

    /// <summary>The loose grid (top level) its NPC stands on, else null.</summary>
    static Entity DeckUnder(Body b)
    {
        if (!Live(b.Npc) || !b.Npc.Data.TryGet<Keen.VRage.Physics.Character.CharacterSupportData>(out var sd)) return null;
        var scene = b.Npc.Scene;
        var contacts = sd.CharacterContacts;
        for (int i = 0; i < contacts.Count; i++)
        {
            var c = contacts[i];
            if (!c.IsSupportContact) continue;
            Entity e = null;
            try { e = Entity.TryGetFromDataEntity(new DEntityContext(scene, c.Entity)); } catch { }
            var top = GearTop(e);
            if (top != null && !BodyGrids.Contains(top) && LooseGrid(top)) return top;
        }
        return null;
    }

    /// <summary>How fast a grid's point goes (its spin counted), world.</summary>
    static Vector3 PointVel(Entity grid, Vector3D p)
    {
        if (grid == null || !grid.Data.TryGet<RigidBodyData>(out var rb)) return Vector3.Zero;
        var wt = grid.Data.GetWorldTransform();
        var com = wt.Position;
        try { if (grid.Data.TryGet<RigidBodyMassProperties>(out var mp)) com += (Vector3D)Vector3.Transform(mp.CenterOfMass, wt.Orientation); } catch { }
        var v = rb.LinearVelocity + Vector3.Cross(rb.AngularVelocity, (Vector3)(p - com));
        return float.IsFinite(v.LengthSquared()) ? v : Vector3.Zero;
    }

    /// <summary>Each body tick: its deck found (or lost), its NPC held to it.</summary>
    static void DeckTick(Session server, Body b, double now)
    {
        bool walking = b.Ready && !b.Released && !b.Flying && !b.Riding && !b.OnPhysics && !b.Legless && !b.Fallen && b.Grids != null && Live(b.Npc);
        Entity deck = null;
        if (walking)
        {
            var under = DeckUnder(b);
            if (under != null) { deck = under; b.DeckSeenAt = now; b.LastDeck = under; b.LastDeckAt = now; }
            else if (b.Deck != null && Live(b.Deck) && now - b.DeckSeenAt < DeckKeep) deck = b.Deck;
        }
        if (!ReferenceEquals(deck, b.Deck))
        {
            bool changesLayer = walking && (b.Deck == null) != (deck == null);
            var was = b.Deck;
            b.Deck = deck;
            if (changesLayer && WalkCollides && WalkHitsGrids) try { WalkLayer(b); } catch (Exception e) { ModLog.Error("grid npc: its collision on a deck", e); }
            if (!_deckLogged && deck != null)
            {
                _deckLogged = true;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' walks on '{deck.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName}' (a loose grid): its NPC held to the deck as it moves, its pace counted on it, its feet lock only when told (its pilot's P, the pad's Park, a warp)");
            }
        }
        if (deck != null) HoldToDeck(b, deck);
        else if (walking) HoldFallSpeed(b);
        if (walking && !b.Piloted && !b.CustomDriving) try { LedgeGuard(server, b, now); } catch (Exception e) { if (!_ledgeErrLogged) { _ledgeErrLogged = true; ModLog.Error("grid npc: its ledge guard", e); } }
    }

    static bool _ledgeLogged, _ledgeErrLogged;

    /// <summary>The ground under a point (a deck, a grid, the terrain: not this body, characters or loose items), looking
    /// down from it along -up, or null.</summary>
    static Vector3D? FloorFrom(Session server, Vector3D from, Vector3 up, float length, Body b)
    {
        var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
        if (physics == null) return from;   // (no physics to ask: taken as ground)
        using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit>);
        Keen.VRage.Library.Memory.BufferReference<Keen.VRage.Physics.Queries.SweepQueryHit> hitsRef = hits;
        var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = from, Direction = -up * MathF.Max(1f, length) };
        physics.CastRay(hitsRef, in args, default(Keen.VRage.Physics.CollisionPreset));
        Vector3D? best = null; double bestD = double.MaxValue;
        for (int i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            double d = (h.Position - from).LengthSquared();
            if (d >= bestD) continue;
            Entity e = null;
            try { e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, h.Body)); } catch { }
            var top = e?.GetTopLevelParent() ?? e;
            if (top == null) continue;
            if (BodyGrids.Contains(top) || (b?.Grids != null && Array.IndexOf(b.Grids, top) >= 0) || (b != null && top == b.Npc)) continue;
            if (top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>() != null
                || top.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) continue;
            best = h.Position; bestD = d;
        }
        return best;
    }

    /// <summary>
    /// A spot for a body to walk to with ground under it: the one given, else the first on the way from it to the player
    /// (who stands on something), else the player's own. (a follower's spot was past a deck's edge.)
    /// </summary>
    internal static Vector3D GroundedSpot(Session server, Entity npc, Vector3D place, Vector3D player, Vector3 up)
    {
        Body b = null;
        foreach (var x in Bodies) if (x.Npc == npc) { b = x; break; }
        float drop = MathF.Max(3f, (b?.Design.Height ?? 2f) * 0.4f);
        try
        {
            for (int k = 0; k <= 4; k++)
            {
                var p = place + (player - place) * (k / 4.0);
                if (FloorFrom(server, p + (Vector3D)(up * 3f), up, 3f + drop, b).HasValue) return p;
            }
        }
        catch { return place; }
        return player;
    }

    /// <summary>
    /// Walked by its own AI (no pilot): never off a drop. The ground a step or two ahead the way it goes is looked for
    /// (every few frames); none there within a drop it could step down (its height's 40 %, 3 m at least), it goes no
    /// further that way: its NPC's speed that way is taken off, so it stops at the edge. A pilot still walks off where
    /// they like.
    /// </summary>
    static void LedgeGuard(Session server, Body b, double now)
    {
        if (!b.Npc.Data.TryGet<RigidBodyData>(out var rb)) return;
        var wt = b.Npc.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, wt.Orientation);
        var v = rb.LinearVelocity;
        var dv = b.Deck != null && Live(b.Deck) ? PointVel(b.Deck, wt.Position) : Vector3.Zero;
        var rel = v - dv;
        var flat = rel - up * Vector3.Dot(rel, up);
        float speed = flat.Length();
        if (!float.IsFinite(speed) || speed < 0.3f) return;
        var dir = flat / speed;
        if (now - b.LedgeLookAt >= 0.1)
        {
            b.LedgeLookAt = now;
            float h = b.Design.Height;
            float reach = MathF.Max(1.5f, speed * 0.6f) + MathF.Min(3f, h * 0.2f);
            float drop = MathF.Max(3f, h * 0.4f);
            var probe = wt.Position + (Vector3D)(dir * reach);
            if (!FloorFrom(server, probe + (Vector3D)(up * 2f), up, 2f + drop, b).HasValue)
            {
                b.LedgeDir = dir; b.LedgeUntil = now + 0.5;
                if (!_ledgeLogged) { _ledgeLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' walking by itself stops at a drop ({reach:0.0} m ahead, no ground within {drop:0.0} m): it goes no further that way (a pilot still can)"); }
            }
        }
        if (now > b.LedgeUntil) return;
        float toward = Vector3.Dot(flat, b.LedgeDir);
        if (toward <= 0f) return;
        rb.LinearVelocity = v - b.LedgeDir * toward;
        b.Npc.Data.Set(rb);
    }

    static bool _fallCapLogged;

    /// <summary>
    /// On foot and falling (off a ship, no thrusters): its NPC never falls past the flight's top speed (MaxFlySpeed, under
    /// the game's 300 m/s): past it the body's grids trail behind it and it looks torn apart.
    /// </summary>
    static void HoldFallSpeed(Body b)
    {
        if (!b.Npc.Data.TryGet<RigidBodyData>(out var rb)) return;
        var v = rb.LinearVelocity;
        float s2 = v.LengthSquared(), max = MaxFlySpeed;
        if (!float.IsFinite(s2) || s2 <= max * max) return;
        rb.LinearVelocity = v * (max / MathF.Sqrt(s2));
        b.Npc.Data.Set(rb);
        if (!_fallCapLogged) { _fallCapLogged = true; ModLog.Write($"grid npcs: a falling '{b.Design.Name}' NPC is held to {max:0} m/s (tuning grid_npc_max_speed)"); }
    }

    /// <summary>
    /// Its NPC held to the deck, as a player's boots hold them: going off it no faster than it walks, and never flung up
    /// off it (falling is left alone). The game carries a character standing on a moving grid; this only catches it when
    /// something shoves it (its NPC went 42 m/s across the deck and off the ship).
    /// </summary>
    static void HoldToDeck(Body b, Entity deck)
    {
        if (!b.Npc.Data.TryGet<RigidBodyData>(out var rb)) return;
        var wt = b.Npc.Data.GetWorldTransform();
        var dv = PointVel(deck, wt.Position);
        var rel = rb.LinearVelocity - dv;
        if (!float.IsFinite(rel.LengthSquared())) return;
        var up = Vector3.Transform(Vector3.Up, wt.Orientation);
        float vert = Vector3.Dot(rel, up);
        var flat = rel - up * vert;
        float maxFlat = b.TopSpeed * 1.3f + 2f, maxUp = 3f;
        float fl = flat.Length();
        bool fix = false;
        if (fl > maxFlat) { flat *= maxFlat / fl; fix = true; }
        if (vert > maxUp) { vert = maxUp; fix = true; }
        if (!fix) return;
        rb.LinearVelocity = dv + flat + up * vert;
        b.Npc.Data.Set(rb);
        b.DeckHolds++;
        if (!_deckHoldLogged)
        {
            _deckHoldLogged = true;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' NPC was going {fl:0.0} m/s across its deck and {MathF.Max(0f, Vector3.Dot(rel, up)):0.0} m/s up off it: held to it (at most {maxFlat:0.0} m/s across, {maxUp:0} up)");
        }
    }

    const float FlyRefRange = 400f;   // m from the ship's middle: farther, it flies on its own again
    static bool _flyRefLogged;

    /// <summary>
    /// In the air, the velocity its dampeners hold it to: the ship it took off or walked off from (within 10 s), as a
    /// ship's relative dampeners do. Its pilot's keys and its AI's goal are on that ship; it lets go of it when it lands,
    /// or once it is FlyRefRange off it.
    /// </summary>
    static Vector3 FlyRefVel(Body b, Vector3D where, double now)
    {
        if (!b.Flying) return Vector3.Zero;
        string name = Hud.Name(b.Design.Name);
        if (b.FlyRef == null && b.LastDeck != null && Live(b.LastDeck) && now - b.LastDeckAt < 10.0 && LooseGrid(b.LastDeck)
            && (b.LastDeck.Data.GetWorldTransform().Position - where).Length() < FlyRefRange)
        {
            b.FlyRef = b.LastDeck;
            string ship = b.FlyRef.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName.ToString() ?? "its ship";
            Notices.Enqueue($"'{name}' flies relative to '{Hud.Name(ship, 18)}'");
            if (!_flyRefLogged) { _flyRefLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' keeps to '{ship}' (relative dampeners: what it is asked is on that ship; it lets go when it lands or {FlyRefRange:0} m off it)"); }
        }
        if (b.FlyRef == null) return Vector3.Zero;
        if (!Live(b.FlyRef) || !LooseGrid(b.FlyRef) || (b.FlyRef.Data.GetWorldTransform().Position - where).Length() > FlyRefRange)
        {
            b.FlyRef = null; b.LastDeck = null;
            Notices.Enqueue($"'{name}' flies on its own (far from the ship)");
            return Vector3.Zero;
        }
        return PointVel(b.FlyRef, where);
    }

    /// <summary>Its NPC going as the deck under it goes (let go off a ride on it).</summary>
    static void GoWithDeck(Body b, Entity deck)
    {
        try
        {
            if (!Live(b.Npc) || !b.Npc.Data.TryGet<RigidBodyData>(out var rb)) return;
            rb.LinearVelocity = PointVel(deck, b.Npc.Data.GetWorldTransform().Position);
            b.Npc.Data.Set(rb);
        }
        catch { }
    }

    /// <summary>Its pace's sample taken here (in its deck's frame too, when it stands on one).</summary>
    static void Sampled(Body b, Vector3D pos, double now)
    {
        b.SamplePos = pos; b.SampleT = now;
        b.SampleDeck = null;
        if (b.Deck != null && Live(b.Deck))
        {
            b.SampleDeck = b.Deck; b.SampleDeckPos = pos;
            b.SampleLocal = InFrame(b.Deck.Data.GetWorldTransform(), new WorldTransform(pos, Quaternion.Identity)).Pos;
        }
    }

    /// <summary>Where its last sample is now: carried on with its deck if it was taken on the deck it is still on.</summary>
    static Vector3D SampleCarried(Body b)
    {
        if (b.SampleDeck != null && ReferenceEquals(b.SampleDeck, b.Deck) && Live(b.Deck) && b.SampleDeckPos == b.SamplePos)
            return OutOfFrame(b.Deck.Data.GetWorldTransform(), b.SampleLocal, Quaternion.Identity).Position;
        return b.SamplePos;
    }

    /// <summary>
    /// Server: a Grid Warp is taking these grids (ShipWarp): the player's bodies standing on them hold on by a foot and
    /// ride along until the warp is over (ShipHoldTick). Bodies with no foot gear are carried at the jump all the same
    /// (CarryBodiesWith).
    /// </summary>
    internal static void HoldForWarp(ICollection<Entity> grids)
    {
        if (grids == null || grids.Count == 0) return;
        double now = ServerClock.Elapsed.TotalSeconds;
        foreach (var b in Bodies)
        {
            try
            {
                if (!b.Ready || b.Released || !b.Ally || b.Flying || b.Legless || b.Riding || b.Piloted || b.FootGears.Count == 0) continue;
                Entity on = b.Deck != null && grids.Contains(b.Deck) ? b.Deck : null;
                if (on == null)
                    foreach (var f in b.FootGears)
                    {
                        if (!Live(f.Block) || b.Detached[f.Part]) continue;
                        Entity r = null;
                        try { r = f.Comp.ReadyToLockEntity; } catch { }
                        var t = GearTop(r);
                        if (t != null && grids.Contains(t)) { on = t; break; }
                    }
                if (on == null) continue;
                b.ShipHold = true; b.ShipOn = on; b.ShipHoldAt = now; b.ShipStillSince = now;
                string name = Hud.Name(b.Design.Name);
                Notices.Enqueue($"'{name}' holds on: its ship warps");
                ModLog.Write($"grid npcs: a '{b.Design.Name}' stands on '{on.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName}' as it is warped: one foot locks and it rides along until the warp is over");
            }
            catch (Exception e) { ModLog.Error("grid npc: holding on for a warp", e); }
        }
    }
}
