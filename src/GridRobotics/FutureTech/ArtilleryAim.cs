using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Weapons;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Utils;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;

namespace GridRobotics.FutureTech;

/// <summary>
/// Turrets firing shells that fall (Ballistics.Arcs) aim for the arc (server):
/// - on their own (AutoTargetingComponent.AlignToTarget): at the point their shells must leave towards for the flattest arc
///   that meets the target's block where it will be (the game aims straight at it: GetTargetPosition, its one use there
///   swapped for AimPoint), so they tip up as far as the shot needs and fire once aligned with that;
/// - over hills (feature indirect_fire; AutoTargetingComponent.VerifyRules, its answer passed through Sight): a target
///   the game finds hidden (its straight line blocked) or out of its tip (below the horizon) is taken when an arc within
///   the gun's tip reaches it clear (the flattest, else the steepest), checked once a second a target;
/// - at their controls (DirectControlConvergeTargetingComponent.OnGetConvergencePointJob: the game bends a shot onto what
///   the crosshair is on, in a straight line): bent onto it along the arc instead, at most MaxCorrection degrees off the
///   barrel; with nothing under the crosshair it leaves along the barrel and falls where it falls.
/// </summary>
public static class ArtilleryAim
{
    static float MaxCorrection => Tuning.F("artillery_max_correction_deg", 30f) * MathF.PI / 180f;
    static float RecheckMs => Tuning.F("artillery_indirect_check_s", 1f) * 1000f;
    const int Blocked = 0, Clear = 2;   // (the game's private AutoTargetingComponent.LineOfSightState: Blocked, SelfBlocked, Clear)

    sealed class Plan { public bool Clear; public bool High; public long At; }
    static readonly ConcurrentDictionary<(object Turret, object Target), Plan> Plans = new();
    static readonly ConcurrentDictionary<object, byte> Told = new(ReferenceEqualityComparer.Instance);
    static int _errors;

    static long Now => Environment.TickCount64;

    static AccessTools.FieldRef<AutoTargetingComponent, ProjectileWeaponComponent> _weapon;
    static AccessTools.FieldRef<AutoTargetingComponent, AutoTargetingDefinition> _definition;
    static AccessTools.FieldRef<AutoTargetingComponent, CubeBlockComponent> _block;
    static AccessTools.FieldRef<AutoTargetingComponent, TargetingGridComponent> _grid;
    static AccessTools.FieldRef<AutoTargetingComponent, IPhysics> _physics;
    static AccessTools.FieldRef<AutoTargetingComponent, WeakComponentReference<FunctionalBlockComponent>> _targetBlock;
    static Func<AutoTargetingComponent, Entity, Vector3D> _targetPosition;
    static AccessTools.FieldRef<DirectControlConvergeTargetingComponent, DirectControlConvergeTargetingDefinition> _dcDefinition;
    static AccessTools.FieldRef<DirectControlConvergeTargetingComponent, AutoTargetingComponent> _dcTargeting;
    static AccessTools.FieldRef<DirectControlConvergeTargetingComponent, ProjectileWeaponComponent> _dcWeapon;
    static AccessTools.FieldRef<DirectControlConvergeTargetingComponent, IPhysics> _dcPhysics;
    static AccessTools.FieldRef<DirectControlConvergeTargetingComponent, Vector3> _dcCamera;

    static ProjectileWeaponComponent Weapon(AutoTargetingComponent t) =>
        (_weapon ??= AccessTools.FieldRefAccess<AutoTargetingComponent, ProjectileWeaponComponent>("_weapon"))(t);
    static AutoTargetingDefinition Definition(AutoTargetingComponent t) =>
        (_definition ??= AccessTools.FieldRefAccess<AutoTargetingComponent, AutoTargetingDefinition>("_definition"))(t);
    static CubeBlockComponent Block(AutoTargetingComponent t) =>
        (_block ??= AccessTools.FieldRefAccess<AutoTargetingComponent, CubeBlockComponent>("_block"))(t);
    static TargetingGridComponent GridTargeting(AutoTargetingComponent t) =>
        (_grid ??= AccessTools.FieldRefAccess<AutoTargetingComponent, TargetingGridComponent>("_gridTargeting"))(t);
    static IPhysics Physics(AutoTargetingComponent t) =>
        (_physics ??= AccessTools.FieldRefAccess<AutoTargetingComponent, IPhysics>("_physics"))(t);
    static FunctionalBlockComponent TargetBlock(AutoTargetingComponent t) =>
        (_targetBlock ??= AccessTools.FieldRefAccess<AutoTargetingComponent, WeakComponentReference<FunctionalBlockComponent>>("_targetBlock"))(t)?.Component;

