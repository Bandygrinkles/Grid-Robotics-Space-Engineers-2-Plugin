using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.Explosions;
using Keen.Game2.Client.GameSystems.ProjectileSystems;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.Game2.Client.WorldObjects.Tools.Effects;
using Keen.Game2.Client.WorldObjects.Weapons;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Data;
using GridRobotics.Core;

namespace GridRobotics.FutureTech;

/// <summary>
/// A weapon's light menu colours its shots (client): its muzzle effects, tracers, hits, flying rounds and their blasts. A
/// coloured effect can't be recoloured by a tint (only darkened), so only effects with a white twin are coloured: each is
/// swapped for its twin (a mod ships white copies of its shot effects, each with the id .NET's new Guid(MD5(UTF-8 "white:"
/// + the effect's id, lower case)); Future Tech: tools/make_white_twins.py; unused without the plugin) and tinted. Effects
/// without one (the game's own sparks, smoke, a block's debris) keep their own colours and cost nothing. Which shot an
/// effect belongs to: its muzzle effect (ProjectileWeaponEffectsComponent.OnShoot: the weapon), its tracer
/// (ProjectileVisualsSessionComponent.PlayProjectileTracerEffect: the shooter), its hits (the last shooter of that round),
/// a flying round's effects (RocketEffectComponent.StartParticleEffect: the round on the muzzle line of a weapon that has
/// fired), its blast (where such a round was a moment before). An integrity tool block's effects (the ship welder's beam:
/// IntegrityToolEffectsComponent, the tool's own light) and a warhead's blast
/// (ExplosionEffectsSessionComponent.OnRequestCreateSpecificExplosionEffect: the colour of the armed warhead nearest it,
/// kept from when it was armed, ExplosiveBlockEffectsComponent.OnArmedChanged, since its block is gone by then).
/// </summary>
public static class ShotTint
{
    [ThreadStatic] static ColorSRGB? _tint;   // the shot whose effects are spawning now, on this thread
    [ThreadStatic] static string _via;
    static readonly ConcurrentDictionary<ProjectileDefinition, (ColorSRGB Tint, long At)> LastTint = new();
    static readonly Dictionary<Entity, (RelativeTransform Origin, long At)> Weapons = new();   // (locked) weapons seen firing
    static readonly ConditionalWeakTable<Entity, Round> Rounds = new();
    static readonly List<Round> Flying = new();   // (locked) rounds being followed, for their blasts
    static readonly ConcurrentDictionary<Guid, ParticleEffectBaseDefinition> Twins = new();
    static readonly ConcurrentDictionary<Guid, byte> Logged = new();
    static int _loggedCount;
    static long _lastShot = -1;   // (when a light-menu weapon last fired: blasts are looked for only after one)

    sealed class Round { public Entity Entity; public ColorSRGB? Tint; public Vector3D Last; public long Seen; public bool Gone; }

    static long Now => Environment.TickCount64;

