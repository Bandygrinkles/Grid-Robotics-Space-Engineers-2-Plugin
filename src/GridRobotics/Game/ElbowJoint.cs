using System;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Elbow Joint (sdkmod Assets/ElbowJoint, tools/elbow): a rotor whose turntable carries a hinge, so its top spins and
/// bends. One block can't hold both joints, so as an Elbow Joint builds its turntable (the game's
/// ToppedMechanicalBlockComponent.RequestSpawnTop: the turntable alone on a new grid, GridBuilder.BuildOne) the Elbow Hinge
/// is added to that grid on top of it, if its space is free; the hinge then builds its own head (the game's spawn). Without
/// the plugin the Elbow Joint builds only its turntable and the hinge is placed on it by hand.
/// </summary>
static class ElbowJoint
{
    // each size: the Elbow Joint's block, the Elbow Hinge's server prefab, how many cells over the turntable's it sits
    // (tools/elbow/make_elbow.py checks these against what it writes)
    static readonly (Guid Joint, Guid Hinge, int Up)[] Sizes =
    {
        (new Guid("6560baf6-fb88-ef2b-fd09-b7cb204bd6e0"), new Guid("e7d70b18-39c6-f791-1bd4-2c2df8b72f4c"), 2),   // 2.5 m (all in one cube; 6 before)
        (new Guid("3de57b98-65e6-db91-159e-144dac341bb3"), new Guid("5e94be98-1469-85a3-8fe4-c64ba0423d16"), 1),   // 0.5 m (2 before)
    };

    [ThreadStatic] static int _size;                              // (1 + the size of the Elbow Joint building its top; 0: none)
    [ThreadStatic] static ToppedMechanicalBlockComponent _joint;

    internal static void Spawning(ToppedMechanicalBlockComponent joint)
    {
        Done();
        Guid? id = null;
        try { id = joint?.Entity?.TryGet<CubeBlockComponent>()?.Definition?.Guid; } catch { }
        if (id == null) return;
        for (int i = 0; i < Sizes.Length; i++)
            if (Sizes[i].Joint == id.Value)
            {
                _size = i + 1;
                _joint = joint;
                return;
            }
    }

    internal static void Done()
    {
        _size = 0;
        _joint = null;
    }

    /// <summary>The grid about to be built: an Elbow Joint's turntable alone gets the Elbow Hinge on top.</summary>
    internal static void Building(GridBuilder builder)
    {
        int size = _size - 1;
        var joint = _joint;
        Done();   // (the hinge's own head is built inside BuildOne: not ours)
        if (size < 0 || joint == null) return;
        try
        {
            EntityObjectBuilder turntable = null;
            int count = 0;
            foreach (var b in builder.IterateBlocks())
            {
                turntable ??= b;
                count++;
            }
            if (turntable == null || count != 1) return;

            var (_, hingeId, up) = Sizes[size];
            if (!Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(hingeId, out var prefab))
            {
                ModLog.Write("elbow joint: the Elbow Hinge isn't loaded (Grid Robotics' SDK content); the turntable is built alone");
                return;
            }
            var hinge = prefab.Get();
            var cell = new Vector3I(0, up, 0);
            if (!Free(joint, builder, hinge, cell))
            {
                ModLog.Write("elbow joint: no room for its hinge over the turntable; the turntable is built alone");
                return;
            }
            builder.AddBlock(cell, IntegerOrientation.Identity, hinge);
            var under = turntable.OB<CubeBlockComponent, CubeBlockObjectBuilder>();
            var block = hinge.OB<CubeBlockComponent, CubeBlockObjectBuilder>();
            block.Color = under.Color;
            if (under.EphemeralFirstItem)   // (survival: the game starts the turntable as a frame; the hinge the same)
            {
                block.BuildProgress = hinge.Definition<CubeBlockComponent, CubeBlockDefinition>().GetInitialBuildProgress();
                block.EphemeralFirstItem = true;
            }
        }
        catch (Exception e) { ModLog.Error("elbow joint: adding its hinge", e); }
    }

