// Gravity Waves: the Gravity Wave Gun's lights and orb in its wielder's suit colour, and the Tractor Beam Turret's glow in
// its light's colour (runs on players' computers).
//
// A mod's scripts can't recolour a model: the game makes its materials at run time in its renderer, out of their reach.
// So the gun carries its lights and its orb in each colour of a palette, as parts of its own (children of the gun in a
// player's scene: tools/gravity/make_gravity_gun.py's PALETTE, 46 colours over the colour wheel, GravityIds.Palette), and
// this shows the one nearest its wielder's suit colour at full strength (by hue and saturation), the others kept far out
// of sight. Moving a child moves its model; the orb's spin turns only its orientation, so it spins on wherever it is.
// With no script (or a black suit) the gun's own green is in place, as its content has it. Every player's gun is coloured
// by its own wielder's suit (the game syncs suit colours to every player).
// The Tractor Beam Turret's orb and gimbal ring (TractorIds' parts, each at its parent's origin) take the colour nearest
// its light's, which its player's side (TractorTurretClient) sets for its head (Want). The Ship Gravity Wave Gun's orb
// likewise (ShipGunIds' parts: children of the part the game adds to its block, so its colour is looked up on their
// parent's parent, the block).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Gravity;

/// <summary>The Gravity Wave Gun's lights and orb in its wielder's suit colour (the palette's nearest).</summary>
public static partial class GravityGunLights
{
    private static readonly Dictionary<Guid, (int Colour, Vector3 Home, string What)> Parts = MakeParts();   // the parts by composition
    private static readonly ConcurrentDictionary<Entity, int> Wanted = new();   // each parent (a gun, a turret's head or turntable): its colour
    private static readonly Vector3 Hidden = new(GravityIds.HiddenX, GravityIds.HiddenY, GravityIds.HiddenZ);
    private static long _cleanedAt, _saidAt;
    private const string ShipOrb = "ship gun's orb";
    private static int _said = -1, _moves;

    /// <summary>After the game has placed everything for the frame.</summary>
    [After(typeof(TransformsFinalized))]
    private class Late : JobGroup
    {
    }

    private static Dictionary<Guid, (int, Vector3, string)> MakeParts()
    {
        Dictionary<Guid, (int, Vector3, string)> parts = new();
        Vector3 orb = new(GravityIds.OrbX, GravityIds.OrbY, GravityIds.OrbZ);
        for (int k = 0; k < GravityIds.GlowParts.Length; k++)
            parts[GravityIds.GlowParts[k]] = (k, Vector3.Zero, "lights");
        for (int k = 0; k < GravityIds.OrbParts.Length; k++)
            parts[GravityIds.OrbParts[k]] = (k, orb, "orb");
        for (int k = 0; k < TractorIds.OrbParts.Length; k++)
            parts[TractorIds.OrbParts[k]] = (k, Vector3.Zero, "turret's orb");
        for (int k = 0; k < TractorIds.RingParts.Length; k++)
            parts[TractorIds.RingParts[k]] = (k, Vector3.Zero, "turret's ring");
        for (int k = 0; k < ShipGunIds.OrbParts.Length; k++)
            parts[ShipGunIds.OrbParts[k]] = (k, Vector3.Zero, ShipOrb);
        return parts;
    }

    /// <summary>The colour a parent's parts show (a Tractor Beam Turret's head and turntable: its light's nearest).</summary>
    public static void Want(Entity parent, int colour)
    {
        if (parent != null)
            Wanted[parent] = colour;
    }

    /// <summary>The palette's colour nearest a tint (a suit colour at full strength: GravityBeamDraw.TintOf): by hue and
    /// saturation (each colour a point on the colour wheel, its saturation its distance from the white middle); none (a
    /// black suit): the gun's own green.</summary>
    public static int Nearest(ColorSRGB? tint)
    {
        if (tint is not ColorSRGB t)
            return 0;

        (float x, float y) = Wheel(t.R, t.G, t.B);
        int best = 0;
        float bestDistance = float.MaxValue;
        for (int k = 0; k < GravityIds.Palette.Length; k++)
        {
            int c = GravityIds.Palette[k];
            (float px, float py) = Wheel((c >> 16) & 255, (c >> 8) & 255, c & 255);
            float d = (x - px) * (x - px) + (y - py) * (y - py);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = k;
            }
        }

