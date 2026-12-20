// Grid Robotics: the hostile ships' motion. The plugin's ship pilot (Game/HostileShips.cs) decides each ship's wanted
// velocity and spin on the server; this engine job applies them to the ship's main grid each frame, where the game's
// physics reads a body's velocity (as Gravity Waves' beams steer the grids they hold). Also the flying grid NPC mechs'
// grids (Game/GridNpcFlight.cs): each sent to its place in the body's pose. Compiled as a mod's script
// (tools/script_build.py) and run by the plugin (Game/ScriptMods.cs).
using System;
using System.Collections.Concurrent;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;

namespace GridRobotics.Ships;

/// <summary>The hostile ships' wanted motion (the plugin's pilot: server) and the job that applies it.</summary>
public static partial class ShipMotion
{
    /// <summary>A ship's wanted velocity and spin (world space, m/s and rad/s), and when they were set (Now).</summary>
    public sealed class Want
    {
        public Vector3 Linear, Angular;
        public long At;
    }

    /// <summary>The ships flown now, by their main grid (the server's entity).</summary>
    public static readonly ConcurrentDictionary<Entity, Want> Ships = new();

    /// <summary>Milliseconds since the PC started.</summary>
    public static long Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>A flying grid NPC mech's grid (Grid Robotics: in the air its body flies on the game's physics): where it
    /// should be after the next physics step (its origin and turn), how long a step is, how fast it may go, and how hard it
    /// may be sped up and turned (m/s^2, rad/s^2; 0: as hard as it takes).</summary>
    public sealed class Place
    {
        public Vector3D Pos;
        public Quaternion Rot = Quaternion.Identity;
        public float Dt = 1f / 60f, MaxLinear = 80f, MaxAngular = 10f;
        public float MaxAccel, MaxSpinAccel;
        public long At;

        // what the last physics step left it with (Settled), when: the limits count from these, not from what the game's
        // own grid systems (its thrusters' dampeners and overrides, its gyroscopes) add before Track
        public Vector3 StepLinear, StepAngular;
        public long StepAt;
    }

    /// <summary>The flying mechs' grids now (the server's entities).</summary>
    public static readonly ConcurrentDictionary<Entity, Place> Placed = new();

    [After(typeof(TransformsFinalized))]
    private class Late : JobGroup
    {
    }

    /// <summary>Right after the physics step: a flying mech's grid's velocities as the step left them (what it met in it
    /// included).</summary>
    [After(typeof(Keen.Game2.Simulation.Physics))]
    private class AfterStep : JobGroup
    {
    }

    /// <summary>
    /// Each frame, each placed grid: its velocities after the physics step, the base Track's limits count. Counted from its
    /// velocities right before the step, the game's own dampeners' braking on its torso, which grows with its speed, was
    /// counted as something met: past about 20 m/s Track could no longer undo it, the torso fell a step behind, and its
    /// flight read that as a wall.
    /// </summary>
    [AfterStep]
    [MustHave(typeof(CubeGridComponent))]
    private static void Settled(Entity entity, in RigidBodyData body)
    {
        try
        {
            if (Placed.IsEmpty || !Placed.TryGetValue(entity, out Place p))
                return;

            p.StepLinear = body.LinearVelocity;
            p.StepAngular = body.AngularVelocity;
            p.StepAt = Now;
        }
        catch (Exception e)
        {
            Keen.VRage.Library.Diagnostics.Log.Default?.WriteLine("[GridRobotics.Ships] Settled failed: " + e.Message);
        }
    }

    /// <summary>Right before the physics step, after the game's own grid systems (thrusters, gyroscopes), which push and
    /// turn a grid with what they add to its velocities: set last, a mech's grids go where they are sent (set after the
    /// step, its torso's thrusters (their dampeners, the flames' overrides) and gyroscopes shoved it about under its head
    /// and limbs).</summary>
    [After(typeof(Keen.Game2.Simulation.GridUpdateOrder.UpdateSystems))]
    [Before(typeof(Keen.Game2.Simulation.Physics))]
    private class BeforeStep : JobGroup
    {
    }

    /// <summary>Each frame, each grid: a flying mech's grid given the velocities that take it to its place by the next
    /// physics step, from where its centre of mass is now (the physics turns a body about it), changed by at most its
    /// MaxAccel and MaxSpinAccel a step. What it hits stops it. A place older than half a second is let go of.</summary>
    [BeforeStep]
    [MustHave(typeof(CubeGridComponent))]
    private static void Track(Entity entity, in WorldTransform transform, in RigidBodyMassProperties mass, Writable<RigidBodyData> body)
    {
        try
        {
            if (Placed.IsEmpty || !Placed.TryGetValue(entity, out Place p))
                return;

            if (Now - p.At > 500)
                return;

            float dt = p.Dt > 0.001f ? p.Dt : 1f / 60f;
            Vector3 com = mass.CenterOfMass;
            Vector3D from = transform.Position + (Vector3D)Vector3.Transform(com, transform.Orientation);
            Vector3D to = p.Pos + (Vector3D)Vector3.Transform(com, p.Rot);
            Vector3 v = (Vector3)((to - from) / dt);
            float speed = v.Length();
            if (speed > p.MaxLinear)
                v *= p.MaxLinear / speed;

            // the turn left to make (world axis), the short way round
            Quaternion d = p.Rot * Quaternion.Conjugate(transform.Orientation);
            if (d.W < 0f)
                d = new Quaternion(-d.X, -d.Y, -d.Z, -d.W);

            Vector3 axis = new Vector3(d.X, d.Y, d.Z);
            float s = axis.Length();
            Vector3 w = Vector3.Zero;
            if (s > 1e-6f)
            {
                w = axis / s * (2f * MathF.Atan2(s, d.W) / dt);
                float spin = w.Length();
                if (spin > p.MaxAngular)
                    w *= p.MaxAngular / spin;
            }

            // changed only so much a step from what the last physics step left it with: held back by something (a ship),
            // the next step presses it on with its own mass times MaxAccel, no harder. Set anew outright, it was driven on
            // as if it weighed nothing and flung a ship hundreds of times heavier. (What the game's own thrusters and
            // gyroscopes added since that step is undone in full, as before: Settled.)
            ref RigidBodyData rb = ref body.WritableValue;
            bool settled = p.StepAt > 0 && Now - p.StepAt < 100;
            Vector3 baseV = settled ? p.StepLinear : rb.LinearVelocity;
            Vector3 baseW = settled ? p.StepAngular : rb.AngularVelocity;
            if (p.MaxAccel > 0f)
            {
                Vector3 dv = v - baseV;
                float most = p.MaxAccel * dt, len = dv.Length();
                if (len > most)
                    v = baseV + dv * (most / len);
            }

            if (p.MaxSpinAccel > 0f)
            {
                Vector3 dw = w - baseW;
                float most = p.MaxSpinAccel * dt, len = dw.Length();
                if (len > most)
                    w = baseW + dw * (most / len);
            }

            rb.LinearVelocity = v;
            rb.AngularVelocity = w;
        }
        catch (Exception e)
        {
            Keen.VRage.Library.Diagnostics.Log.Default?.WriteLine("[GridRobotics.Ships] Track failed: " + e.Message);
        }
    }

    /// <summary>Each frame, each grid: a flown ship's main grid steered most of the way to its wanted motion (it flies on
    /// the game's physics: collisions, its weight on the ground, damage). A plan older than half a second is let go of.</summary>
    [Late]
    [MustHave(typeof(CubeGridComponent))]
    private static void Fly(Entity entity, Writable<RigidBodyData> body)
    {
        try
        {
            if (Ships.IsEmpty || !Ships.TryGetValue(entity, out Want want))
                return;

            if (Now - want.At > 500)
                return;

            ref RigidBodyData rb = ref body.WritableValue;
            rb.LinearVelocity = Vector3.Lerp(rb.LinearVelocity, want.Linear, 0.25f);
            rb.AngularVelocity = Vector3.Lerp(rb.AngularVelocity, want.Angular, 0.3f);
        }
        catch (Exception e)
        {
            Keen.VRage.Library.Diagnostics.Log.Default?.WriteLine("[GridRobotics.Ships] Fly failed: " + e.Message);
        }
    }
}