    /// <summary>The Control Panel lists an Elbow Hinge with its Elbow Joint, not under its turntable's grid (one page can't
    /// hold both: the panel merges the same kind of controls): the grid to list a block of the turntable's grid under, the
    /// Joint's, or null.</summary>
    internal static Entity PanelGridOf(Entity block, Entity grid)
    {
        if (block == null || grid == null || !block.Components.Any(c => c is MechanicalBlockComponent and not MechanicalTopComponent)) return null;
        var kids = grid.TryGet<HierarchyComponent>()?.Children;
        if (kids == null) return null;
        foreach (var k in kids)
        {
            if (k == null) continue;
            foreach (var c in k.Components)
                if (c is MechanicalTopComponent top && top.ConnectedEntity is { } joint && IsJoint(joint))
                    return joint.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        }
        return null;
    }

    internal static bool IsJoint(Entity e)
    {
        Guid? id = null;
        try { id = e.TryGet<CubeBlockComponent>()?.Definition?.Guid; } catch { }
        if (id == null) return false;
        foreach (var s in Sizes)
            if (s.Joint == id.Value) return true;
        return false;
    }

    /// <summary>Is the hinge's space over the turntable free of everything but the Elbow Joint's own grid (as the game
    /// checks the turntable's)?</summary>
    static bool Free(ToppedMechanicalBlockComponent joint, GridBuilder builder, EntityObjectBuilder hinge, Vector3I cell)
    {
        var physics = joint.Entity.GetSession()?.TryGet<IPhysics>();
        var grid = joint.Entity.TryGet<CubeBlockComponent>()?.Grid;
        var model = hinge.Definition<BlockModelComponent, BlockModelComponentDefinition>();
        if (physics == null || grid == null || model?.Collider == null) return true;
        WorldTransform at = builder.CompileObjectBuilder().OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform;
        at = new WorldTransform(at.Position + Vector3D.Transform(0.25 * (Vector3D)cell, at.Orientation), at.Orientation);
        using Buffer<NearestQueryHit, Inline16<NearestQueryHit>> hits = default;
        Buffer<DEntity> ignored = default;
        ignored.Add(grid.DEntity);
        using ColliderQueryArgs args = new ColliderQueryArgs
        {
            Collider = model.Collider,
            Transform = at,
            MaxDistance = -0.02f,
            IgnoredEntities = ignored,
        };
        physics.QueryCollider(hits, in args, default(CollisionPreset));
        return hits.Count == 0;
    }
}

[Feature(Features.ElbowJoints)]
[HarmonyPatch(typeof(ToppedMechanicalBlockComponent), nameof(ToppedMechanicalBlockComponent.RequestSpawnTop))]
static class ElbowSpawnTopPatch
{
    static void Prefix(ToppedMechanicalBlockComponent __instance) => ElbowJoint.Spawning(__instance);

    static Exception Finalizer(Exception __exception)
    {
        ElbowJoint.Done();
        return __exception;
    }
}

[Feature(Features.ElbowJoints)]
[HarmonyPatch(typeof(GridBuilder), nameof(GridBuilder.BuildOne))]
static class ElbowBuildPatch
{
    static void Prefix(GridBuilder __instance) => ElbowJoint.Building(__instance);
}

/// <summary>The Control Panel: an Elbow Hinge listed in its Elbow Joint's grid (ElbowJoint.PanelGridOf), when that grid is
/// listed already (the panel opened from the Joint's side); else under its own, as the game does.</summary>
[Feature(Features.ElbowJoints)]
[HarmonyPatch(typeof(StreamedControlPanelSessionComponent), nameof(StreamedControlPanelSessionComponent.AddEntity))]
static class ElbowPanelPatch
{
    static bool _told;

    static void Prefix(StreamedControlPanelSessionComponent __instance, Entity entity, ref Entity parent, ControlPanelListModel model)
    {
        try
        {
            var joint = ElbowJoint.PanelGridOf(entity, parent);
            if (joint != null && joint != parent && __instance.GetRoots(model).Contains(joint)) parent = joint;
        }
        catch (Exception e)
        {
            if (!_told) ModLog.Write($"elbow joint: the Control Panel lists its hinge under its own grid ({e.GetType().Name}: {e.Message})");
            _told = true;
        }
    }
}