        return best;
    }

    /// <summary>A colour's place on the colour wheel: its hue the angle, its saturation the distance from the middle.</summary>
    private static (float X, float Y) Wheel(int r, int g, int b)
    {
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        if (max <= 0f)
            return (0f, 0f);

        float span = max - min;
        float s = span / max;
        if (span <= 0f)
            return (0f, 0f);

        float h = max == r ? ((g - b) / span + 6f) % 6f : max == g ? (b - r) / span + 2f : (r - g) / span + 4f;   // (sixths of a turn)
        float a = h * MathF.PI / 3f;
        return (s * MathF.Cos(a), s * MathF.Sin(a));
    }

    /// <summary>Each character in a player's scene holding a Gravity Wave Gun: the colour its gun's lights show (the
    /// palette's nearest to its suit colour at full strength).</summary>
    [Late]
    [MustHave(typeof(CharacterMovementComponent))]
    private static void Wielders(Entity entity)
    {
        try
        {
            Entity tool = entity.TryGet<ToolsComponent>()?.CurrentTool;
            if (tool == null || tool.GetComposition()?.Guid != GravityIds.GunClientComposition)
                return;

            SkinComponent skin = entity.TryGet<SkinComponent>();
            int want = skin == null ? 0 : Nearest(GravityBeamDraw.SuitTint(skin));   // (its colour; black, its trims')
            if (Wanted.TryGetValue(tool, out int was) && was == want)
                return;

            Wanted[tool] = want;
            long now = GravityLink.Now;
            if (want != _said && now - _saidAt > 1500)   // (not every step while the suit menu is scrolled through)
            {
                _said = want;
                _saidAt = now;
                ColorSRGB suit = skin?.SuitColor ?? default;
                GravityLog.Say($"lights: {GravityIds.PaletteNames[want]} for the suit's colour (sRGB {suit.R},{suit.G},{suit.B}) on {GravityLink.NameOf(tool)}");
            }

            if (now - _cleanedAt > 10000)
            {
                _cleanedAt = now;
                foreach (Entity gun in Wanted.Keys)
                {
                    if (gun.Scene == null)
                        Wanted.TryRemove(gun, out _);
                }
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("GravityGunLights.Wielders", e);
        }
    }

    /// <summary>Each part of a gun's (its lights and orb in each colour, children of the gun in a player's scene): in
    /// place if its colour is the one its gun's lights show, else far out of sight (its position only: the orb's spin
    /// turns its orientation).</summary>
    [Late]
    [MustHave(typeof(ChildTransformComponent))]
    [MustHave(typeof(ModelRenderComponent))]
    private static void Part(Entity entity, Writable<RelativeTransform> transform)
    {
        try
        {
            Guid id = entity.GetComposition()?.Guid ?? Guid.Empty;
            if (!Parts.TryGetValue(id, out (int Colour, Vector3 Home, string What) part))
                return;

            Entity gun = entity.TryGet<HierarchyComponent>()?.Parent;
            if (gun != null && part.What == ShipOrb)
                gun = gun.TryGet<HierarchyComponent>()?.Parent;   // (the ship gun's block: its orbs' part's parent)
            int want = gun != null && Wanted.TryGetValue(gun, out int w) ? w : 0;
            Vector3 at = part.Colour == want ? part.Home : part.Home + Hidden;
            RelativeTransform rt = transform.Value;
            if (Vector3.DistanceSquared(rt.Position, at) < 1e-8f)
                return;

            rt.Position = at;
            transform.Value = rt;
            if (part.Colour == want && ++_moves <= 8)
                GravityLog.Say($"lights: the {part.What} in {GravityIds.PaletteNames[want]} put in place on {GravityLink.NameOf(gun)}");
        }
        catch (Exception e)
        {
            GravityLog.Failed("GravityGunLights.Part", e);
        }
    }
}