    /// <summary>The game's own aim point on a target (a block of its, or its middle).</summary>
    static Vector3D TargetPosition(AutoTargetingComponent t, Entity target) =>
        (_targetPosition ??= AccessTools.MethodDelegate<Func<AutoTargetingComponent, Entity, Vector3D>>(
            AccessTools.Method(typeof(AutoTargetingComponent), "GetTargetPosition")))(t, target);

    /// <summary>The round a turret fires, if it falls.</summary>
    static SimulatedProjectileDefinition Falling(ProjectileWeaponComponent w) =>
        w?.LoadedProjectile is SimulatedProjectileDefinition { IsAffectedByBulletDrop: true } def ? def : null;

    /// <summary>A turret's muzzle in the world (where the game measures from) and its block's frame.</summary>
    static Vector3D Muzzle(Entity block, ProjectileWeaponComponent w, out WorldTransform frame)
    {
        frame = block.Data.GetWorldTransform();
        return frame.Position + (Vector3D)(frame.Orientation * w.GetProjectileTransform().Position);
    }

    static void Tell(object turret, string what)
    {
        if (Told.Count < 64 && Told.TryAdd(turret, 0)) ModLog.Write("artillery arcs: " + what);
    }

    static void Fail(string where, Exception e)
    {
        if (_errors++ < 10) ModLog.Error("artillery arcs: " + where, e);
    }

    /// <summary>AlignToTarget's aim point: for a turret whose shells fall, a point along the direction they must leave in.</summary>
    public static Vector3D AimPoint(AutoTargetingComponent t, Entity target)
    {
        var at = TargetPosition(t, target);
        try
        {
            var w = Weapon(t);
            // (the Grenade Launcher Turret's frag grenades: they fall as thrown things do, at the field times the physics'
            // multiplier, from the muzzle, no straight part; the physics steps a body a step's fall lower than the parabola,
            // so it is aimed that much higher, as the game's own throw arc is)
            if (Features.On(Features.GrenadeWeapons) && GridRobotics.Game.GrenadeWeapons.LaunchSpeed(w?.LoadedProjectile) is float speed)
            {
                var gFrom = Muzzle(t.Entity, w, out _);
                var gg = GridRobotics.Game.GrenadeWeapons.FallAt(t, gFrom);
                if (gg.LengthSquared() < 1e-4f) return at;   // (space: straight)
                var own = Ballistics.VelocityOf(t.Entity); var theirs = Ballistics.VelocityOf(target);
                if (!Ballistics.Solve(gFrom, at, speed, own, theirs, gg, false, 0f, out var gDir, out var gTime)) return at;   // (out of its reach)
                if (Ballistics.Solve(gFrom, at - (Vector3D)(gg * (gTime / 120f)), speed, own, theirs, gg, false, 0f, out var gDir2, out _)) gDir = gDir2;
                Tell(t, $"a grenade launcher aims for its grenade's arc ({gTime:0.#} s of flight)");
                return gFrom + (Vector3D)(gDir * (float)Math.Max(1.0, (at - gFrom).Length()));
            }
            if (!Features.On(Features.ArtilleryArcs)) return at;
            var def = Falling(w);
            if (def == null) return at;
            var from = Muzzle(t.Entity, w, out _);
            var g = Ballistics.TurretGravity(t, from);
            bool high = Plans.TryGetValue((t, target), out var plan) && plan.Clear && plan.High;
            if (!Ballistics.Solve(from, at, def.Velocity, Ballistics.VelocityOf(t.Entity), Ballistics.VelocityOf(target), g, high, Ballistics.StraightFor(def), out var dir, out var time))
                return at;   // (out of its reach: as the game aims)
            Tell(t, $"a turret aims for the arc ({time:0.#} s of flight{(high ? ", high" : "")})");
            return from + (Vector3D)(dir * (float)Math.Max(1.0, (at - from).Length()));
        }
        catch (Exception e) { Fail("aim", e); return at; }
    }

