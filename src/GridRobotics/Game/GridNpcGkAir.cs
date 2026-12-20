using System;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Wind;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Movement;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Shared.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK's copy under the game's own dampeners and wind. The stage is out in open space, where there is no wind and the copy
/// is switched off, so both are done here as the game does them.
///
/// Dampeners: the game's inertial dampening (ThrustComponent.ComputeInertiaDampening: its own curve, read from the copy's
/// movement definition) brakes every part toward rest, as hard as the copy's thrusters could (their rated thrust in the
/// air where the player is, over its mass), never less than enough to hold its own weight. The editor's Dampener slider is
/// their strength, off to 4x. Wind: the game's wind force (WindGeneratorComponent.ApplyWindForce) with the wind and the air
/// where the player stands, turned onto the stage as it blows about the player's view.
/// </summary>
public static partial class GridNpc
{
    sealed partial class GkCopy
    {
        public float Thrust = -1f, Mass;                                   // its thrusters' rated push (N) and its mass (kg), read once
        public (float MinF, float MaxF, float MinSpeed)? Curve;            // the game's dampening curve (its movement definition)
        public Entity AirFrom; public double AirAt = -100; public float Air; // the player: the air and wind there
    }

    static bool _gkWindLogged, _gkDampLogged;

    /// <summary>The game's wind where the player is, on the copy's grids (each tick on the physics).</summary>
    static void GkWind(Session server, GkCopy c, float dt, double now)
    {
        if (now - c.AirAt > 1.0)
        {
            c.AirAt = now;
            c.AirFrom = GkPlayer(server);
            c.Air = c.AirFrom != null && c.AirFrom.Data.TryGet<AirData>(out var air) ? air.Density : 0f;
        }
        if (dt <= 0f || c.Air <= 0f || c.AirFrom == null || !Live(c.AirFrom) || c.Grids == null) return;
        if (!c.AirFrom.Data.TryGet<WindData>(out var wind) || wind.Speed <= 0f || wind.Direction.LengthSquared() < 1e-6f) return;
        var ground = RigStage.GroundNow;
        if (ground == null) return;
        // (as it blows about the player's view and ground, so about the stage's)
        var dir = Vector3.Normalize(Vector3.Transform(Vector3.Transform(wind.Direction, Quaternion.Inverse(ground.Rot)), c.Stage.Orientation));
        var windV = dir * wind.Speed;
        for (int i = 0; i < c.Grids.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g) || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
            if (!g.Data.TryGet<RigidBodyMassProperties>(out var mp) || mp.InvMass <= 0f || !g.Data.TryGet<BoundingBoxData>(out var bb)) continue;
            var rel = windV - rb.LinearVelocity;
            float n = rel.Length();
            if (n < 0.001f) continue;
            var d = rel / n;
            var local = Vector3.Transform(d, Quaternion.Inverse(g.Data.GetWorldTransform().Orientation));
            var size = bb.BoundingBox.Max - bb.BoundingBox.Min;
            float area = MathF.Abs(local.X) * size.Y * size.Z + MathF.Abs(local.Y) * size.X * size.Z + MathF.Abs(local.Z) * size.X * size.Y;
            float push = 0.5f * c.Air * area * wind.Speed * n;                          // (N, as the game's)
            float dv = MathF.Min(MathF.Min(push * dt * mp.InvMass, 5f * dt * 60f), n);   // (the game's cap: 5 m/s a tick)
            rb.LinearVelocity += d * dv;
            g.Data.Set(rb);
        }
        if (!_gkWindLogged) { _gkWindLogged = true; ModLog.Write($"rig editor (GK): the game's wind where the player is blows on the copy ({wind.Speed:0.0} m/s, air density {c.Air:0.00})"); }
    }

    /// <summary>Its thrusters' rated push and its mass, and the game's dampening curve, read once.</summary>
    static void GkThrustOf(GkCopy c)
    {
        float mass = 0f, thrust = 0f; int n = 0;
        var cfg = Singleton<DefinitionManager>.Instance.GetConfiguration<ThrustClassesConfiguration>();
        foreach (var g in c.Spawned)
        {
            if (!Live(g)) continue;
            if (g.Data.TryGet<RigidBodyMassProperties>(out var mp) && mp.InvMass > 1e-9f) mass += 1f / mp.InvMass;
            foreach (var blk in BlocksOf(g))
            {
                var t = Find<ThrusterComponent>(blk);
                if (t?.Definition == null) continue;
                float eff = 1f;
                try { if (cfg != null && cfg.ThrustClasses.TryGetValue(t.Definition.ThrustClass, out var cls)) eff = GridMovementCollectorComponent.GetThrustEfficiency(in cls, c.Air, 0f); } catch { }
                thrust += t.Definition.ThrustPower * eff; n++;
            }
        }
        c.Thrust = thrust; c.Mass = mass;
        try
        {
            if (Live(c.Main) && c.Main.Data.TryGet<MovementData>(out var md))
            {
                var def = md.Definition.Value;
                if (def != null) c.Curve = (def.ThrusterDampenerMinSpeedFactor, def.ThrusterDampenerMaxSpeedFactor, def.ThrusterDampenerCurveMinSpeed);
            }
        }
        catch { }
        if (!_gkDampLogged)
        {
            _gkDampLogged = true;
            ModLog.Write($"rig editor (GK): its dampeners brake it as the game's: {n} thruster(s), {thrust / 1000f:0} kN over {mass:0} kg ({(mass > 1f ? thrust / mass : 0f):0.0} m/s^2; never less than holds its own weight), the game's curve {(c.Curve.HasValue ? "read" : "not found (braked to rest)")}");
        }
    }

    /// <summary>The game's inertial dampeners on every part of the copy, at the Dampener slider's strength (0: off).</summary>
    static void GkDampeners(GkCopy c, float dt)
    {
        if (c.Damp <= 0f || dt <= 0f || c.Grids == null) return;
        if (c.Thrust < 0f) GkThrustOf(c);
        float own = c.Mass > 1f ? c.Thrust / c.Mass : 0f;              // what its thrusters could brake it at
        float hold = 1.5f * 9.81f * MathF.Max(c.G, 0.1f);              // (no thrusters, or too few: enough to hold its weight)
        float brake = MathF.Max(own, hold) * c.Damp;
        // (a set of parts joined by their joints braked as one: its fastest point by the game's curve, the rest of it
        // alike, so none of its joints is pulled on. Braked part by part, each was slowed apart from what it hung from and
        // its joint hauled it back. The set in the player's hand isn't braked, as the part held wasn't)
        foreach (var set in GkAssemblies(c))
        {
            if (set.Mixed || (c.DragPart >= 0 && set.Parts.Contains(c.DragPart))) continue;
            float s = 0f;
            foreach (int i in set.Parts)
            {
                var g = c.Grids[i];
                if (!g.Data.TryGet<RigidBodyData>(out var rb)) continue;
                var (fv, _) = GkFrame(set, g);
                s = MathF.Max(s, (rb.LinearVelocity - fv).Length());
            }
            if (s < 1e-4f) continue;
            // (the game's curve: what it brakes in a tick at this speed; slow, all of it)
            float want = s;
            if (c.Curve is { } k && s > k.MinSpeed) { float s2 = s + k.MinF; want = 0.0001f * k.MaxF * s2 * s2 * 0.5f; }
            float by = MathF.Min(s, MathF.Min(want * dt * 60f, brake * dt));
            float f = 1f - by / s;
            if (set.Parts.Count == 1 && !set.Anchored)
            {
                // (a part alone: its speed braked, its spin left, as always)
                var g1 = c.Grids[set.Parts[0]];
                if (g1.Data.TryGet<RigidBodyData>(out var r1)) { r1.LinearVelocity *= f; g1.Data.Set(r1); }
            }
            else GkSetScale(c, set, f, f, set.Anchored ? Vector3.Zero : GkSetV(c, set));
        }
    }
}
