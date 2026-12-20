using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK's blocks. The game's own 2.5 m light armor shapes. Each block is a static grid of its own in the floor grid's
/// frame, on its lattice (so it lines up with the floor's blocks and with the others), off the simulation as the floor
/// is: the copy meets them as it meets the floor. A block alone in its grid never splits off, and the floor is never one
/// of the blocks a right click can remove. The scene's blocks are kept for the world's session: a new copy (the editor
/// opened again, another mech) gets them back on its floor, in the same places from its middle.
/// </summary>
public static partial class GridNpc
{
    /// <summary>A shape to build with: its prefab, its cells (0.25 m) as built.</summary>
    public sealed class GkShape { public string Name; public Guid Id; public Vector3I Min, Max; }

    /// <summary>A block on the floor: its lowest lattice cell, its shape and turn, the lattice cells it covers.</summary>
    public sealed class GkBlock { public int I, J, K, Shape, Orient; public Vector3I Lo, Hi; }

    /// <summary>The blocks as the editor sees them (immutable once published): the floor's lattice in the stage's space
    /// (cell 0's lowest corner, a cell's size), the floor's cells (J 0, I and K from 0 to 1, the last one left out).</summary>
    public sealed class GkBlocksView
    {
        public int Id, Version, CellN = 10; public GkShape[] Shapes; public GkBlock[] Blocks;
        public Vector3 LatticeMin; public float Cell = 2.5f; public int FloorI0, FloorI1, FloorK0, FloorK1;
    }

    sealed partial class GkCopy
    {
        public Vector3 LatticeMin; public int FloorI0, FloorI1, FloorK0, FloorK1, CellN = 10; public Vector3I FloorBoxMin;
        public readonly Dictionary<GkBlock, Entity> BlockGrids = new();
    }

    /// <summary>The game's 2.5 m light armor shapes (their server prefabs, Armors/&lt;shape&gt;/250/Light).</summary>
    static readonly (string Name, string Id)[] GkShapeIds =
    {
        ("Cube", "2eacbbf2-d8fb-4a78-91dc-7b492517ef97"),
        ("Slope", "f9efcc6c-6c76-4762-bbf0-6013ec969539"),
        ("Corner", "d4f0ddcf-cc82-4584-8def-4097bef9a387"),
        ("Inverted Corner", "dc5f2b7f-b9e3-433e-811b-5f0e18349c03"),
        ("Half", "5c7fa61c-6eac-490b-83b8-87b1c3124856"),
        ("Half Corner", "39bdf4c8-0bf4-4f8f-8ff4-b5941767fe3e"),
        ("Half Slope Inverted", "d92bf137-bc5e-454e-8742-6d4fd963550b"),
        ("Half Slope Corner Inv.", "7337a6ee-26d8-4ba1-9449-016ff3e084b1"),
        ("Half Tall Slope", "b899851f-0586-4303-bcc3-ac69ced57a58"),
        ("Half Long Slope", "5a4b7509-5a9f-4f96-a28f-41e2ff457e52"),
        ("Long Slope Corner Base", "eb291167-c852-4074-9b80-9f2962ec23f6"),
        ("Long Slope Corner Tip", "b8f9a980-a2a2-43c3-b8ef-2b8a164740fa"),
        ("Long Slope Inv. Corner Base", "5507f73d-7a63-4189-844a-f9e99d6e7102"),
        ("Long Slope Inv. Corner Tip", "30b734f8-b5df-497e-9b08-3da9858f5984"),
        ("Round Corner", "43cb3eee-e113-4961-a202-d09d872673c4"),
        ("Round Slope", "6861fbe1-daee-4c9c-818f-c4f7da3ff31b"),
        ("Round Slope Inverted", "7ad21573-bc44-4292-a9c6-f48e66ae2bda"),
        ("Slope Transition", "2c89ac7d-d441-4608-9b5c-7803d9947596"),
        ("Slope Transition Base", "2d05d456-856c-42ac-b1a7-a700516e9970"),
        ("Slope Transition Base M.", "3e35be30-8600-4279-903a-d41c7eceb23f"),
        ("Slope Transition M.", "f5264d83-66c6-4c42-b3f3-ef362d031d92"),
        ("Slope Transition Tip", "d1267746-227e-4c6a-9444-25f0c54e935b"),
        ("Slope Transition Tip M.", "2923d0bb-7dbb-49fe-9698-ca2645dfb3d8"),
        ("Wide Half Corner Base", "581656a1-3a5d-4ea2-b037-937c101f8dee"),
        ("Wide Half Corner Tip", "49c0abe8-bd20-4e1c-9ce6-74aa494433a8"),
        ("Wide Half Slope", "7aa9500f-f6b9-43c9-b6ea-8a7d8221b821"),
    };
    static GkShape[] _gkShapes;
    static readonly List<GkBlock> GkBlockList = new();   // the scene's blocks (simulation thread; this world's session)
    static readonly List<GkBlock> GkBlocksAside = new(); // ... ones with no room on the floor now (a smaller one): tried on the next
    static int _gkBlocksVersion;
    const int GkMaxBlocks = 300;

