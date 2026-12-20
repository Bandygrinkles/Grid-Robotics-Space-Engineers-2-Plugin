using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Where a body stands up (switched back on, pasted, warped in) is checked against the grids round it first. Its parts'
/// blocks, as they stand in its design at that place, against every block of every other grid nearby (each block a
/// sphere of half its smallest side: a deck block under its feet is clear, a wall block through an arm is not). In the
/// way: the nearest clear place round it is taken, out to 24 m sideways (each on the ground there) or 9 m up; none
/// found, it stands where it was.
/// </summary>
public static partial class GridNpc
{
    const float StandSearch = 24f, StandStep = 1.5f, StandShrink = 0.15f;

    /// <summary>A place to stand that is clear of other grids: the given one, else the nearest clear one round it.</summary>
    static WorldTransform ClearStand(Session server, WorldTransform at, Design design, List<Entity> own, string name)
    {
        try
        {
            if (design?.Parts == null || design.Parts.Count == 0) return at;
            var rest = Transforms(design.Parts.Select(Rest).ToArray());
            int n = Math.Min(rest.Length, design.Parts.Count);
            var boxes = new (Vector3 c, Vector3 h)[n][];
            var local = new Vector3[n]; var reach = new float[n];
            float body = 0f;
            for (int i = 0; i < n; i++)
            {
                var list = new List<(Vector3, Vector3)>();
                foreach (var (lo, hi) in Boxes(design.Parts[i]))
                {
                    var c = (lo + hi) * 0.5f; var h = (hi - lo) * 0.5f - new Vector3(StandShrink);
                    if (h.X <= 0f || h.Y <= 0f || h.Z <= 0f) continue;
                    list.Add((c, h));
                }
                boxes[i] = list.ToArray();
                if (list.Count == 0) continue;
                var mid = Vector3.Zero; foreach (var (c, _) in list) mid += c; mid /= list.Count;
                float r = 0f; foreach (var (c, h) in list) r = MathF.Max(r, (c - mid).Length() + h.Length());
                local[i] = mid; reach[i] = r;
                var pw = rest[i] * at;
                body = MathF.Max(body, (float)(pw.Position + (Vector3D)Vector3.Transform(mid, pw.Orientation) - at.Position).Length() + r);
            }
            if (body <= 0f) return at;
            // every block of every other grid within reach of any place tried
            var ownSet = new HashSet<Entity>(own.Where(g => g != null));
            var pts = new List<(Vector3D p, float r, Entity grid)>();
            float gather = body + StandSearch + 3f;
            foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>().ToList())
            {
                if (ownSet.Contains(gr) || GkGrids.Contains(gr) || !Live(gr)) continue;
                foreach (var blk in BlocksOf(gr))
                {
                    var bp = blk.Data.GetWorldTransform().Position;
                    if ((bp - at.Position).LengthSquared() > gather * gather) continue;
                    float br = 0.125f;
                    try
                    {
                        var cb = Find<CubeBlockComponent>(blk);
                        if (cb != null) { var s = cb.AABB.Max - cb.AABB.Min + Vector3I.One; br = 0.125f * Math.Min(s.X, Math.Min(s.Y, s.Z)); }
                    }
                    catch { }
                    pts.Add((bp, br, gr));
                }
            }
            if (pts.Count == 0) return at;
            Entity Blocked(WorldTransform t)
            {
                for (int i = 0; i < n; i++)
                {
                    if (boxes[i].Length == 0) continue;
                    var pw = rest[i] * t;
                    var inv = Quaternion.Inverse(pw.Orientation);
                    var pc = pw.Position + (Vector3D)Vector3.Transform(local[i], pw.Orientation);
                    foreach (var (p, r, grid) in pts)
                    {
                        float rr = reach[i] + r;
                        if ((p - pc).LengthSquared() > rr * rr) continue;
                        var q = Vector3.Transform((Vector3)(p - pw.Position), inv);
                        foreach (var (c, h) in boxes[i])
                        {
                            var d = Vector3.Max(Vector3.Abs(q - c) - h, Vector3.Zero);
                            if (d.LengthSquared() <= r * r) return grid;
                        }
                    }
                }
                return null;
            }
            var first = Blocked(at);
            if (first == null) return at;
            var up = Vector3.Transform(Vector3.Up, at.Orientation);
            var fwd = Vector3.Transform(Vector3.Forward, at.Orientation);
            var right = Vector3.Cross(fwd, up);
            if (right.LengthSquared() < 1e-6f) right = Vector3.Right;
            right = Vector3.Normalize(right);
            var dirs = new List<Vector3>();
            for (int k = 0; k < 8; k++) { float ang = k * MathF.PI / 4f; dirs.Add(Vector3.Normalize(fwd * MathF.Cos(ang) + right * MathF.Sin(ang))); }
            int tried = 0;
            for (float d = StandStep; d <= StandSearch + 0.01f; d += StandStep)
            {
                foreach (var dir in dirs)
                {
                    var pos = at.Position + (Vector3D)(dir * d);
                    var ground = GroundUnder(server, pos + (Vector3D)(up * 1.0f), up, own);
                    var cand = new WorldTransform(ground ?? pos, at.Orientation);
                    tried++;
                    if (Blocked(cand) == null) { Found(cand, d, $"{d:0.0} m to its {Side(k: dirs.IndexOf(dir))}"); return cand; }
                }
                if (d <= 9f)
                {
                    var cand = new WorldTransform(at.Position + (Vector3D)(up * d), at.Orientation);
                    tried++;
                    if (Blocked(cand) == null) { Found(cand, d, $"{d:0.0} m up"); return cand; }
                }
            }
            ModLog.Write($"grid npcs: a '{name}' stands up inside '{GridName(first)}' and no clear place was found within {StandSearch:0} m ({tried} tried): it stands where it is");
            return at;

            void Found(WorldTransform cand, float d, string where)
            {
                Notices.Enqueue($"'{Hud.Name(name)}' stands clear of '{Hud.Name(GridName(first), 14)}'");
                ModLog.Write($"grid npcs: a '{name}' would stand up inside '{GridName(first)}' ({pts.Count} block(s) of other grids near): it stands {where} instead, clear of it");
            }
        }
        catch (Exception e)
        {
            if (!_clearStandErr) { _clearStandErr = true; ModLog.Error("grid npc: a clear place to stand", e); }
            return at;
        }
    }
    static bool _clearStandErr;

    static string Side(int k) => k switch { 0 => "front", 1 => "front right", 2 => "right", 3 => "back right", 4 => "back", 5 => "back left", 6 => "left", _ => "front left" };

    static string GridName(Entity g)
    {
        try { return g?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "a grid"; } catch { return "a grid"; }
    }
}
