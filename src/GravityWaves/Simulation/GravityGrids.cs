// Gravity Waves: what the Gravity Wave Gun may take, and what it moves with it (server).
//
// - A grid's assembly: the grid and every grid jointed to it through hinges, rotors and pistons (a mechanical block whose
//   top part is on another grid), either way round, as far as the joints go: held and moved as one (a joint is found
//   from its base's block, so the grids looked at are those near each grid of the assembly, their origins within both
//   their sizes and 20 m of each other).
// - A player at the controls of a seat or cockpit on the assembly (not an NPC in a seat: the game's
//   INPCIdentityProvider): the gun won't take it, and lets go if a player sits down in what it holds.
// - How heavy it may be where it is: the gun lifts with a force that holds 70 t up against 1 g, so its limit is 70 t
//   divided by the gravity where the grid is (in g: 35 t in 2 g, 140 t in half a g), and at most 2200 t (from about
//   0.03 g down to none, where only its inertia matters).
using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Gravity;

/// <summary>A grid's jointed assembly, its pilot, and how heavy the gun lets it be where it is.</summary>
public static class GravityGrids
{
    /// <summary>kg the gun lifts in 1 g (70 t).</summary>
    public const float MaxMassIn1G = 70000f;

    /// <summary>kg the gun moves in no gravity at all (2,200 t).</summary>
    public const float MaxMassIn0G = 2200000f;

    /// <summary>1 g, in m/s².</summary>
    public const float StandardGravity = 9.81f;

    /// <summary>The heaviest the gun lifts where gravity is g (in g): 70 t / g, at most 2200 t.</summary>
    public static float MaxMassAt(float g) => g <= 1e-4f ? MaxMassIn0G : MathF.Min(MaxMassIn0G, MaxMassIn1G / g);

    /// <summary>The gravity on a grid, in g (planets' and gravity generators' together: the game's GravityEffectData).</summary>
    public static float GravityAt(Entity grid) =>
        grid.Data.TryGet<GravityEffectData>(out GravityEffectData gravity) ? gravity.GravitySum.Length() / StandardGravity : 0f;

    /// <summary>A grid's half size (its bounding box's half diagonal; 1 m if it has none).</summary>
    public static float SizeOf(Entity grid) =>
        grid.Data.TryGet<BoundingBoxData>(out BoundingBoxData bb) ? bb.BoundingBox.Size.Length() * 0.5f : 1f;

    /// <summary>The assembly of a grid (server): the grid first, then the grids jointed to it, nearest joints first.</summary>
    public static List<Entity> AssemblyOf(Entity grid)
    {
        List<Entity> result = new();
        if (grid?.Scene == null)
            return result;

        result.Add(grid);
        Session session = grid.GetSession();
        List<(Entity Grid, Vector3D At, float Size)> all = new();
        foreach (Entity g in session.GetEntitiesOfType<CubeGridComponent>())
        {
            if (g?.Scene != null)
                all.Add((g, g.Data.GetWorldTransform().Position, SizeOf(g)));
        }

        Dictionary<Entity, List<Entity>> links = new();   // (each grid's joints, found from either side)
        HashSet<Entity> looked = new();
        HashSet<Entity> seen = new() { grid };
        Queue<Entity> queue = new();
        queue.Enqueue(grid);
        while (queue.Count > 0)
        {
            Entity g = queue.Dequeue();
            if (g.Scene == null)
                continue;

            Vector3D at = g.Data.GetWorldTransform().Position;
            float size = SizeOf(g);
            Look(g, looked, links);
            foreach ((Entity other, Vector3D otherAt, float otherSize) in all)   // (a base on a grid nearby whose top is on this one)
            {
                if (other == g || seen.Contains(other))
                    continue;

                double reach = size + otherSize + 20;
                if ((otherAt - at).LengthSquared() < reach * reach)
                    Look(other, looked, links);
            }

            if (!links.TryGetValue(g, out List<Entity> next))
                continue;

            foreach (Entity o in next)
            {
                if (seen.Add(o))
                {
                    result.Add(o);
                    queue.Enqueue(o);
                }
            }
        }

        return result;
    }

    /// <summary>A grid's joints: each of its mechanical blocks whose top part is on another grid links the two.</summary>
    private static void Look(Entity grid, HashSet<Entity> looked, Dictionary<Entity, List<Entity>> links)
    {
        if (!looked.Add(grid))
            return;

        foreach (Entity block in BlocksOf(grid))
        {
            MechanicalBlockComponent mech = MechOf(block);
            if (mech == null || !mech.IsConnected)
                continue;

            Entity other = GridOf(mech.ConnectedEntity);
            if (other == null || other == grid)
                continue;

            Link(links, grid, other);
            Link(links, other, grid);
        }
    }

    private static void Link(Dictionary<Entity, List<Entity>> links, Entity a, Entity b)
    {
        if (!links.TryGetValue(a, out List<Entity> list))
            links[a] = list = new List<Entity>();
        if (!list.Contains(b))
            list.Add(b);
    }

    /// <summary>How far an assembly reaches round a point: the farthest of its grids' bounds from it.</summary>
    public static float ReachRound(IEnumerable<Entity> grids, Vector3D point)
    {
        float reach = 1f;
        foreach (Entity g in grids)
        {
            if (g?.Scene == null)
                continue;

            WorldTransform wt = g.Data.GetWorldTransform();
            reach = MathF.Max(reach, (float)(GravityGun.Centre(g, in wt) - point).Length() + SizeOf(g));
        }

        return reach;
    }

    /// <summary>A player (not an NPC) in a seat or cockpit on any of these grids, or null.</summary>
    public static Entity PilotOf(Session server, IEnumerable<Entity> grids)
    {
        INPCIdentityProvider ids = server.TryGet<INPCIdentityProvider>();
        foreach (Entity g in grids)
        {
            if (g?.Scene == null)
                continue;

            foreach (Entity block in BlocksOf(g))
            {
                SeatComponent seat = SeatOf(block);
                if (seat == null || !seat.HasPilot)
                    continue;

                Entity pilot = seat.Pilot;
                if (pilot != null && (ids == null || !ids.IsNPC(pilot)))
                    return pilot;
            }
        }

        return null;
    }

    private static Entity GridOf(Entity e)
    {
        if (e == null)
            return null;
        if (e.TryGet<CubeGridComponent>() != null)
            return e;
        return e.TryGet<CubeBlockComponent>()?.Grid?.Entity;
    }

    private static IEnumerable<Entity> BlocksOf(Entity grid) =>
        grid.TryGet<HierarchyComponent>()?.Children?.Where(c => c.TryGet<CubeBlockComponent>() != null) ?? Enumerable.Empty<Entity>();

    private static MechanicalBlockComponent MechOf(Entity e)
    {
        if (e == null || e.Components.IsDefault)
            return null;

        foreach (Component c in e.Components)
        {
            if (c is MechanicalBlockComponent m)
                return m;
        }

        return null;
    }

    private static SeatComponent SeatOf(Entity block)
    {
        if (block == null || block.Components.IsDefault)
            return null;

        foreach (Component c in block.Components)
        {
            if (c is SeatComponent s)
                return s;
        }

        return null;
    }
}
