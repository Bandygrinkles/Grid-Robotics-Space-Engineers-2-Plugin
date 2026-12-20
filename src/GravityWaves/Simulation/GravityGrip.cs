// Gravity Waves: where a gravity beam takes hold of the grid it holds (server). The beam holds the grid by its centre of
// mass, which is usually inside a block, or in thin air when the grid is open there (a ring's middle). So its tip ends
// on the grid's face instead:
// - where the beam's line from the muzzle to the grid's centre first meets the grid (or a grid jointed to it), from
//   outside;
// - the centre in open space: the beam snaps to the grid's face nearest the centre (rays out from the centre along the
//   grid's own axes and diagonals), and on it the point the beam meets first from the muzzle, aimed just past that face
//   away from the centre (the face's side towards the beam, by the opening's edge), kept while that block is there and
//   still the first of the grid on the beam's way to it.
// Kept in the grid's own axes, so it moves and turns with the grid; one way taken over the other only once the last has
// held a few frames (no flicking at a ring's edge).
using System;
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;

namespace GridRobotics.Gravity;

/// <summary>A hold's grip on its grid's face (server).</summary>
public sealed class GravityGrip
{
    private const int HoldFrames = 8;   // frames a grip's way holds before the other is taken
    private const int LookEvery = 30;   // frames between looks that a snapped grip's block is still there, still in the beam's way
    private static readonly Vector3[] Ways = MakeWays();   // the grid's own axes and diagonals (26): where the nearest face is looked for
    private static readonly double[] Past = { 0.3, 0.6, 1.0 };   // m: how far past the nearest face the beam is aimed to snap to it

    private Vector3 _local;   // the grip in the grid's own axes
    private int _mode, _modeFrames, _look;   // (mode 0: none, the tip at the centre; 1: on the line to the centre; 2: off it, snapped)
    private bool _snapTold;

    /// <summary>Where the tip holds the grid, in the grid's own axes (when Has).</summary>
    public Vector3 Local => _local;

    /// <summary>Whether the tip holds the grid's face (false: the tip at the grid's centre).</summary>
    public bool Has => _mode != 0;

    /// <summary>Each frame while holding: the grip found for a beam leaving from `from`, on the grid or a grid of its
    /// assembly (group); name: the grid's, for the log.</summary>
    public void Update(Entity grid, List<Entity> group, in WorldTransform wt, Vector3D centre, Vector3D from, string name)
    {
        IPhysics physics = grid.GetSession().TryGet<IPhysics>();
        Vector3D line = centre - from;
        double dist = line.Length();
        if (physics == null || dist < 0.5)
        {
            _mode = 0;
            return;
        }

        _modeFrames++;
        bool settled = _modeFrames >= HoldFrames;
        if (FirstHit(grid, group, physics, from, (Vector3)(line / dist), (float)dist + 0.05f, out Vector3D at, out _))
        {
            if (_mode != 2 || settled)
                Set(1, at, wt);
        }
        else if (_mode == 0 || (_mode == 1 && settled) || (_mode == 2 && ++_look % LookEvery == 0 && !Seen(grid, group, physics, wt, from)))
        {
            if (Nearest(grid, group, physics, wt, centre, out at, out Vector3 normal))
            {
                Facing(grid, group, physics, from, centre, ref at, ref normal);
                if (!_snapTold)
                {
                    _snapTold = true;
                    GravityLog.Say($"grip: '{name}' is open at its centre: the beam snaps to its nearest face, {(at - centre).Length():0.0} m off its centre");
                }

                Set(2, at, wt);
            }
            else if (_mode != 1)
            {
                _mode = 0;   // (nothing found: the tip at its centre)
            }
        }
    }

    private void Set(int mode, Vector3D at, in WorldTransform wt)
    {
        if (mode != _mode)
        {
            _mode = mode;
            _modeFrames = 0;
        }

        _local = (Vector3)Vector3D.Transform(at - wt.Position, Quaternion.Inverse(wt.Orientation));
    }