    /// <summary>VerifyRules' answer: a target hidden from a turret whose shells fall is taken if an arc reaches it.</summary>
    public static int Sight(int state, AutoTargetingComponent t, Entity target)
    {
        try
        {
            // (the Grenade Launcher Turret: rockets and meteors aren't for grenades; the game's rocket turret takes them first)
            if (Features.On(Features.GrenadeWeapons) && target != null && target.TryGet<CubeGridComponent>() == null
                && target.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>() == null
                && GridRobotics.Game.GrenadeWeapons.LaunchSpeed(Weapon(t)?.LoadedProjectile) != null)
            {
                Tell(t, "a grenade launcher leaves rockets and meteors alone");
                return Blocked;
            }
            if (!Features.On(Features.ArtilleryArcs)) return state;
            if (state == Clear) { Plans.TryRemove((t, target), out _); return state; }   // (in plain sight: the flattest arc, AimPoint's own)
            if (state != Blocked || !Features.On(Features.IndirectFire) || target?.TryGet<CubeGridComponent>() == null) return state;   // (ships and bases only)
            var w = Weapon(t);
            var def = Falling(w);
            if (def == null) return state;
            long now = Now;
            if (Plans.TryGetValue((t, target), out var plan) && now - plan.At < RecheckMs) return plan.Clear ? Clear : state;
            plan = new Plan { At = now };
            Plans[(t, target)] = plan;
            if (!GridTargeting(t).IsEligibleTarget(target)) return state;
            var at = TargetPosition(t, target);
            if (t.TargetCategory != null && TargetBlock(t) == null && target.TryGet<CubeGridComponent>() != null) return state;   // (nothing of its kind there)
            var d = Definition(t);
            var from = Muzzle(t.Entity, w, out var frame);
            if ((at - from).Length() > d.MaxEngagementRange) return state;
            var g = Ballistics.TurretGravity(t, from);
            if (g.LengthSquared() < 0.0025f) return state;   // (no gravity, no arc: the straight line is the shot)
            var own = Ballistics.VelocityOf(t.Entity);
            var theirs = Ballistics.VelocityOf(target);
            var ownGrid = Block(t)?.Grid?.Entity;
            foreach (bool high in new[] { false, true })
            {
                if (!Ballistics.Solve(from, at, def.Velocity, own, theirs, g, high, Ballistics.StraightFor(def), out var dir, out var time)) continue;
                var local = Vector3.Transform(dir, Quaternion.Inverse(frame.Orientation));
                float tip = MathF.Atan2(local.Y, MathF.Sqrt(local.X * local.X + local.Z * local.Z));
                if (tip < d.MinElevationRad - d.AlignmentPrecisionThresholdRad || tip > d.MaxElevationRad + d.AlignmentPrecisionThresholdRad) continue;
                var mark = at + (Vector3D)(theirs * time);
                if (!Ballistics.ArcClear(Physics(t), t.Entity.Scene, from, dir * def.Velocity + own, g, Ballistics.StraightFor(def), time, mark, target, ownGrid)) continue;
                plan.Clear = true;
                plan.High = high;
                Tell(target, $"a turret lobs its shells over at a target it can't see straight ({(high ? "high" : "flat")} arc, {time:0.#} s)");
                return Clear;
            }
            return state;
        }
        catch (Exception e) { Fail("indirect fire", e); return state; }
    }