    /// <summary>The shapes there are (looked up once): each one the game has, with its cells.</summary>
    static GkShape[] GkShapesNow()
    {
        if (_gkShapes != null) return _gkShapes;
        var defs = Singleton<DefinitionManager>.Instance;
        var list = new List<GkShape>(); var missing = new List<string>();
        foreach (var (name, id) in GkShapeIds)
        {
            try
            {
                var g = new Guid(id);
                if (!defs.TryGetDefinition<PrefabDefinition>(g, out var prefab)) { missing.Add(name); continue; }
                var box = prefab.Get().Definition<CubeBlockComponent, CubeBlockDefinition>().BoundingBox;
                var min = box.Min; var max = box.Max;
                if (max.X - min.X < 1 || max.Y - min.Y < 1 || max.Z - min.Z < 1) { min = new Vector3I(0, 0, 0); max = new Vector3I(9, 9, 9); }   // (no cells read: a 2.5 m cube's)
                list.Add(new GkShape { Name = name, Id = g, Min = min, Max = max });
            }
            catch { missing.Add(name); }
        }
        _gkShapes = list.ToArray();
        ModLog.Write($"rig editor (GK): {list.Count} light armor shape(s) to build with on its floor{(missing.Count > 0 ? $" ({missing.Count} not found: {string.Join(", ", missing)})" : "")}");
        return _gkShapes;
    }

    /// <summary>A block's turn (0..23): four ways about its up (Turn), its up one of six ways (Tip).</summary>
    internal static Quaternion GkOrient(int orient)
    {
        int yaw = ((orient % 4) + 4) % 4, tip = ((orient / 4) % 6 + 6) % 6;
        var t = tip switch
        {
            1 => Quaternion.CreateFromAxisAngle(Vector3.Right, MathF.PI / 2),
            2 => Quaternion.CreateFromAxisAngle(Vector3.Right, MathF.PI),
            3 => Quaternion.CreateFromAxisAngle(Vector3.Right, -MathF.PI / 2),
            4 => Quaternion.CreateFromAxisAngle(new Vector3(0, 0, 1), MathF.PI / 2),
            5 => Quaternion.CreateFromAxisAngle(new Vector3(0, 0, 1), -MathF.PI / 2),
            _ => Quaternion.Identity,
        };
        return Quaternion.Normalize(t * Quaternion.CreateFromAxisAngle(Vector3.Up, yaw * MathF.PI / 2));
    }

    /// <summary>A shape's cells turned so, as the game reckons a block's bounds (its corners turned, rounded).</summary>
    internal static (Vector3I Lo, Vector3I Hi) GkRotBox(GkShape s, int orient)
    {
        var q = GkOrient(orient);
        var a = Vector3.Transform(new Vector3(s.Min.X, s.Min.Y, s.Min.Z), q);
        var b = Vector3.Transform(new Vector3(s.Max.X, s.Max.Y, s.Max.Z), q);
        static int R(float v) => (int)MathF.Round(v);
        return (new Vector3I(R(MathF.Min(a.X, b.X)), R(MathF.Min(a.Y, b.Y)), R(MathF.Min(a.Z, b.Z))),
                new Vector3I(R(MathF.Max(a.X, b.X)), R(MathF.Max(a.Y, b.Y)), R(MathF.Max(a.Z, b.Z))));
    }

    /// <summary>How many lattice cells a shape covers each way, turned so.</summary>
    internal static Vector3I GkCells(GkShape s, int orient, int cellN)
    {
        var (lo, hi) = GkRotBox(s, orient);
        int n = Math.Max(1, cellN);
        return new Vector3I(Math.Max(1, (hi.X - lo.X) / n + 1), Math.Max(1, (hi.Y - lo.Y) / n + 1), Math.Max(1, (hi.Z - lo.Z) / n + 1));
    }