    /// <summary>The grid's face nearest its centre: the nearest of the rays out from it along the grid's own axes and
    /// diagonals that meet it.</summary>
    private static bool Nearest(Entity grid, List<Entity> group, IPhysics physics, in WorldTransform wt, Vector3D centre, out Vector3D at, out Vector3 normal)
    {
        at = default;
        normal = default;
        float reach = GravityGrids.SizeOf(grid) * 2f + 1f;
        double best = double.MaxValue;
        foreach (Vector3 w in Ways)
        {
            if (!FirstHit(grid, group, physics, centre, Vector3.Transform(w, wt.Orientation), reach, out Vector3D p, out Vector3 n))
                continue;

            double d = (p - centre).LengthSquared();
            if (d < best)
            {
                best = d;
                at = p;
                normal = n;
            }
        }

        return best < double.MaxValue;
    }

    /// <summary>The beam snapped to the face found nearest the centre (at): the point it meets first from where it leaves,
    /// aimed just past that face away from the centre (the face's side towards the beam, by the opening's edge, where it
    /// shows), one near it; else the first it meets on its way to the face itself. So the beam, straight to it, never passes
    /// through the grid. Nothing met: as it was.</summary>
    private static void Facing(Entity grid, List<Entity> group, IPhysics physics, Vector3D from, Vector3D centre, ref Vector3D at, ref Vector3 normal)
    {
        Vector3D outward = at - centre;
        double r = outward.Length();
        if (r > 0.05)
        {
            Vector3D u = outward / r;
            foreach (double s in Past)
            {
                Vector3D d = at + u * s - from;
                double len = d.Length();
                if (len < 0.5)
                    continue;

                if (FirstHit(grid, group, physics, from, (Vector3)(d / len), (float)len + 2f, out Vector3D p, out Vector3 n) && (p - at).Length() < 1.5 + s)
                {
                    at = p;
                    normal = n;
                    return;
                }
            }
        }

        Vector3D way = at - from;
        double l = way.Length();
        if (l > 0.5 && FirstHit(grid, group, physics, from, (Vector3)(way / l), (float)l + 0.3f, out Vector3D q, out Vector3 m))
        {
            at = q;
            normal = m;
        }
    }

    /// <summary>Is the snapped grip's block still there, the first of the grid the beam meets on its way to it?</summary>
    private bool Seen(Entity grid, List<Entity> group, IPhysics physics, in WorldTransform wt, Vector3D from)
    {
        Vector3D kept = wt.Position + (Vector3D)Vector3.Transform(_local, wt.Orientation);
        Vector3D d = kept - from;
        double len = d.Length();
        if (len < 0.5)
            return true;

        return FirstHit(grid, group, physics, from, (Vector3)(d / len), (float)len + 0.3f, out Vector3D p, out _) && (p - kept).Length() < 0.3;
    }

    /// <summary>The nearest point along a ray where it meets the grid (or a grid of its assembly) from outside, anything
    /// else passed through, and the face's way out there.</summary>
    public static bool FirstHit(Entity grid, List<Entity> group, IPhysics physics, Vector3D from, Vector3 way, float length, out Vector3D at, out Vector3 normal)
    {
        at = default;
        normal = default;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        RayCastArgs args = new() { Position = from, Direction = way * length };
        physics.CastRay(hits, in args, default(CollisionPreset));
        double best = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            SweepQueryHit hit = buffer[i];
            if (hit.IsInsideHit())
                continue;

            double d = (hit.Position - from).LengthSquared();
            if (d >= best)
                continue;

            Entity e = Entity.TryGetFromDataEntity(new DEntityContext(grid.Scene, hit.Body));
            Entity top = e?.GetTopLevelParent() ?? e;
            if (top != grid && (group == null || !group.Contains(top)))
                continue;

            best = d;
            at = hit.Position;
            normal = hit.Normal;
        }

        return best < double.MaxValue;
    }

    private static Vector3[] MakeWays()
    {
        Vector3[] ways = new Vector3[26];
        int k = 0;
        for (int x = -1; x <= 1; x++)
        {
            for (int y = -1; y <= 1; y++)
            {
                for (int z = -1; z <= 1; z++)
                {
                    if (x != 0 || y != 0 || z != 0)
                        ways[k++] = Vector3.Normalize(new Vector3(x, y, z));
                }
            }
        }

        return ways;
    }
}
