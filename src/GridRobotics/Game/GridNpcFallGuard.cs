using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Physics.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A body never goes through the ground. That one had been powered off, moved 2.7 m where it lay and switched on again:
/// its standing place was reckoned from its lowest block's middle less half a large block, which put its feet (and its
/// puppet NPC) under the terrain, and the NPC fell 1.8 km in the twenty seconds after.
///
/// Two things now. Where a moved, powered-off body stands up is the ground under it, found by a ray from over its
/// highest block down (GroundFrom; MovedSleeperAt). And any body on its feet is watched (FallGuard): one that sinks fast
/// and far below where it last stood, with ground over its head, went through the ground and is set back on it.
/// </summary>
public static partial class GridNpc
{
    static bool _fallErrLogged;

    sealed partial class Body
    {
        public Vector3D? FallSafe; public Vector3D FallLast; public double FallCheckAt = -100; public int FallSaves;
    }

    /// <summary>The first thing straight down from a point (not the given grids), within a length; null: nothing.</summary>
    static Vector3D? GroundFrom(Session server, Vector3D from, Vector3 up, float length, IEnumerable<Entity> ignore)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return null;
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            if (ignore != null) foreach (var g in ignore) if (Live(g)) ignored.Add(g.DEntity);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = from, Direction = -up * MathF.Max(1f, length), IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            return hits.Count > 0 ? hits[0].Position : (Vector3D?)null;
        }
        catch { return null; }
    }

    /// <summary>The first terrain (no grid, character or loose item) straight down from a point, within a length; null: none.</summary>
    static Vector3D? TerrainFrom(Session server, Vector3D from, Vector3 up, float length)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return null;
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit>);
            Keen.VRage.Library.Memory.BufferReference<Keen.VRage.Physics.Queries.SweepQueryHit> hitsRef = hits;
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = from, Direction = -up * MathF.Max(1f, length) };
            physics.CastRay(hitsRef, in args, default(Keen.VRage.Physics.CollisionPreset));
            Vector3D? best = null; double bestD = double.MaxValue;
            for (int i = 0; i < hits.Count; i++)
            {
                var h = hits[i];
                double d = (h.Position - from).LengthSquared();
                if (d >= bestD) continue;
                Entity e = null;
                try { e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, h.Body)); } catch { }
                var top = e?.GetTopLevelParent() ?? e;
                if (top != null && (top.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>() != null
                    || top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>() != null
                    || top.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null)) continue;
                best = h.Position; bestD = d;
            }
            return best;
        }
        catch { return null; }
    }

    /// <summary>
    /// Each half second for a body on its feet. Where it stands or walks is kept as its safe place. Sinking 3 m/s or more,
    /// once it is well below that place (12 m, or one and a half times its height) the column over it is looked at from
    /// the safe place's height: ground there, over its head, means it is under the ground, and it is warped back onto it
    /// (a fall off a cliff has open air over it: left alone). True: it was set back (this tick's pose is skipped).
    /// </summary>
    static bool FallGuard(Session server, Body b, WorldTransform at, double now)
    {
        if (now - b.FallCheckAt < 0.5) return false;
        double dt = now - b.FallCheckAt;
        b.FallCheckAt = now;
        // (on a deck, a loose grid: a ship going down isn't the ground giving way, and its deck over it isn't ground)
        if (b.Flying || b.Riding || b.OnPhysics || !b.Ready || b.Released || b.Grids == null || b.Deck != null) { b.FallSafe = null; return false; }
        var gv = GravityField.At(server, at.Position);
        if (gv.LengthSquared() < 0.25f) { b.FallSafe = null; return false; }   // (no gravity to speak of: nothing falls)
        var up = -Vector3.Normalize(gv);
        if (b.FallSafe is not Vector3D safe || dt > 2.0) { b.FallSafe = at.Position; b.FallLast = at.Position; return false; }
        double sink = Vector3D.Dot(b.FallLast - at.Position, (Vector3D)up) / dt;
        b.FallLast = at.Position;
        if (sink < 3.0) { b.FallSafe = at.Position; return false; }
        double drop = Vector3D.Dot(safe - at.Position, (Vector3D)up);
        if (drop < Math.Max(12.0, b.Design.Height * 1.5)) return false;
        var from = at.Position + (Vector3D)(up * (float)(drop + 8.0));
        // (the terrain only: a grid over it is what it walked or fell off, not ground it went through.)
        var ground = TerrainFrom(server, from, up, (float)(drop + 6.0));
        if (ground == null || Vector3D.Dot(ground.Value - at.Position, (Vector3D)up) < 4.0) return false;
        string why = WarpBody(server, b.Npc, ground.Value, up, out _, portal: false);   // (set back on the ground at once: no portal)
        if (why != null) return false;
        b.FallSafe = ground.Value; b.FallLast = ground.Value; b.FallSaves++;
        ModLog.Write($"grid npcs: a '{b.Design.Name}' had gone through the ground ({drop:0} m under where it stood, sinking {sink:0} m/s, the ground over it): set back on it");
        Hud.Post($"'{b.Design.Name}' fell through the ground: set back on it", Hud.Kind.Info);
        return true;
    }
}