    /// <summary>The floor's lattice, as GkFloor made it (its blocks' cells from x, z = -half to k - half, row 0).</summary>
    static void GkLattice(GkCopy c, Vector3I boxMin, int cellN, float cx, float top, float cz, int half, int k)
    {
        c.FloorBoxMin = boxMin; c.CellN = cellN;
        c.LatticeMin = new Vector3(0.25f * boxMin.X - 0.125f - cx, 0.25f * boxMin.Y - 0.125f - top, 0.25f * boxMin.Z - 0.125f - cz);   // (top: the floor's, less its height in the editor's space)
        c.FloorI0 = -half; c.FloorI1 = k - half; c.FloorK0 = -half; c.FloorK1 = k - half;
    }

    static void GkBlocksTell(GkCopy c) =>
        RigLink.GkBlocks = new GkBlocksView
        {
            Id = c.Id, Version = ++_gkBlocksVersion, CellN = c.CellN, Shapes = _gkShapes ?? Array.Empty<GkShape>(), Blocks = GkBlockList.ToArray(),
            LatticeMin = c.LatticeMin, Cell = 0.25f * c.CellN, FloorI0 = c.FloorI0, FloorI1 = c.FloorI1, FloorK0 = c.FloorK0, FloorK1 = c.FloorK1,
        };

    static bool GkOverlaps(GkBlock a, Vector3I lo, Vector3I hi) =>
        a.Lo.X <= hi.X && a.Hi.X >= lo.X && a.Lo.Y <= hi.Y && a.Hi.Y >= lo.Y && a.Lo.Z <= hi.Z && a.Hi.Z >= lo.Z;

    /// <summary>Is there room for a block (not in the floor, not in another block)?</summary>
    static bool GkRoomFor(GkCopy c, GkBlock b, out string why)
    {
        why = null;
        if (b.Lo.Y <= 0 && b.Hi.Y >= 0 && b.Lo.X < c.FloorI1 && b.Hi.X >= c.FloorI0 && b.Lo.Z < c.FloorK1 && b.Hi.Z >= c.FloorK0) { why = "it would be in the floor"; return false; }
        foreach (var o in GkBlockList) if (GkOverlaps(o, b.Lo, b.Hi)) { why = "another block is there"; return false; }
        if (Math.Abs(b.Lo.X) > 200 || Math.Abs(b.Lo.Y) > 200 || Math.Abs(b.Lo.Z) > 200) { why = "too far out"; return false; }
        return true;
    }

    /// <summary>A block's own static grid, in the floor grid's frame, off the simulation as the floor is.</summary>
    static Entity GkBuildBlock(Session server, GkCopy c, GkBlock b)
    {
        var shapes = GkShapesNow();
        if (b.Shape < 0 || b.Shape >= shapes.Length) return null;
        var s = shapes[b.Shape];
        if (!Singleton<DefinitionManager>.Instance.TryGetDefinition<PrefabDefinition>(s.Id, out var prefab)) return null;
        var (lo, _) = GkRotBox(s, b.Orient);
        // (its bounds start at its cell's, as a floor block's do: the game puts a block's corners at its place, turned)
        var pos = new Vector3I(b.I * c.CellN + c.FloorBoxMin.X - lo.X, b.J * c.CellN + c.FloorBoxMin.Y - lo.Y, b.K * c.CellN + c.FloorBoxMin.Z - lo.Z);
        var gb = new GridBuilder(server);
        gb.SetMotionType(BodyArgs.Motion.Static);
        gb.SetDampeners(false);
        gb.SetName(new Keen.VRage.Library.Localization.LocalizableText("Rig editor block" + GkSuffix));
        try { var owner = server.TryGet<IPlayerIdentityProvider>()?.GetPlayerIdentityIds().FirstOrDefault() ?? default; gb.SetOwner(owner); } catch { }
        gb.AddBlock(pos, new IntegerOrientation(GkOrient(b.Orient)), prefab);
        gb.SetTransform(c.FloorAt);
        var g = gb.BuildOne();
        if (g == null) return null;
        GkGrids.Add(g);
        g.Data.TryRemove<IsSimulated>();
        Pin(server, new[] { g });
        GkFloorLayer(server, g);   // (as the floor: the copy's docked parts meet it too)
        GkSafe(g);
        try { var cg = g.TryGet<CubeGridComponent>(); if (cg != null && cg.GridIsTurnedOn) cg.SetGridPower(false); } catch { }
        return g;
    }

