// Gravity Waves: the Tractor Beam Turret, a player's side (runs only on players' computers, compiled against the
// simulation scripts). Each Tractor Beam Turret's head in the player's scene (its tipping part: the game's turret
// controllable, which knows its block): while its turret holds a grid (the server's side, TractorTurret.StateAt), the beam
// from the orb's front axle's tip to where it grips the grid, drawn with the game's 3D UI as the gun's (GravityBeamDraw)
// in the turret's light's colour (its control panel's colour picker: LightComponent.LightColor; black: the gravity
// generator's green); a shot's flash (red to what it may not take, a moment to what it isn't); its orb spinning fast
// while it holds (the game's animation override). Its orb and gimbal ring glow in the palette colour nearest its light's
// (GravityGunLights moves the parts; this tells it the colour).
// The Ship Gravity Wave Gun the same way (ShipGun: each one in the player's scene, by its composition): its beam from its orb's
// front axle's tip (where the server's hold says its beam leaves, in the block's space), its orb in its light's colour.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Client.WorldObjects.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Gravity;

/// <summary>The Tractor Beam Turret's player side: its beam, its flashes, its orb's spin.</summary>
public static partial class TractorTurretClient
{
    /// <summary>A Tractor Beam Turret's head in the player's scene.</summary>
    private sealed class View
    {
        public Entity Head, Block, Turntable;
        public bool Ship;   // a Ship Gravity Wave Gun (its head is its block)
        public int Colour = -1;   // the palette colour its glow shows
        public long SeenAt;
        public bool Spinning;
        public Entity Grid;   // the player's copy of the held grid
        public int GridFor = -1;   // (the hold it was found for: TractorTurret.State.HoldId)
        public bool Looking;   // finding it (FindHeld looks at every grid in the frame after a search starts)
        public Vector3D LookAt;
        public Entity Best;
        public double BestDistance;
        public long LookedAt;
        public int Beams;
    }

    private static readonly ConcurrentDictionary<Entity, View> Views = new();   // each Tractor Beam Turret's head
    private static readonly ConcurrentDictionary<Entity, bool> Others = new();   // other turrets' heads (not looked at again)
    private static readonly ConcurrentDictionary<Entity, bool> OtherWeapons = new();   // other weapon blocks (not looked at again)
    private static readonly ConcurrentDictionary<Entity, long> Broken = new();   // heads that threw (taken apart): left alone a while
    private static readonly object Look = new();   // guards the searches
    private static volatile bool _looking;
    private static long _cleanedAt;

    /// <summary>After the game has placed everything for the frame.</summary>
    [After(typeof(TransformsFinalized))]
    private class TractorClientLate : JobGroup
    {
    }

    /// <summary>Each turret's head in the player's scene (the game's turret controllable is on it): a Tractor Beam
    /// Turret's is kept, any other's is known not to be (each looked at once).</summary>
    [TractorClientLate]
    [MustHave(typeof(AutomatedWeaponBlockToolControllableComponent))]
    private static void Head(Entity head)
    {
        try
        {
            if (Views.TryGetValue(head, out View known))
            {
                known.SeenAt = GravityLink.Now;
                return;
            }

            if (Others.ContainsKey(head) || !Whole(head))
                return;

            if (Broken.TryGetValue(head, out long brokeAt))
            {
                if (GravityLink.Now - brokeAt < 10000)
                    return;   // (it threw: a turret being taken apart; looked at again after a while)

                Broken.TryRemove(head, out _);
            }

            Entity block = BlockOf(head);
            if (block == null)
                return;   // (not in its block yet: looked at again next frame)

            if (block.GetComposition()?.Guid != TractorIds.ClientComposition)   // (a Tractor Beam Turret: by its composition)
            {
                Others[head] = true;
                return;
            }

            Views[head] = new View { Head = head, Block = block, Turntable = head.TryGet<HierarchyComponent>()?.Parent, SeenAt = GravityLink.Now };
            GravityLog.Once("tractor-head", "tractor turret: its head found in the player's scene (its beam is drawn from it)");
        }
        catch (Exception e)
        {
            Broken[head] = GravityLink.Now;   // (a head taken apart under it: left alone a while, not an error each frame)
            GravityLog.Failed("TractorTurretClient.Head", e);
        }
    }

    /// <summary>Each weapon block in the player's scene: a Ship Gravity Wave Gun is kept (its beam drawn from it), any other
    /// known not to be (each looked at once).</summary>
    [TractorClientLate]
    [MustHave(typeof(ProjectileWeaponEffectsComponent))]
    private static void ShipGun(Entity block)
    {
        try
        {
            if (Views.TryGetValue(block, out View known))
            {
                known.SeenAt = GravityLink.Now;
                return;
            }

            if (OtherWeapons.ContainsKey(block) || !Whole(block))
                return;

            if (Broken.TryGetValue(block, out long brokeAt))
            {
                if (GravityLink.Now - brokeAt < 10000)
                    return;

                Broken.TryRemove(block, out _);
            }

            if (block.GetComposition()?.Guid != ShipGunIds.ClientComposition)   // (a Ship Gravity Wave Gun: by its composition)
            {
                OtherWeapons[block] = true;
                return;
            }

            Views[block] = new View { Head = block, Block = block, Ship = true, SeenAt = GravityLink.Now };
            GravityLog.Once("ship-gun-view", "ship gravity gun: found in the player's scene (its beam is drawn from it)");
        }
        catch (Exception e)
        {
            Broken[block] = GravityLink.Now;
            GravityLog.Failed("TractorTurretClient.ShipGun", e);
        }
    }

