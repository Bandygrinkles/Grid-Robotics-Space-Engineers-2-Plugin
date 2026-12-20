using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Keen.VRage.Core;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A teleport's swirl, as the player sees it (client): Jets jets of the game's ion thruster flame
/// (tools/teleporter/make_teleporter_mod.py: write_swirl, the flame's glowing emitters at a person's size and its
/// flickering blue light), each on a render root of the mod's own, orbiting what is being teleported with its flame
/// pointing back along its orbit. Their particles stay where they're born, so each leaves a glowing trail round it. Over
/// the teleport the jets spin faster, close in, and spread from round its foot up its height until the swirl envelops
/// it. The progress is the flame's parameter (as a thruster's thrust is), so the jets thicken, brighten and stream
/// faster as it goes on. Several at once, each by its owner: the player's Teleport Call (Teleporter, a person's size)
/// and the Turret Warp's turrets (TurretWarp, at a turret's size: its jets scaled up). Without the effect in the game
/// (the SDK content not built) or should it fail, Show returns false (the Teleporter draws its old rings).
/// </summary>
static class TeleportSwirl
{
    static readonly Guid EffectId = new(MD5.HashData(Encoding.UTF8.GetBytes("RoboMod:teleporter:swirl:Effect")));
    const int Jets = 4;               // (make_teleporter_mod.py: SWIRL_JETS)
    const float Feet = 0.12f;         // a person's: the jets' height at the start, over their feet (m)
    const float Body = 1.75f;         // how far up they spread by the end
    const float WideR = 0.75f, NarrowR = 0.5f;   // their orbit's radius at the start and at the end

    sealed class Jet
    {
        public RootEntity Root;
        public ParticleEffectEntity Effect;
        public float Param;
    }

    static readonly Dictionary<object, Jet[]> Live = new();
    static readonly object Player = new();   // (the Teleport Call's swirl, round the player)
    static ParticleEffectDefinition _def;
    static bool _looked, _off, _told;

    /// <summary>Client frame: the swirl round the player's feet (feet, their up), tau seconds since it began, the
    /// triangulation's progress k (0 to 1; 0 while they come to a stop). False: no swirl of the mod's own to show.</summary>
    public static bool Show(Vector3D feet, Vector3 up, double tau, float k) =>
        Show(Player, feet, up, tau, k, WideR, NarrowR, Feet, Body, 1f);

    /// <summary>Client frame: a swirl of the owner's round what stands at foot (its up): its orbit from wide to narrow
    /// across, from low (over its foot) up to high, its jets scale times a person's; tau seconds since it began, its
    /// progress k (0 to 1). False: no swirl of the mod's own to show.</summary>
    public static bool Show(object owner, Vector3D foot, Vector3 up, double tau, float k, float wide, float narrow, float low,
                            float high, float scale)
    {
        if (_off || World.Render == null) return false;
        try
        {
            if (!_looked) Look();
            if (_off) return false;
            if (!Live.TryGetValue(owner, out var jets)) Live[owner] = jets = new Jet[Jets];
            k = Math.Clamp(k, 0f, 1f);
            var a = Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.Up : Vector3.Right);
            a = Vector3.Normalize(a);
            var b = Vector3.Cross(up, a);
            tau = Math.Max(0, tau);
            double spin = 2.0 * tau + 0.6 * tau * tau;   // (rad: from 2 a second, ever faster)
            float spread = k * k * (3 - 2 * k);           // (up its height: slowly, then on, then easing)
            float r = wide + (narrow - wide) * k;
            for (int i = 0; i < Jets; i++)
            {
                double ang = spin + i * Math.PI * 2 / Jets;
                var radial = a * (float)Math.Cos(ang) + b * (float)Math.Sin(ang);
                var along = Vector3.Cross(up, radial);   // (the way it goes round)
                float h = low + (high - low) * spread * (i + 0.5f) / Jets + 0.04f * scale * (float)Math.Sin(ang * 0.5 + i);
                var at = foot + (Vector3D)(up * h + radial * r);
                // its forward the way it goes: the flame (its +Z) points back, and what it leaves trails behind it
                Place(ref jets[i], new WorldTransform(at, Quaternion.CreateFromForwardUp(along, up)), k, scale);
            }
            if (!_told)
            {
                _told = true;
                ModLog.Write($"teleport: a swirl shown ({Jets} jets of the game's ion thruster flame)");
            }
            return true;
        }
        catch (Exception e)
        {
            _off = true;   // (an exception every frame would cost a frame each: not tried again this world)
            ModLog.Error("teleport: the swirl failed (no swirl this world)", e);
            foreach (var o in Live.Keys.ToList()) Hide(o);
            return false;
        }
    }

    static void Look()
    {
        _looked = true;
        if (Singleton<DefinitionManager>.Instance.TryGetDefinition<ParticleEffectDefinition>(EffectId, out _def)) return;
        _off = true;
        ModLog.Write($"teleport: the swirl's particle effect isn't in the game ({EffectId}: the SDK content isn't built): the old rings instead");
    }

    /// <summary>A jet where it is now (made if it isn't there yet), its flame's parameter the progress, its size scale
    /// times a person's swirl's.</summary>
    static void Place(ref Jet j, WorldTransform at, float k, float scale)
    {
        if (j == null)
        {
            var render = World.Render;
            var root = render.CreateRootEntity("GridRobotics teleport swirl", at);
            j = new Jet { Root = root, Param = k };
            j.Effect = render.CreateParticleEffectEntity("GridRobotics teleport swirl", new WorldTransform(Vector3D.Zero, Quaternion.Identity),
                                                         _def, new ParticleEffectUserParameters { EmitterScaleMultiplier = scale }, root);
            j.Effect.SetParameter(k);
            return;
        }
        j.Root.UpdateTransform(in at);
        if (Math.Abs(k - j.Param) > 0.01f)
        {
            j.Effect.SetParameter(k);
            j.Param = k;
        }
    }

    /// <summary>Client: the player's swirl gone (the teleport sent them, or failed).</summary>
    public static void Hide() => Hide(Player);

    /// <summary>Client: an owner's swirl gone.</summary>
    public static void Hide(object owner)
    {
        if (!Live.Remove(owner, out var jets)) return;
        for (int i = 0; i < Jets; i++)
        {
            var j = jets[i];
            if (j == null) continue;
            try { if (j.Effect.IsValid) j.Effect.Dispose(); } catch { }
            try { if (j.Root.IsValid) j.Root.Dispose(); } catch { }
        }
    }

    /// <summary>The world closed: nothing left, the effect looked for again in the next.</summary>
    public static void Clear()
    {
        foreach (var o in Live.Keys.ToList()) Hide(o);
        _looked = _off = _told = false;
        _def = null;
    }
}