    /// <summary>Where an entity is, or false for one that's gone, without throwing. A remembered weapon that was removed
    /// (ground down, warped) threw a NullReferenceException when read, ~175 ms each in SE2: every flying round's effects
    /// paid it, inside the weapons lock, so a barrage froze the game (the hand cannon's stutter).</summary>
    static bool TryWorld(Entity e, out WorldTransform wt)
    {
        wt = default;
        var scene = e?.Scene;
        if (scene == null || !Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) || !scene.IsEntityAlive(e.DEntity)) return false;
        try { wt = e.Data.GetWorldTransform(); return true; }
        catch { return false; }
    }

    /// <summary>The light menu colour of the block an entity is or is on (its weapon, a turret head), or null.</summary>
    internal static ColorSRGB? Of(Entity e)
    {
        if (!Features.On(Features.LightMenus)) return null;
        for (int i = 0; i < 6 && e != null; i++)
        {
            var light = e.TryGet<LightComponent>();
            if (light != null && e.TryGet<CubeBlockComponent>() != null) return light.LightColor.ToSRGB();
            e = e.TryGet<HierarchyComponent>()?.Parent;
        }
        return null;
    }

    /// <summary>An effect's white twin (null: none; looked up once per effect).</summary>
    static ParticleEffectBaseDefinition TwinOf(ParticleEffectBaseDefinition def)
    {
        if (def == null) return null;
        var id = def.Guid;
        if (Twins.TryGetValue(id, out var known)) return known;
        var white = new Guid(MD5.HashData(Encoding.UTF8.GetBytes("white:" + id.ToString("D"))));
        Singleton<DefinitionManager>.Instance.TryGetDefinition(white, out ParticleEffectBaseDefinition twin);
        Twins[id] = twin;
        return twin;
    }

    // ---- what is being spawned: set around the game's shot effect calls ----
    internal static void End() { _tint = null; _via = null; }

    /// <summary>What is being spawned now (to put back after a call that may be inside another).</summary>
    internal static (ColorSRGB? Tint, string Via) Save() => (_tint, _via);

    internal static void Restore((ColorSRGB? Tint, string Via) s) { _tint = s.Tint; _via = s.Via; }

    /// <summary>An integrity tool's effects (a ship welder's beam): the tool block's light menu colour.</summary>
    internal static void Tool(Entity tool)
    {
        _tint = Of(tool);
        _via = "tool";
    }

    // ---- warheads: an armed one's colour and place, kept till its blast (its block is gone by then)
    static readonly Dictionary<Entity, (Vector3D At, ColorSRGB Tint, long Seen)> Armed = new();   // (locked)

    internal static void WarheadArmed(Entity warhead, bool armed)
    {
        if (warhead == null) return;
        var t = armed ? Of(warhead) : null;
        lock (Armed)
        {
            if (t == null || !TryWorld(warhead, out var wt)) { Armed.Remove(warhead); return; }
            Armed[warhead] = (wt.Position, t.Value, Now);
        }
    }

    /// <summary>A warhead's blast about to play at a place: the colour of the armed warhead nearest it (within 6 m).</summary>
    internal static void Blast(Vector3D at)
    {
        _tint = null;
        _via = "warhead";
        lock (Armed)
        {
            Entity found = null;
            double best = 6 * 6;
            foreach (var (e, (pos, tint, _)) in Armed)
            {
                var p = pos;
                var t = tint;
                if (TryWorld(e, out var wt)) { p = wt.Position; t = Of(e) ?? tint; }
                double d = (p - at).LengthSquared();
                if (d < best) { best = d; found = e; _tint = t; }
            }
            if (found != null) Armed.Remove(found);
        }
    }

    internal static void Shot(Entity weapon, RelativeTransform origin)
    {
        var t = Of(weapon);
        _tint = t;
        _via = "muzzle";
        if (t == null) return;
        _lastShot = Now;
        lock (Weapons)
        {
            Weapons[weapon] = (origin, Now);
            if (Weapons.Count > 128)
                foreach (var old in Weapons.Where(w => Now - w.Value.At > 60_000 || !TryWorld(w.Key, out _)).Select(w => w.Key).ToList())
                    Weapons.Remove(old);
        }
    }

    internal static void Tracer(ProjectileDefinition projectile, Entity source)
    {
        var t = Of(source);
        _tint = t;
        _via = "tracer";
        if (t != null && projectile != null) LastTint[projectile] = (t.Value, Now);
    }

    internal static void Impact(ProjectileDefinition projectile)
    {
        _tint = projectile != null && LastTint.TryGetValue(projectile, out var l) && Now - l.At < 10_000 ? l.Tint : null;
        _via = "hit";
    }

    /// <summary>A flying round starting an effect (its launch or its trail): the colour of the weapon whose muzzle line it
    /// is on (found once per round, kept even when not found). Weapons that are gone are forgotten here.</summary>
    internal static void RoundEffect(Entity round)
    {
        _via = "round";
        _tint = null;
        if (round == null) return;
        if (Rounds.TryGetValue(round, out var r)) { _tint = r.Tint; return; }
        r = new Round { Entity = round, Seen = Now };
        Rounds.AddOrUpdate(round, r);
        WorldTransform at;
        try { at = round.Data.GetWorldTransform(); }
        catch { r.Gone = true; return; }
        var p = at.Position;
        r.Last = p;
        ColorSRGB? tint = null;
        double best = double.MaxValue;
        List<Entity> gone = null;
        lock (Weapons)
        {
            foreach (var (weapon, (origin, _)) in Weapons)
            {
                if (!TryWorld(weapon, out var wt)) { (gone ??= new()).Add(weapon); continue; }
                var from = wt.Position + (Vector3D)Vector3.Transform(origin.Position, wt.Orientation);
                var way = (Vector3D)Vector3.Transform(Vector3.Transform(Vector3.Forward, origin.Orientation), wt.Orientation);
                var d = p - from;
                double along = Vector3D.Dot(d, way);
                if (along < -2 || along > 60) continue;   // (a round is seen within a frame or two of leaving the muzzle)
                double off = (d - way * along).Length();
                if (off > 4 || off + along * 0.01 >= best) continue;
                best = off + along * 0.01;
                tint = Of(weapon);
            }
            if (gone != null) foreach (var w in gone) Weapons.Remove(w);
        }
        r.Tint = tint;
        if (tint != null) lock (Flying) { Flying.Add(r); if (Flying.Count > 128) Flying.RemoveAt(0); }
        _tint = tint;
    }

    /// <summary>An effect about to spawn: a shot's is swapped for its white twin and coloured.</summary>
    internal static void Spawning(ref ParticleEffectBaseDefinition def, ref ParticleEffectUserParameters prm, IRenderParent parent, Vector3D? at)
    {
        var tint = _tint;
        var via = _via;
        if (tint == null && (_lastShot < 0 || Now - _lastShot > 8000)) return;   // (nothing of a light-menu weapon about)
        var twin = TwinOf(def);
        if (twin == null)
        {
            if (tint != null) Log(def, $"kept in its own colours (no white twin; {via})");
            return;
        }
        if (tint == null)
        {
            tint = FromRound(parent, at);
            via = "blast";
            if (tint == null) return;
        }
        var original = def;
        def = twin;
        var m = prm.ColorMultiplier;
        var c = tint.Value;
        prm.ColorMultiplier = new ColorSRGB((byte)(m.R * c.R / 255), (byte)(m.G * c.G / 255), (byte)(m.B * c.B / 255), m.A);
        Log(original, $"swapped for its white twin, coloured sRGB {c.R},{c.G},{c.B} ({via})");
    }

    static void Log(ParticleEffectBaseDefinition def, string what)
    {
        if (def == null || _loggedCount >= 60 || !Logged.TryAdd(def.Guid, 0)) return;
        _loggedCount++;
        ModLog.Write($"shot tint: {def.DebugName} {what}");
    }

    /// <summary>An effect on a round followed (its own), or a blast where a followed round was a moment ago.</summary>
    static ColorSRGB? FromRound(IRenderParent parent, Vector3D? at)
    {
        if (parent is Component pc && pc.Entity != null)
        {
            var top = pc.Entity.GetTopLevelParent() ?? pc.Entity;
            if (Rounds.TryGetValue(top, out var r)) return r.Tint;
            if (at == null && TryWorld(top, out var wt)) at = wt.Position;
        }
        if (at == null) return null;
        long now = Now;
        lock (Flying)
            for (int i = Flying.Count - 1; i >= 0; i--)
            {
                var r = Flying[i];
                if (now - r.Seen < 3000 && (r.Last - at.Value).LengthSquared() < 25 * 25) return r.Tint;
            }
        return null;
    }

    /// <summary>Client frame: where each followed round is (its blast is looked for there).</summary>
    public static void ClientTick()
    {
        long now = Now;
        lock (Armed)   // (where each armed warhead is; one gone 10 s without a blast forgotten)
            if (Armed.Count > 0)
                foreach (var e in Armed.Keys.ToList())
                {
                    var a = Armed[e];
                    if (TryWorld(e, out var wt)) { Armed[e] = (wt.Position, a.Tint, now); continue; }
                    if (now - a.Seen > 10_000) Armed.Remove(e);
                }
        lock (Flying)
            for (int i = Flying.Count - 1; i >= 0; i--)
            {
                var r = Flying[i];
                if (r.Gone) { if (now - r.Seen > 3000) Flying.RemoveAt(i); continue; }
                var e = r.Entity;
                // (a round that hit something is torn down over a frame or two: still in a scene, its transform gone. It
                // threw here every frame from then on, Seen: when it was last somewhere)
                if (!TryWorld(e, out var wt)) { r.Gone = true; continue; }
                r.Last = wt.Position;
                r.Seen = now;
            }
    }

    // ---- what the spawn hooks cost (every effect the game spawns passes them): read each client frame, logged with a hitch
    static long _hookTicks;
    static int _hookCalls;

    internal static void Hooked(long t0)
    {
        System.Threading.Interlocked.Add(ref _hookTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        System.Threading.Interlocked.Increment(ref _hookCalls);
    }

    /// <summary>The spawn hooks' time (ms) and calls since the last call.</summary>
    public static double TakeHookCost(out int calls)
    {
        calls = System.Threading.Interlocked.Exchange(ref _hookCalls, 0);
        return System.Threading.Interlocked.Exchange(ref _hookTicks, 0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    public static void Clear()
    {
        lock (Weapons) Weapons.Clear();
        lock (Flying) Flying.Clear();
        lock (Armed) Armed.Clear();
        LastTint.Clear();
        Twins.Clear();
        _lastShot = -1;
    }
}

/// <summary>A weapon's muzzle effects (its flash, a beam drawn from its muzzle): its light menu's colour.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch(typeof(ProjectileWeaponEffectsComponent), nameof(ProjectileWeaponEffectsComponent.OnShoot))]
static class ShotTintMuzzlePatch
{
    static void Prefix(ProjectileWeaponEffectsComponent __instance, RelativeTransform projectileOrigin)
    {
        try { ShotTint.Shot(__instance.Entity, projectileOrigin); } catch { ShotTint.End(); }
    }

    static void Postfix() => ShotTint.End();
}

/// <summary>A shot's tracer: its shooter's light menu colour.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch(typeof(ProjectileVisualsSessionComponent), "PlayProjectileTracerEffect")]
static class ShotTintTracerPatch
{
    static void Prefix(ProjectileDefinition projectile, Entity sourceEntity)
    {
        try { ShotTint.Tracer(projectile, sourceEntity); } catch { ShotTint.End(); }
    }

    static void Postfix() => ShotTint.End();
}

/// <summary>A shot's hit: the colour its round was last fired in.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch]
static class ShotTintImpactPatch
{
    static FieldInfo _projectile;

    static MethodBase TargetMethod() => AccessTools.Method(typeof(ProjectileVisualsSessionComponent), "CreateImpactEffect");

    static void Prefix(object[] __args)
    {
        try
        {
            var req = __args[0];
            _projectile ??= AccessTools.Field(req.GetType(), "Projectile");
            ShotTint.Impact(_projectile?.GetValue(req) as ProjectileDefinition);
        }
        catch { ShotTint.End(); }
    }

    static void Postfix() => ShotTint.End();
}

/// <summary>A flying round's effects (its launch flash, its trail): the colour of the weapon that fired it.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch(typeof(RocketEffectComponent), "StartParticleEffect")]
static class ShotTintRoundPatch
{
    static void Prefix(RocketEffectComponent __instance)
    {
        try { ShotTint.RoundEffect(__instance.Entity); } catch { ShotTint.End(); }
    }

    static void Postfix() => ShotTint.End();
}

/// <summary>An integrity tool's effects (the ship welder's beam, its contact sparks): the tool block's light menu colour
/// (a hand tool has none: kept). Its calls may nest, so each puts back what was being spawned before it.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch]
static class ShotTintToolPatch
{
    static IEnumerable<MethodBase> TargetMethods() =>
        new[] { "ToolActiveChangedInternal", "OnStartDamagingEntity", "IntegrityToolIsChangingBlock", "UpdateContactEffect" }
            .Select(n => AccessTools.Method(typeof(IntegrityToolEffectsComponent), n)).Where(m => m != null);

    static void Prefix(IntegrityToolEffectsComponent __instance, out (ColorSRGB?, string) __state)
    {
        __state = ShotTint.Save();
        try { ShotTint.Tool(__instance.Entity); } catch { ShotTint.End(); }
    }

    static void Postfix((ColorSRGB?, string) __state) => ShotTint.Restore(__state);
}

/// <summary>A warhead armed or disarmed (clients): its colour and place kept for its blast.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch(typeof(ExplosiveBlockEffectsComponent), "OnArmedChanged")]
static class ShotTintWarheadArmPatch
{
    static void Postfix(ExplosiveBlockEffectsComponent __instance, bool armed)
    {
        try { ShotTint.WarheadArmed(__instance.Entity, armed); } catch { }
    }
}

/// <summary>A warhead's blast (an explosive block's own explosion effect): the armed warhead's colour.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch(typeof(ExplosionEffectsSessionComponent), "OnRequestCreateSpecificExplosionEffect")]
static class ShotTintWarheadBlastPatch
{
    static void Prefix(Vector3D explosionCenter)
    {
        try { ShotTint.Blast(explosionCenter); } catch { ShotTint.End(); }
    }

    static void Postfix() => ShotTint.End();
}

/// <summary>Particle effects placed in the world (a blast): a shot's is swapped for its white twin and coloured. By
/// position, the effect second, its parameters third, its render parent fourth (their names differ between them and game
/// versions), so no argument array is made: this runs for every effect the game spawns.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch]
static class ShotTintSpawnWorldPatch
{
    static IEnumerable<MethodBase> TargetMethods() =>
        typeof(ParticleEffectsSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(m => m.Name is "TrySpawnEffect" or "TrySpawnParameterDrivenEffect" && m.GetParameters() is var p && p.Length >= 4
                        && p[0].ParameterType == typeof(WorldTransform) && p[2].ParameterType == typeof(ParticleEffectUserParameters));

    static void Prefix(WorldTransform __0, ref ParticleEffectBaseDefinition __1, ref ParticleEffectUserParameters __2, IRenderParent __3)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { ShotTint.Spawning(ref __1, ref __2, __3, __0.Position); } catch { }
        ShotTint.Hooked(t0);
    }
}

/// <summary>Particle effects placed on something (a muzzle, a round, a model): as above.</summary>
[Feature(Features.LightMenus)]
[HarmonyPatch]
static class ShotTintSpawnLocalPatch
{
    static IEnumerable<MethodBase> TargetMethods() =>
        typeof(ParticleEffectsSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(m => m.Name is "TrySpawnEffect" or "TrySpawnParameterDrivenEffect" or "TrySpawnModelEffect" && m.GetParameters() is var p
                        && p.Length >= 4 && p[0].ParameterType == typeof(RelativeTransform) && p[2].ParameterType == typeof(ParticleEffectUserParameters));

    static void Prefix(ref ParticleEffectBaseDefinition __1, ref ParticleEffectUserParameters __2, IRenderParent __3)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { ShotTint.Spawning(ref __1, ref __2, __3, null); } catch { }
        ShotTint.Hooked(t0);
    }
}
