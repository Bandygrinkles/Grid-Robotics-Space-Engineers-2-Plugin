// Tank Treads: a tank turns on the spot (runs on the server). The game's wheels can't run one side backward, so while the
// driver holds A or D the server turns a vehicle with track pieces about its controller's up, at up to MaxTurn, as a
// tank's tracks would (the game's own steering turns the pieces' wheels only a little).
using System;
using System.Collections.Concurrent;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;

namespace GridRobotics.Treads;

/// <summary>Turning on the spot with A/D for vehicles on track pieces (server).</summary>
public static partial class TreadSteer
{
    private const float MaxTurn = 0.8f;      // rad/s at full A or D (46 degrees a second)
    private const float TurnRate = 2.5f;     // rad/s each second, toward it

    private static readonly ConcurrentDictionary<Entity, long> Tracked = new();   // a grid with track pieces: when last seen
    private static readonly ConcurrentDictionary<Entity, long> TurnedAt = new();  // a grid being turned: when last
    private static int _turns;

    [After(typeof(TransformsFinalized))]
    private class Pieces : JobGroup
    {
    }

    [After(typeof(Pieces))]
    private class Turning : JobGroup
    {
    }

    /// <summary>Each track piece on the server: its grid has tracks.</summary>
    [Pieces]
    [MustHave(typeof(WheelCornerModuleComponent))]
    private static void Piece(Entity entity)
    {
        try
        {
            if (entity.GetComposition()?.Guid != TreadIds.PieceServer || TreadShared.IsClient(entity))
                return;

            Entity grid = entity.TryGet<CubeBlockComponent>()?.Grid?.Entity;
            if (grid != null)
                Tracked[grid] = TreadShared.Now;
        }
        catch (Exception e)
        {
            TreadShared.Failed("TreadSteer.Piece", e);
        }
    }

    /// <summary>A driven grid with track pieces: A/D turn it about its controller's up.</summary>
    [Turning]
    [MustHave(typeof(CubeGridComponent))]
    private static void Turn(Entity entity, in ControlData control, in ControlReferenceOrientation reference, Writable<RigidBodyData> body)
    {
        try
        {
            long now = TreadShared.Now;
            if (!Tracked.TryGetValue(entity, out long seen) || now - seen > 1000 || TreadShared.IsClient(entity))
                return;

            float steer = control.Movement.X;   // (right - left)
            if (MathF.Abs(steer) < 0.01f)
            {
                TurnedAt.TryRemove(entity, out _);
                return;
            }

            float dt = TurnedAt.TryGetValue(entity, out long last) ? Math.Clamp((now - last) / 1000f, 0f, 0.05f) : 1f / 60f;
            TurnedAt[entity] = now;
            WorldTransform gt = entity.Data.GetWorldTransform();
            Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.Transform(Vector3.Up, reference.Orientation), gt.Orientation));
            RigidBodyData rb = body.Value;
            Vector3 spin = rb.AngularVelocity;
            float about = spin.X * up.X + spin.Y * up.Y + spin.Z * up.Z;
            float change = Math.Clamp(-steer * MaxTurn - about, -TurnRate * dt, TurnRate * dt);
            rb.AngularVelocity = spin + up * change;
            body.Value = rb;
            if (++_turns == 1)
                TreadShared.Say("steering: a tracked vehicle turned on the spot (A/D)");
        }
        catch (Exception e)
        {
            TreadShared.Failed("TreadSteer.Turn", e);
        }
    }
}