    /// <summary>A block's grid taken away: out of the stage at once, removed a moment later (as a wreck's grids are).</summary>
    static void GkDropBlockGrid(Entity g, GkCopy c)
    {
        if (!Live(g)) return;
        try
        {
            var away = (Vector3D)(Vector3.Transform(Vector3.Down, c.Stage.Orientation) * 3000f);
            var wt = g.Data.GetWorldTransform();
            var moved = new WorldTransform(wt.Position + away, wt.Orientation);
            g.Data.SetWorldTransform(in moved);
        }
        catch { }
        DyingAdd(g, _frame + 6);
    }

    /// <summary>The copy's floor is made: the scene's blocks put back on it (any with no room on this floor left out).</summary>
    static void GkBlocksOnFloor(Session server, GkCopy c)
    {
        GkShapesNow();
        int made = 0, dropped = 0;
        var all = GkBlockList.Concat(GkBlocksAside).ToList();
        GkBlockList.Clear(); GkBlocksAside.Clear();
        foreach (var b in all)
        {
            if (!GkRoomFor(c, b, out _)) { GkBlocksAside.Add(b); dropped++; continue; }
            var g = GkBuildBlock(server, c, b);
            if (g == null) { GkBlocksAside.Add(b); dropped++; continue; }
            GkBlockList.Add(b); c.BlockGrids[b] = g; made++;
        }
        GkBlocksTell(c);
        if (made + dropped > 0) ModLog.Write($"rig editor (GK): the scene's {made} block(s) put back on its floor{(dropped > 0 ? $" ({dropped} with no room on this one kept aside for the next)" : "")}");
    }

    /// <summary>Server: a block of a shape put on the floor, its lowest cell at i, j, k, turned so (if there is room).</summary>
    internal static void GkBlockAdd(int id, int i, int j, int k, int shape, int orient)
    {
        var c = _gkc; var server = World.Server;
        if (c == null || c.Id != id || c.Floor == null || server == null) return;
        if (c.FloorOff) { GkTell(c, "The floor is off: turn it on to build on it."); return; }   // (its blocks would stand on nothing)
        var shapes = GkShapesNow();
        if (shape < 0 || shape >= shapes.Length) return;
        if (GkBlockList.Count >= GkMaxBlocks) { Hud.Post($"GK: {GkMaxBlocks} blocks at most", Hud.Kind.Warning); return; }
        var n = GkCells(shapes[shape], orient, c.CellN);
        var b = new GkBlock { I = i, J = j, K = k, Shape = shape, Orient = orient, Lo = new Vector3I(i, j, k), Hi = new Vector3I(i + n.X - 1, j + n.Y - 1, k + n.Z - 1) };
        if (!GkRoomFor(c, b, out string why)) { ModLog.Write($"rig editor (GK): a {shapes[shape].Name} not put at {i}, {j}, {k}: {why}"); return; }
        var g = GkBuildBlock(server, c, b);
        if (g == null) { ModLog.Write($"rig editor (GK): a {shapes[shape].Name} couldn't be built"); return; }
        GkBlockList.Add(b); c.BlockGrids[b] = g;
        GkBlocksTell(c);
        if (!_gkBlockLogged) { _gkBlockLogged = true; ModLog.Write($"rig editor (GK): blocks built on its floor (each a static grid of its own on the floor's lattice; the first a {shapes[shape].Name}, {n.X}x{n.Y}x{n.Z} cell(s))"); }
    }
    static bool _gkBlockLogged;

    /// <summary>Server: the block covering a cell taken away (the floor is never one of them).</summary>
    internal static void GkBlockRemove(int id, int i, int j, int k)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        var b = GkBlockList.FirstOrDefault(x => i >= x.Lo.X && i <= x.Hi.X && j >= x.Lo.Y && j <= x.Hi.Y && k >= x.Lo.Z && k <= x.Hi.Z);
        if (b == null) return;
        GkBlockList.Remove(b);
        if (c.BlockGrids.Remove(b, out var g)) GkDropBlockGrid(g, c);
        GkBlocksTell(c);
    }

    /// <summary>Server: every block taken away (the floor stays).</summary>
    internal static void GkBlocksClear(int id)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        foreach (var g in c.BlockGrids.Values) GkDropBlockGrid(g, c);
        int n = GkBlockList.Count;
        c.BlockGrids.Clear(); GkBlockList.Clear(); GkBlocksAside.Clear();
        GkBlocksTell(c);
        ModLog.Write($"rig editor (GK): its {n} block(s) taken off the floor");
    }

    /// <summary>The copy goes: its blocks' grids with it (the scene's list kept for the next one).</summary>
    static IEnumerable<Entity> GkBlockGridsOf(GkCopy c) => c.BlockGrids.Values.Where(Live).ToList();
}