    /// <summary>An entity whole in the player's scene: in it and constructed (a turret being ground down loses its parts
    /// before its block goes; reading a part being taken apart throws, so it is asked first, without throwing).</summary>
    private static bool Whole(Entity e) =>
        e != null && e.Scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e);

    /// <summary>A turret head's block: up its parents (its turntable's, then the block's), the first that is a block; null
    /// if none yet. (Not its controllable's BlockEntity: the game tells a turret's head its block only while a player is
    /// at its controls, and asking any other throws, which every frame stutters the game.)</summary>
    private static Entity BlockOf(Entity head)
    {
        Entity e = head;
        for (int i = 0; i < 4 && e != null; i++)
        {
            e = e.TryGet<HierarchyComponent>()?.Parent;
            if (e != null && e.TryGet<CubeBlockComponent>() != null)
                return e;
        }

        return null;
    }

    /// <summary>Each frame (in the gun's client frame, where the 3D UI is drawn): each Tractor Beam Turret's beam to what it
    /// holds, its shot's flash, its orb's spin.</summary>
    internal static void Draw(UI3DSessionComponent ui)
    {
        long now = GravityLink.Now;
        if (now - _cleanedAt > 30000)   // (now and then: heads gone from the world forgotten)
        {
            _cleanedAt = now;
            foreach (Entity head in Others.Keys)
            {
                if (head.Scene == null)
                    Others.TryRemove(head, out _);
            }

            foreach (Entity block in OtherWeapons.Keys)
            {
                if (block.Scene == null)
                    OtherWeapons.TryRemove(block, out _);
            }

            foreach (Entity head in Broken.Keys)
            {
                if (head.Scene == null)
                    Broken.TryRemove(head, out _);
            }
        }

        if (Views.IsEmpty)
            return;

        foreach (KeyValuePair<Entity, View> kv in Views)
        {
            View v = kv.Value;
            try
            {
                if (!Whole(v.Head) || !Whole(v.Block) || (v.Turntable != null && !Whole(v.Turntable)) || now - v.SeenAt > 2000)
                {
                    Views.TryRemove(kv.Key, out _);   // (gone, or being taken apart: forgotten, its head found again if it is back)
                    continue;
                }

                ColorSRGB? tint = TintOf(v.Block);
                int colour = GravityGunLights.Nearest(tint);   // (its glow: the palette colour nearest its light's)
                if (colour != v.Colour)
                {
                    v.Colour = colour;
                    GravityGunLights.Want(v.Head, colour);
                    GravityGunLights.Want(v.Turntable, colour);
                    GravityLog.Once(v.Ship ? "ship-gun-glow" : "tractor-glow", $"{(v.Ship ? "ship gravity gun" : "tractor turret")}: its glow in {GravityIds.PaletteNames[colour]}, nearest its light's colour");
                }

                WorldTransform bt = v.Block.Data.GetWorldTransform();
                if (!TractorTurret.StateAt(bt.Position, out TractorTurret.State s))
                {
                    Spin(v, false);
                    continue;
                }

                Spin(v, s.Holding);
                WorldTransform ht = v.Ship ? bt : v.Head.Data.GetWorldTransform();
                Vector3 forward = Vector3.Normalize(Vector3.Transform(Vector3.Forward, ht.Orientation));
                Vector3D lens = v.Ship ? bt.Position + (Vector3D)Vector3.Transform(s.LensLocal, bt.Orientation)   // (the ship gun: where its beam leaves)
                                       : ht.Position + (Vector3D)(forward * TractorIds.Lens);
                float width = v.Ship ? ShipGunIds.BeamWidth : TractorIds.BeamWidth;
                Flash(ui, in s, lens, forward, tint, width, now);
                if (!s.Holding)
                    continue;

                Entity grid = Found(v, in s, now);
                if (!Whole(grid))
                    continue;

                WorldTransform gt = grid.Data.GetWorldTransform();
                Vector3D to = GravityGun.Centre(grid, in gt);
                if (s.GripFound && now - s.GripAt < 500)   // (on the grid's outside, where it holds)
                    to = gt.Position + (Vector3D)Vector3.Transform(s.GripLocal, gt.Orientation);
                GravityBeamDraw.Draw(ui, lens, to, now / 1000.0, tint, width);
                if (++v.Beams == 1)
                    GravityLog.Say($"{(v.Ship ? "ship gravity gun" : "tractor turret")}: its beam drawn, {(to - lens).Length():0.0} m long, in {(tint is ColorSRGB c ? $"its light's colour (sRGB {c.R},{c.G},{c.B})" : "the green (its light black)")}");
            }
            catch (Exception e)
            {
                // (its head or block taken away under it: a turret being ground down loses its turning parts before its
                // block goes, and reading them then throws; forgotten at once, so not every frame. Back, its head is
                // found again.)
                Views.TryRemove(kv.Key, out _);
                Broken[kv.Key] = now;   // (and not found again at once: an error each frame costs the frame)
                GravityLog.Failed("TractorTurretClient.Draw (a turret taken apart while drawn: forgotten)", e);
            }
        }
    }

    /// <summary>The beam's colour: the turret's light's (its control panel's colour picker), at full strength; black or
    /// no light: null, the green.</summary>
    private static ColorSRGB? TintOf(Entity block)
    {
        LightComponent light = block.TryGet<LightComponent>();
        return light == null ? null : GravityBeamDraw.TintOfLight(light.LightColor);
    }

    /// <summary>A shot's flash: at what it may not take, the beam red to it, fading (0.35 s); at what it isn't, a moment's
    /// beam to where it hit or into the air (0.25 s).</summary>
    private static void Flash(UI3DSessionComponent ui, in TractorTurret.State s, Vector3D lens, Vector3 forward, ColorSRGB? tint, float width, long now)
    {
        if (s.FlashKind == 0)
            return;

        float age = (now - s.FlashAt) / 1000f;
        float last = s.FlashKind == 2 ? 0.35f : 0.25f;
        if (age < 0f || age >= last)
            return;

        bool to = s.FlashKind == 2 || s.FlashTo != default;
        Vector3D end = to ? s.FlashTo : lens + (Vector3D)(forward * 30f);
        GravityBeamDraw.Flash(ui, lens, end, now / 1000.0, 1f - age / last, s.FlashKind == 2, tint, width);
    }

    /// <summary>The orb spins fast while the beam holds, back to its own speed after (the game's animation override on the
    /// head, which reaches the orb; the turret's content sets both speeds and the easing between them).</summary>
    private static void Spin(View v, bool fast)
    {
        if (v.Spinning == fast)
            return;

        v.Spinning = fast;
        try
        {
            if (!fast && !Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(v.Head))
                return;

            Keen.VRage.Core.Game.GameSystems.RigidAnimations.RigidAnimationEntityExtensions.OverrideAnimations(v.Head, fast ? 1f : 0f);
            if (fast)
                GravityLog.Once("tractor-spin", "tractor turret: its orb spins up while the beam holds (the game's animation override)");
        }
        catch (Exception e)
        {
            GravityLog.Failed("TractorTurretClient.Spin", e);
        }
    }

    /// <summary>The player's copy of a turret's held grid: the grid nearest to where the server's is (single player: the
    /// same world), searched for when the hold changes and again every second. Null until found.</summary>
    private static Entity Found(View v, in TractorTurret.State s, long now)
    {
        lock (Look)
        {
            if (v.Looking && now - v.LookedAt > 30)   // (a frame's FindHeld has looked at every grid: take the nearest)
            {
                v.Looking = false;
                if (v.Best != null && v.BestDistance < 5.0)
                {
                    if (v.Best != v.Grid)
                        GravityLog.Say($"tractor turret: the held grid found in the player's scene ({v.Best}, {v.BestDistance:0.00} m from the server's)");
                    v.Grid = v.Best;
                    v.GridFor = s.HoldId;
                }
                else
                {
                    GravityLog.Once("tractor-not-found", $"tractor turret: no grid in the player's scene within 5 m of the held one (nearest {v.BestDistance:0.0} m)");
                }
            }

            if (v.Grid != null && !Whole(v.Grid))   // (taken apart or gone: looked for again, not read each frame)
                v.Grid = null;
            bool stale = v.Grid == null || s.HoldId != v.GridFor || now - v.LookedAt > 1000;
            if (stale && !v.Looking && now - s.HeldAt < 500)
            {
                v.Looking = true;
                v.LookAt = s.HeldCentre;
                v.Best = null;
                v.BestDistance = double.MaxValue;
                v.LookedAt = now;
                _looking = true;
            }

            return s.HoldId == v.GridFor ? v.Grid : null;
        }
    }

    /// <summary>While a search is on, each grid in the player's scene: is it the nearest to where a server's held grid
    /// is?</summary>
    [TractorClientLate]
    [MustHave(typeof(CubeGridComponent))]
    private static void FindHeld(Entity entity)
    {
        try
        {
            if (!_looking || !GravityLink.IsClient(entity))
                return;

            WorldTransform wt = entity.Data.GetWorldTransform();
            Vector3D centre = GravityGun.Centre(entity, in wt);
            lock (Look)
            {
                bool any = false;
                foreach (View v in Views.Values)
                {
                    if (!v.Looking)
                        continue;

                    any = true;
                    double d = (centre - v.LookAt).Length();
                    if (d < v.BestDistance)
                    {
                        v.BestDistance = d;
                        v.Best = entity;
                    }
                }

                if (!any)
                    _looking = false;
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("TractorTurretClient.FindHeld", e);
        }
    }
}