    /// <summary>At a turret's controls: its shot bent onto what the crosshair is on along the arc.</summary>
    public static void Converge(DirectControlConvergeTargetingComponent c)
    {
        var w = (_dcWeapon ??= AccessTools.FieldRefAccess<DirectControlConvergeTargetingComponent, ProjectileWeaponComponent>("_weapon"))(c);
        var def = Falling(w);
        if (def == null) return;
        var t = (_dcTargeting ??= AccessTools.FieldRefAccess<DirectControlConvergeTargetingComponent, AutoTargetingComponent>("_targeting"))(c);
        var d = (_dcDefinition ??= AccessTools.FieldRefAccess<DirectControlConvergeTargetingComponent, DirectControlConvergeTargetingDefinition>("_definition"))(c);
        var physics = (_dcPhysics ??= AccessTools.FieldRefAccess<DirectControlConvergeTargetingComponent, IPhysics>("_physics"))(c);
        var camera = (_dcCamera ??= AccessTools.FieldRefAccess<DirectControlConvergeTargetingComponent, Vector3>("_cameraOffset"))(c);
        if (t == null || d == null || physics == null) return;
        var frame = c.Entity.Data.GetWorldTransform();
        var barrel = t.Orientation.GetForward();
        var look = frame.Orientation * barrel;
        var eye = WorldTransform.Transform((Vector3D)(t.Orientation * camera + d.CameraAdditionalOffset), in frame);
        float reach = MathF.Max(d.MaxConvergenceDistance, MathF.Min(Ballistics.Reach, 10000f));
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = eye, Direction = look * reach };
        physics.CastRay(hits, in args, CollisionPreset.Closest);
        var offset = Quaternion.Identity;
        if (buffer.Count > 0 && (buffer[0].Position - eye).Length() >= d.MinConvergenceDistance)
        {
            var from = frame.Position + (Vector3D)(frame.Orientation * w.GetProjectileTransform().Position);
            var g = Ballistics.TurretGravity(t, from);
            if (Ballistics.Solve(from, buffer[0].Position, def.Velocity, Ballistics.VelocityOf(c.Entity), Vector3.Zero, g, false, Ballistics.StraightFor(def), out var dir, out _))
            {
                var local = Vector3.Normalize(Vector3.Transform(dir, Quaternion.Inverse(frame.Orientation)));
                if (MathF.Acos(Math.Clamp(Vector3.Dot(local, barrel), -1f, 1f)) <= MaxCorrection)
                    offset = Quaternion.CreateFromTwoVectors(barrel, local);
            }
        }
        t.SetOrientationOffset(offset);
        Tell(c, "at a turret's controls its shots fall onto what the crosshair is on");
    }

    /// <summary>Forgets what's old (the server's frame).</summary>
    internal static void Prune(long now)
    {
        foreach (var kv in Plans)
            if (now - kv.Value.At > 10000) Plans.TryRemove(kv.Key, out _);
    }

    // ---------------------------------------------------------------- the patches
    /// <summary>AlignToTarget aims at AimPoint (its one call of GetTargetPosition, swapped).</summary>
    [Feature(Features.ArtilleryArcs + "|" + Features.GrenadeWeapons)]
    [HarmonyPatch(typeof(AutoTargetingComponent), "AlignToTarget")]
    static class AlignPatch
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var theirs = AccessTools.Method(typeof(AutoTargetingComponent), "GetTargetPosition");
            var ours = AccessTools.Method(typeof(ArtilleryAim), nameof(AimPoint));
            int n = 0;
            foreach (var ci in code)
            {
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo m && m == theirs)
                {
                    n++;
                    yield return new CodeInstruction(OpCodes.Call, ours) { labels = ci.labels, blocks = ci.blocks };
                    continue;
                }
                yield return ci;
            }
            ModLog.Write($"artillery arcs: turrets' aim takes the arc ({n} place(s) in AlignToTarget)");
        }
    }

    /// <summary>VerifyRules' every answer passes through Sight (its own enum: an int on the stack).</summary>
    [Feature(Features.ArtilleryArcs + "|" + Features.GrenadeWeapons)]
    [HarmonyPatch(typeof(AutoTargetingComponent), "VerifyRules")]
    static class SightPatch
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var ours = AccessTools.Method(typeof(ArtilleryAim), nameof(Sight));
            int n = 0;
            foreach (var ci in code)
            {
                if (ci.opcode == OpCodes.Ret)
                {
                    n++;
                    yield return new CodeInstruction(OpCodes.Ldarg_0) { labels = ci.labels, blocks = ci.blocks };
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, ours);
                    yield return new CodeInstruction(OpCodes.Ret);
                    continue;
                }
                yield return ci;
            }
            ModLog.Write($"artillery arcs: turrets' sight checks arcs ({n} return(s) in VerifyRules)");
        }
    }

    /// <summary>At a turret's controls: the game's straight bend onto the crosshair, redone along the arc.</summary>
    [Feature(Features.ArtilleryArcs)]
    [HarmonyPatch(typeof(DirectControlConvergeTargetingComponent), "OnGetConvergencePointJob")]
    static class ConvergePatch
    {
        static void Postfix(DirectControlConvergeTargetingComponent __instance)
        {
            try { Converge(__instance); }
            catch (Exception e) { Fail("controls", e); }
        }
    }
}
