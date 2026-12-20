// Tank Treads: the tracks' links, laid round their wheels and moved as the tracks move (runs on players' computers).
//
// Every finished track piece carries TreadIds.Links links: the game spawns them under it, on a holder (the content's
// conditional subparts). Each frame:
//  - Wheels: each road wheel's place, by its piece (a wheel knows its piece: DrivingWheelComponent.CornerModule);
//  - Pieces: each piece's lane (the pieces on its grid along the same line: same axis, same up, same place across: at any
//    height, so wheels set higher or lower give the track a slope), its place along and up it, its wheel's, and the lane's
//    travel (one piece's movement along it);
//  - Links: the first link of a lane each frame lays its tracks (v2): the lane's pieces close together along it make one
//    track, whose line is the convex outline of its wheels where they are this frame (their suspension), TurnRadius out
//    from them, so it rests on every wheel's top and runs under the lowest. Each link lies at its place along that line at
//    the lane's travel: the top run moves forward as the bottom run moves back, so the bottom lies still on the ground.
//  - Skirts (v3): each piece's two armoured skirt plates (the holder's children too, drawn in the block's paint) lie along
//    the top of the outline of its track's wheels at rest, raised and tilted with it, over their half piece.
//  - v4: a wheel is found by its client part too (the game's own part, DrivingWheelComponent, isn't always in a player's
//    scene: then every track lay at its wheels' rest height while they were pushed up), and by the piece nearest it if it
//    doesn't know its piece; the top run rests on the wheels' tops (angling up to a raised wheel, over a dip deeper than
//    half a wheel's line) instead of the outline's straight top; pieces within 2 m of each other along and up share a
//    track; a sloped skirt plate ends at its high end (no flap over the bend) and lies behind the level ones.
//  - v6: pieces within 2.75 m of each other wheel to wheel (as the crow flies along and up, not each way apart) share a
//    track, so pieces set apart or stepped still join; the skirt plates follow the wheels as the belt is laid on them (not
//    their rest places), each plate along the chain's own slope where its middle is and lifted over whatever the chain does
//    under its span, so they lie on the belt's top run at any angle.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.Wheels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Treads;

/// <summary>The tracks' links round their wheels, moving as the tracks move (players' computers).</summary>
public static partial class TreadBelt
{
    private const float Step = 0.125f;                    // the grid map's step (m)
    private const float R = TreadIds.TurnRadius;          // the links' line this far out from a wheel's middle
    private const float Join = 2.75f;                     // pieces this near wheel to wheel (along and up together) share a track
    private const float Dip = 0.5f * R;                   // a wheel deeper than this under its neighbours' line: the top run passes over it

    /// <summary>A lane: a grid, its axis along the tracks (0, 1, 2: x, y, z), its axis up the pieces and that axis's sign,
    /// and the pieces' place across (in steps).</summary>
    private readonly record struct LaneKey(Entity Grid, int Axis, int Up, int UpSign, int Across);

    private sealed class Piece
    {
        public Entity Grid;
        public LaneKey Lane;
        public bool InLane;
        public (int X, int Y, int Z) Cell;
        public int Sign;                      // +1: its +z runs along its lane's +axis
        public float A, H;                    // its middle: along its lane, up it (m, in its grid)
        public float WheelA, WheelH;          // its road wheel's middle, the same way
        public Vector3D Last;
        public bool HasLast;
        public long SeenAt;
        public Belt Belt;                     // its track's line (laid each frame by its lane's first link)
        public int First;                     // its first link's number along it
        public SkirtPose Skirt;               // its skirt's plates (laid with its track)
    }

    /// <summary>A piece's skirt plates as laid (its back half's first): each one's middle along its lane, its top edge's
    /// height there, its slope (up per along), its step across (out: -).</summary>
    private sealed class SkirtPose
    {
        public readonly float[] A = new float[2], Top = new float[2], Slope = new float[2], Shift = new float[2];
    }

    private sealed class Lane
    {
        public readonly object Gate = new();
        public readonly ConcurrentDictionary<Entity, Piece> Pieces = new();
        public double Travel;
        public Piece Leader;
        public long LeaderAt;
        public long SeenAt;
        public volatile bool Dirty = true;
    }

    /// <summary>A track's line: closed, clockwise in its lane's (along, up) plane (the top run toward +along), as straights
    /// along its wheels' outline and arcs round its corner wheels; Count links on it, Spacing apart.</summary>
    private sealed class Belt
    {
        public readonly List<float[]> Bits = new();   // straight: {0, a0, h0, a1, h1, length}; arc: {1, a, h, angle0, sweep (clockwise), length}
        public float Length;
        public int Count;
        public float Spacing;
    }

    private static readonly ConcurrentDictionary<Entity, Piece> Pieces = new();
    private static readonly ConcurrentDictionary<LaneKey, Lane> Lanes = new();
    private static readonly ConcurrentDictionary<Entity, (Vector3D At, long When)> Wheels = new();   // a road wheel's middle, by piece
    private static readonly ConcurrentDictionary<Entity, (Entity Piece, int K)> LinkOf = new();
    private static readonly ConcurrentDictionary<Entity, (Entity Piece, int K)> SkirtOf = new();
    private static long _cleanedAt;
    private static int _laid;
    private static int _skirted;
    private static int _wheels;
    private static int _wheelsLogged;

    [After(typeof(TransformsFinalized))]
    private class FindWheels : JobGroup
    {
    }

    [After(typeof(FindWheels))]
    private class LayPieces : JobGroup
    {
    }

    [After(typeof(LayPieces))]
    private class MoveLinks : JobGroup
    {
    }

    /// <summary>Each road wheel of a track piece: where it is, by its piece (the game's own wheel part, where it is in the scene).</summary>
    [FindWheels]
    [MustHave(typeof(DrivingWheelComponent))]
    private static void Wheel(Entity entity)
    {
        SeeWheel(entity, entity.TryGet<DrivingWheelComponent>()?.CornerModule);
    }

    /// <summary>Each road wheel of a track piece in a player's scene (its effects part, always there): where it is.</summary>
    [FindWheels]
    [MustHave(typeof(DrivingWheelEffectsComponent))]
    private static void WheelSeen(Entity entity)
    {
        if (entity.TryGet<DrivingWheelComponent>() != null)
            return;   // (seen by Wheel)

        SeeWheel(entity, null);
    }

    // the road wheel's middle in its own frame (its entity's place isn't its middle: in game a wheel read so lay 0.28 m low
    // and 0.125 m along, and the track hung under the wheels): learnt from where it touches the ground (the game's contact,
    // in the wheel's frame, and its radius), the same for every wheel of the model
    private static Vector3 _centre;
    private static int _centreSeen;

    private static Vector3 WheelCentre(Entity wheel)
    {
        if (wheel.Data.TryGet(out ReferenceWheelContact c) && c.WheelRadius > 0.1f)
        {
            Vector3 a = c.ContactPosition + c.ContactNormal * c.WheelRadius;
            Vector3 b = c.ContactPosition - c.ContactNormal * c.WheelRadius;
            Vector3 local = a.LengthSquared() < b.LengthSquared() ? a : b;   // (whichever way its normal faces)
            if (local.LengthSquared() < 0.6f * 0.6f)
            {
                _centre = local;
                if (Interlocked.Increment(ref _centreSeen) == 1)
                    TreadShared.Say($"belt: a road wheel's middle is ({local.X:0.000}, {local.Y:0.000}, {local.Z:0.000}) from its entity's place (its ground contact, radius {c.WheelRadius:0.000})");
            }
        }

        return _centre;
    }

    /// <summary>A road wheel's middle, by its piece (the one it names, else the piece nearest it, on its own grid's lane).</summary>
    private static void SeeWheel(Entity entity, Entity piece)
    {
        try
        {
            if (entity.GetComposition()?.Guid != TreadIds.WheelClient)
                return;

            WorldTransform wt = entity.Data.GetWorldTransform();
            Vector3D at = wt.Position + (Vector3D)Vector3.Transform(WheelCentre(entity), wt.Orientation);
            bool near = false;
            if (piece == null)
            {
                double best = 1.2 * 1.2;
                foreach (var kv in Pieces)
                {
                    if (!kv.Value.HasLast)
                        continue;

                    Vector3D d = kv.Value.Last - at;
                    double d2 = d.X * d.X + d.Y * d.Y + d.Z * d.Z;
                    if (d2 < best)
                    {
                        best = d2;
                        piece = kv.Key;
                    }
                }

                near = piece != null;
            }

            if (piece == null)
            {
                TreadShared.Once("wheel-unlinked", "belt: a road wheel with no piece near it (its track stays at the wheel's rest height)");
                return;
            }

            Wheels[piece] = (at, TreadShared.Now);
            if (Interlocked.Increment(ref _wheels) == 1)
                TreadShared.Say(near ? "belt: road wheels found by the piece nearest each (their tracks lie on them where their suspension has them)"
                                     : "belt: road wheels found by their pieces (their tracks lie on them where their suspension has them)");
        }
        catch (Exception e)
        {
            TreadShared.Failed("TreadBelt.Wheel", e);
        }
    }

    /// <summary>Each track piece: its lane, its place and its wheel's along and up it, the lane's travel.</summary>
    [LayPieces]
    [MustHave(typeof(ConditionalSubPartsComponent))]
    private static void Lay(Entity entity)
    {
        try
        {
            if (entity.GetComposition()?.Guid != TreadIds.PieceClient)
                return;

            TreadShared.ClientSession ??= entity.GetSession();
            Entity grid = entity.TryGet<CubeBlockComponent>()?.Grid?.Entity;
            if (grid == null)
                return;

            long now = TreadShared.Now;
            Piece p = Pieces.GetOrAdd(entity, _ => new Piece());
            WorldTransform bt = entity.Data.GetWorldTransform();
            WorldTransform gt = grid.Data.GetWorldTransform();
            Quaternion toGrid = Quaternion.Conjugate(gt.Orientation);
            Vector3 local = InGrid(bt.Position - gt.Position, toGrid);
            Vector3 along = Vector3.Transform(Vector3.Transform(new Vector3(0, 0, 1), bt.Orientation), toGrid);
            Vector3 upward = Vector3.Transform(Vector3.Transform(new Vector3(0, 1, 0), bt.Orientation), toGrid);

            // its lane: the axis its track runs along, the axis up it (and which way), its place across
            int axis = Dominant(along, out int sign);
            int up = Dominant(upward, out int upSign);
            int acrossAxis = 3 - axis - up;
            if (acrossAxis < 0 || acrossAxis > 2 || up == axis)
                return;

            LaneKey key = new(grid, axis, up, upSign, (int)MathF.Round(Part(local, acrossAxis) / Step));
            if (p.InLane && !p.Lane.Equals(key) && Lanes.TryGetValue(p.Lane, out Lane old))
            {
                old.Pieces.TryRemove(entity, out _);
                old.Dirty = true;
            }

            Lane lane = Lanes.GetOrAdd(key, _ => new Lane());
            lane.Pieces[entity] = p;
            lane.SeenAt = now;
            p.Grid = grid;
            p.Lane = key;
            p.InLane = true;
            p.Sign = sign;
            p.SeenAt = now;
            p.Cell = ((int)MathF.Round(local.X / Step), (int)MathF.Round(local.Y / Step), (int)MathF.Round(local.Z / Step));
            p.A = Part(local, axis);
            p.H = Part(local, up) * upSign;

            // the lane's travel: one piece's movement along the lane's +axis, each frame
            Vector3 laneAxis = Vector3.Transform(axis == 0 ? new Vector3(1, 0, 0) : axis == 1 ? new Vector3(0, 1, 0) : new Vector3(0, 0, 1), gt.Orientation);
            if (p.HasLast)
            {
                lock (lane.Gate)
                {
                    if (lane.Leader == p || lane.Leader == null || now - lane.LeaderAt > 250)
                    {
                        lane.Leader = p;
                        lane.LeaderAt = now;
                        Vector3D moved = bt.Position - p.Last;
                        double d = moved.X * laneAxis.X + moved.Y * laneAxis.Y + moved.Z * laneAxis.Z;
                        if (Math.Abs(d) < 2.0)   // (not a jump: a grid pasted, a world loaded)
                            lane.Travel += d;
                    }
                }
            }

            p.Last = bt.Position;
            p.HasLast = true;

            // its wheel along and up the lane (where its suspension has it); unknown or out of reach: at rest
            p.WheelA = p.A;
            p.WheelH = p.H + TreadIds.WheelMid;
            if (Wheels.TryGetValue(entity, out (Vector3D At, long When) w) && now - w.When < 500)
            {
                Vector3 wl = InGrid(w.At - gt.Position, toGrid);
                float wa = Part(wl, axis), wh = Part(wl, up) * upSign;
                bool fits = MathF.Abs(wa - p.A) < 0.6f && wh - p.H > TreadIds.WheelMid - 0.5f && wh - p.H < TreadIds.WheelMid + 0.45f;
                if (fits)
                {
                    p.WheelA = wa;
                    p.WheelH = wh;
                }

                if (Interlocked.Increment(ref _wheelsLogged) == 1)
                    TreadShared.Say($"belt: a road wheel's middle {wh - p.H:0.000} m up and {wa - p.A:0.000} m along from its piece (at rest {TreadIds.WheelMid:0.000}; {(fits ? "its track lies on it" : "out of reach: its track at rest")})");
            }

            lane.Dirty = true;
            if (Interlocked.Increment(ref _laid) == 1)
                TreadShared.Say("belt: the first track piece laid in its lane (its track: the outline of its lane's wheels)");

            if (now - Interlocked.Read(ref _cleanedAt) > 5000)
            {
                Interlocked.Exchange(ref _cleanedAt, now);
                Clean(now);
            }
        }
        catch (Exception e)
        {
            TreadShared.Failed("TreadBelt.Lay", e);
        }
    }

    /// <summary>Each link of a track piece: at its place along its track's line, at its lane's travel.</summary>
    [MoveLinks]
    [MustHave(typeof(ChildTransformComponent))]
    [MustHave(typeof(ModelRenderComponent))]
    private static void Link(Entity entity, Writable<RelativeTransform> transform)
    {
        try
        {
            if (entity.GetComposition()?.Guid != TreadIds.Link)
                return;

            if (!LinkOf.TryGetValue(entity, out (Entity Piece, int K) info))
            {
                Entity piece = entity.TryGet<HierarchyComponent>()?.Parent?.TryGet<HierarchyComponent>()?.Parent;
                int k = IndexOf(transform.Value);
                if (piece == null || k < 0)
                {
                    TreadShared.Once("link-unknown", "belt: a link not where any of a piece's links start, or without a piece (left as it is)");
                    return;
                }

                info = (piece, k);
                LinkOf[entity] = info;
            }

            if (!Pieces.TryGetValue(info.Piece, out Piece p) || !p.InLane || !Lanes.TryGetValue(p.Lane, out Lane lane))
                return;

            Refresh(lane);
            Belt belt = p.Belt;
            if (belt == null || belt.Count == 0)
                return;

            int g = p.First + info.K;
            bool spare = g >= belt.Count;
            double s = (g % belt.Count) * (double)belt.Spacing + lane.Travel;
            s %= belt.Length;
            if (s < 0)
                s += belt.Length;
            At(belt, (float)s, out float a, out float h, out float ta, out float th);

            // into the piece's block space (x across, y up, z along its track; its links' holder at its middle)
            RelativeTransform rt = transform.Value;
            rt.Position = new Vector3(0f, h - p.H, p.Sign * (a - p.A));
            rt.Orientation = Turned(MathF.Atan2(p.Sign * th, -ta), spare);   // (turned so its inside, (y, z) = (-ta, sign th), faces the wheels)
            transform.Value = rt;
        }
        catch (Exception e)
        {
            TreadShared.Failed("TreadBelt.Link", e);
        }
    }

    /// <summary>Each skirt plate of a track piece (v3): along the top of its track, over its half of the piece.</summary>
    [MoveLinks]
    [MustHave(typeof(ChildTransformComponent))]
    [MustHave(typeof(BlockSubpartRenderComponent))]
    private static void SkirtPlate(Entity entity, Writable<RelativeTransform> transform)
    {
        try
        {
            if (entity.GetComposition()?.Guid != TreadIds.Skirt)
                return;

            if (!SkirtOf.TryGetValue(entity, out (Entity Piece, int K) info))
            {
                Entity piece = entity.TryGet<HierarchyComponent>()?.Parent?.TryGet<HierarchyComponent>()?.Parent;
                if (piece == null)
                {
                    TreadShared.Once("skirt-unknown", "belt: a skirt plate without a piece (left as it is)");
                    return;
                }

                info = (piece, transform.Value.Position.Z < 0f ? 0 : 1);   // (its back half's: it stays on its piece's z < 0)
                SkirtOf[entity] = info;
            }

            if (!Pieces.TryGetValue(info.Piece, out Piece p) || !p.InLane || !Lanes.TryGetValue(p.Lane, out Lane lane))
                return;

            Refresh(lane);
            SkirtPose pose = p.Skirt;
            if (pose == null)
                return;

            // into the piece's block space, turned about x to its slope (its top edge's middle its origin)
            int k = info.K;
            float angle = -MathF.Atan(p.Sign * pose.Slope[k]);
            RelativeTransform rt = transform.Value;
            rt.Position = new Vector3(pose.Shift[k], pose.Top[k] - p.H, p.Sign * (pose.A[k] - p.A));
            rt.Orientation = new Quaternion(MathF.Sin(angle / 2), 0f, 0f, MathF.Cos(angle / 2));
            transform.Value = rt;
            if (Interlocked.Increment(ref _skirted) == 1)
                TreadShared.Say("belt: the first skirt plate laid along its track's top");
        }
        catch (Exception e)
        {
            TreadShared.Failed("TreadBelt.SkirtPlate", e);
        }
    }

    /// <summary>Lays a lane's tracks once a frame (the first of its links or skirt plates to come).</summary>
    private static void Refresh(Lane lane)
    {
        if (!lane.Dirty)
            return;

        lock (lane.Gate)
        {
            if (lane.Dirty)
            {
                LayLane(lane);
                lane.Dirty = false;
            }
        }
    }

    /// <summary>A lane's tracks: its pieces close together along it, each track's line round its wheels, and where each
    /// piece's links start on it.</summary>
    private static void LayLane(Lane lane)
    {
        long now = TreadShared.Now;
        List<Piece> all = new();
        foreach (var kv in lane.Pieces)
        {
            if (now - kv.Value.SeenAt < 500)
                all.Add(kv.Value);
        }

        // tracks: pieces whose wheels are within Join of each other along and up (and so on, one to the next)
        int n = all.Count;
        int[] root = new int[n];
        for (int i = 0; i < n; i++)
            root[i] = i;

        int Find(int i)
        {
            while (root[i] != i)
                i = root[i] = root[root[i]];
            return i;
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                float da = all[i].WheelA - all[j].WheelA, dh = all[i].WheelH - all[j].WheelH;
                if (da * da + dh * dh <= Join * Join)
                    root[Find(i)] = Find(j);
            }
        }

        Dictionary<int, List<Piece>> tracks = new();
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            if (!tracks.TryGetValue(r, out List<Piece> list))
                tracks[r] = list = new List<Piece>();
            list.Add(all[i]);
        }

        foreach (List<Piece> live in tracks.Values)
        {
            live.Sort((x, y) => x.A != y.A ? x.A.CompareTo(y.A) : x.H.CompareTo(y.H));
            List<(float A, float H)> wheels = new();
            foreach (Piece q in live)
                wheels.Add((q.WheelA, q.WheelH));

            Belt belt = Outline(wheels);
            int links = live.Count * TreadIds.Links;
            belt.Count = Math.Clamp((int)MathF.Round(belt.Length / TreadIds.Pitch), 1, links);
            belt.Spacing = belt.Length / belt.Count;
            for (int j = 0; j < live.Count; j++)
            {
                live[j].Belt = belt;
                live[j].First = j * TreadIds.Links;
            }

            LaySkirt(live, 0, live.Count);
        }
    }

    /// <summary>A track's skirt (live[from..to)): each piece's two plates along the top of the outline of its wheels at rest
    /// (where the belt lies with them fully in, and more), tilted where it rises; at the track's ends a plate ends where its
    /// block does. (The same steps as tools/treads/forge_treads.py skirt_plates.)</summary>
    private static void LaySkirt(List<Piece> live, int from, int to)
    {
        List<(float A, float H)> chain = UpperChain(live, from, to);
        float lo = float.MaxValue, hi = float.MinValue;
        for (int j = from; j < to; j++)
        {
            lo = MathF.Min(lo, live[j].A);
            hi = MathF.Max(hi, live[j].A);
        }

        float half = TreadIds.Length / 2;
        lo -= half;
        hi += half;
        for (int j = from; j < to; j++)
        {
            Piece p = live[j];
            SkirtPose pose = new();
            for (int k = 0; k < 2; k++)
            {
                float e0 = p.A + p.Sign * (k == 0 ? -half : 0f), e1 = p.A + p.Sign * (k == 0 ? 0f : half);
                float a0 = MathF.Min(e0, e1), a1 = MathF.Max(e0, e1), ac = (a0 + a1) / 2;
                if (a0 <= lo + 1e-3f)
                    ac = a0 + TreadIds.SkirtLength / 2;
                else if (a1 >= hi - 1e-3f)
                    ac = a1 - TreadIds.SkirtLength / 2;

                // (v6) along the chain's own slope where the plate's middle is (one segment of it, not the line between its
                // span's ends, which cut across a bend), lifted over whatever the chain does under its span
                float slope = SlopeAt(chain, ac);
                // a sloped plate (longer than its span along) ends at its high end, its extra length down the slope (under
                // the plate before it), so it doesn't stick up over the bend; it lies behind the level plates
                bool sloped = MathF.Abs(slope) > 0.05f;
                if (sloped && a0 > lo + 1e-3f && a1 < hi - 1e-3f)
                {
                    float reach = TreadIds.SkirtLength / MathF.Sqrt(1f + slope * slope) / 2;   // (half its length along)
                    ac = slope > 0 ? a1 - reach : a0 + reach;
                    slope = SlopeAt(chain, ac);
                }

                float hc = HeightAt(chain, ac), lift = 0f;
                float span = TreadIds.SkirtLength / MathF.Sqrt(1f + slope * slope) / 2;
                foreach (var (a, h) in chain)
                {
                    if (a > ac - span && a < ac + span)
                        lift = MathF.Max(lift, h - (hc + slope * (a - ac)));
                }

                lift = MathF.Max(lift, HeightAt(chain, ac - span) - (hc - slope * span));
                lift = MathF.Max(lift, HeightAt(chain, ac + span) - (hc + slope * span));
                pose.A[k] = ac;
                pose.Top[k] = hc + lift + R * MathF.Sqrt(1f + slope * slope) + TreadIds.SkirtAbove;
                pose.Slope[k] = slope;
                pose.Shift[k] = sloped ? TreadIds.SkirtShift * 2 : a1 <= p.A + 1e-4f ? -TreadIds.SkirtShift : TreadIds.SkirtShift;   // (the lower-along half outside; sloped ones in)
            }

            p.Skirt = pose;
        }
    }

    /// <summary>The top of a track's wheels (along, up) as the belt is laid on them this frame (v6: where their suspension
    /// has them, as the belt's own top run), rearmost to frontmost (TopChain).</summary>
    private static List<(float A, float H)> UpperChain(List<Piece> live, int from, int to)
    {
        List<(float A, float H)> pts = new();
        for (int j = from; j < to; j++)
            pts.Add((live[j].WheelA, live[j].WheelH));

        return TopChain(pts);
    }

    /// <summary>The slope (up per along) of a chain (along, up) at an along: its segment's there; level beyond its ends.</summary>
    private static float SlopeAt(List<(float A, float H)> chain, float a)
    {
        for (int i = 1; i < chain.Count; i++)
        {
            if (a <= chain[i].A)
            {
                float da = chain[i].A - chain[i - 1].A;
                return da > 1e-6f && a >= chain[i - 1].A ? (chain[i].H - chain[i - 1].H) / da : 0f;
            }
        }

        return 0f;
    }

    /// <summary>
    /// Where a track's top run lies (wheel middles, rearmost to frontmost): on every wheel's top, the highest at each along,
    /// angling up or down to a wheel set higher or lower; a wheel lower than Dip under the line between its neighbours is
    /// passed over (the track pulled taut across it).
    /// </summary>
    private static List<(float A, float H)> TopChain(List<(float A, float H)> wheels)
    {
        List<(float A, float H)> pts = new(wheels);
        pts.Sort((p, q) => p.A != q.A ? p.A.CompareTo(q.A) : q.H.CompareTo(p.H));
        List<(float A, float H)> chain = new();
        foreach (var p in pts)
        {
            if (chain.Count > 0 && MathF.Abs(chain[^1].A - p.A) < 1e-3f)
                continue;   // (the highest at this along is in)

            chain.Add(p);
        }

        bool removed = true;
        while (removed && chain.Count > 2)
        {
            removed = false;
            for (int i = 1; i < chain.Count - 1; i++)
            {
                var (a0, h0) = chain[i - 1];
                var (a1, h1) = chain[i + 1];
                float line = h0 + (h1 - h0) * (chain[i].A - a0) / (a1 - a0);
                bool straight = MathF.Abs(Cross(chain[i - 1], chain[i], chain[i + 1])) < 1e-5f;
                if (line - chain[i].H > Dip || straight)
                {
                    chain.RemoveAt(i);
                    removed = true;
                    break;
                }
            }
        }

        return chain;
    }

    /// <summary>The height of a chain (along, up) at an along: level beyond its ends.</summary>
    private static float HeightAt(List<(float A, float H)> chain, float a)
    {
        if (a <= chain[0].A)
            return chain[0].H;

        for (int i = 1; i < chain.Count; i++)
        {
            if (a <= chain[i].A)
                return chain[i - 1].H + (chain[i].H - chain[i - 1].H) * (a - chain[i - 1].A) / (chain[i].A - chain[i - 1].A);
        }

        return chain[^1].H;
    }

    /// <summary>The line round a track's wheels (their middles along and up the lane), R out: its top resting on the wheels'
    /// tops (TopChain), its bottom the convex outline under them; round each corner it bends about (an arc round its wheel),
    /// straight across one it bends up at (where a wheel is lower than those beside it).</summary>
    private static Belt Outline(List<(float A, float H)> wheels)
    {
        List<(float A, float H)> loop = Loop(wheels);
        Belt belt = new();
        int m = loop.Count;
        if (m == 1)
        {
            float full = MathF.Tau * R;
            belt.Bits.Add(new[] { 1f, loop[0].A, loop[0].H, MathF.PI / 2, MathF.Tau, full });
            belt.Length = full;
            return belt;
        }

        // the straights' outward sides (clockwise: the left of each)
        var normals = new (float A, float H)[m];
        for (int i = 0; i < m; i++)
        {
            var (a0, h0) = loop[i];
            var (a1, h1) = loop[(i + 1) % m];
            float da = a1 - a0, dh = h1 - h0, len = MathF.Sqrt(da * da + dh * dh);
            normals[i] = len > 1e-6f ? (-dh / len, da / len) : (0f, 1f);
        }

        // each corner (the wheel at loop[i], between straight i-1 and straight i): bent about (an arc), or a mitre point
        var mitre = new (float A, float H)?[m];
        for (int i = 0; i < m; i++)
        {
            var n0 = normals[(i - 1 + m) % m];
            var n1 = normals[i];
            float turn = n0.A * n1.H - n0.H * n1.A;   // (> 0: it turns up and over, the inside of a bend: no wheel to go round)
            float dot = n0.A * n1.A + n0.H * n1.H;
            if (turn > 1e-5f && dot > -0.9f && m > 2)
                mitre[i] = (loop[i].A + R * (n0.A + n1.A) / (1f + dot), loop[i].H + R * (n0.H + n1.H) / (1f + dot));
        }

        float total = 0f;
        for (int i = 0; i < m; i++)
        {
            int j = (i + 1) % m;
            var (a0, h0) = loop[i];
            var (a1, h1) = loop[j];
            var n = normals[i];
            var p0 = mitre[i] ?? (a0 + R * n.A, h0 + R * n.H);
            var p1 = mitre[j] ?? (a1 + R * n.A, h1 + R * n.H);
            float len = MathF.Sqrt((p1.A - p0.A) * (p1.A - p0.A) + (p1.H - p0.H) * (p1.H - p0.H));
            belt.Bits.Add(new[] { 0f, p0.A, p0.H, p1.A, p1.H, len });
            total += len;
            if (mitre[j].HasValue)
                continue;

            // round the next corner wheel, clockwise from this straight's side to the next's
            var nn = normals[j];
            float from = MathF.Atan2(n.H, n.A), to = MathF.Atan2(nn.H, nn.A);
            float sweep = from - to;
            while (sweep < 0f)
                sweep += MathF.Tau;
            while (sweep >= MathF.Tau)
                sweep -= MathF.Tau;
            belt.Bits.Add(new[] { 1f, a1, h1, from, sweep, sweep * R });
            total += sweep * R;
        }

        belt.Length = total;
        return belt;
    }

    /// <summary>A track's corner wheels clockwise from the rearmost along its top: the top resting on the wheels (TopChain),
    /// then back along the convex outline under them.</summary>
    private static List<(float A, float H)> Loop(List<(float A, float H)> wheels)
    {
        List<(float A, float H)> hull = Hull(new List<(float A, float H)>(wheels));
        if (hull.Count < 3)
            return hull;

        List<(float A, float H)> top = TopChain(wheels);
        // the hull's bottom: from its frontmost back to its rearmost (the hull is clockwise from the rearmost along its top)
        float front = top[^1].A, rear = top[0].A;
        int start = -1;
        for (int i = 0; i < hull.Count; i++)
        {
            if (MathF.Abs(hull[i].A - front) < 1e-3f)
                start = i;   // (the last at the front: the lowest there)
        }

        List<(float A, float H)> loop = new(top);
        if (start < 0)
            return hull;

        for (int i = start; i < hull.Count; i++)
        {
            var p = hull[i];
            if (MathF.Abs(p.A - front) < 1e-3f && MathF.Abs(p.H - top[^1].H) < 1e-3f)
                continue;   // (the top's own last)

            loop.Add(p);
        }

        loop.Add(hull[0]);   // (the hull's first: its rearmost, the lowest there)
        if (loop.Count > 1 && MathF.Abs(loop[^1].A - rear) < 1e-3f && MathF.Abs(loop[^1].H - top[0].H) < 1e-3f)
            loop.RemoveAt(loop.Count - 1);   // (the top's own first)
        return loop;
    }

    /// <summary>The convex outline of points (along, up), clockwise from the rearmost along its top; collinear ones left out.</summary>
    private static List<(float A, float H)> Hull(List<(float A, float H)> pts)
    {
        pts.Sort((p, q) => p.A != q.A ? p.A.CompareTo(q.A) : p.H.CompareTo(q.H));
        List<(float A, float H)> unique = new();
        foreach (var p in pts)
        {
            if (unique.Count == 0 || MathF.Abs(unique[^1].A - p.A) > 1e-3f || MathF.Abs(unique[^1].H - p.H) > 1e-3f)
                unique.Add(p);
        }

        if (unique.Count < 3)
            return unique;   // (one wheel; two: rear first, so the top runs along first)

        List<(float A, float H)> lower = new(), upper = new();
        foreach (var p in unique)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 1e-6f)
                lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }

        for (int i = unique.Count - 1; i >= 0; i--)
        {
            var p = unique[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 1e-6f)
                upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }

        // (counter-clockwise: the lower from the rearmost, the upper back; clockwise from the rearmost: the upper first)
        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        List<(float A, float H)> cw = new() { lower[0] };
        for (int i = upper.Count - 1; i >= 0; i--)
            cw.Add(upper[i]);
        for (int i = lower.Count - 1; i >= 1; i--)
            cw.Add(lower[i]);
        if (cw.Count < 2)
            return unique.Count > 0 ? new List<(float A, float H)> { unique[0], unique[^1] } : cw;
        return cw;
    }

    private static float Cross((float A, float H) o, (float A, float H) a, (float A, float H) b) =>
        (a.A - o.A) * (b.H - o.H) - (a.H - o.H) * (b.A - o.A);

    /// <summary>The place (along, up) and the way on (unit) at s along a track's line.</summary>
    private static void At(Belt belt, float s, out float a, out float h, out float ta, out float th)
    {
        float[] bit = belt.Bits[^1];
        float u = bit[5];
        foreach (float[] b in belt.Bits)
        {
            if (s <= b[5])
            {
                bit = b;
                u = s;
                break;
            }

            s -= b[5];
        }

        if (bit[0] == 0f)
        {
            float t = bit[5] > 1e-6f ? u / bit[5] : 0f;
            a = bit[1] + (bit[3] - bit[1]) * t;
            h = bit[2] + (bit[4] - bit[2]) * t;
            float da = bit[3] - bit[1], dh = bit[4] - bit[2], len = MathF.Sqrt(da * da + dh * dh);
            ta = len > 1e-6f ? da / len : 1f;
            th = len > 1e-6f ? dh / len : 0f;
            return;
        }

        float angle = bit[3] - u / R;   // (clockwise)
        float sin = MathF.Sin(angle), cos = MathF.Cos(angle);
        a = bit[1] + R * cos;
        h = bit[2] + R * sin;
        ta = sin;
        th = -cos;
    }

    private static Vector3 InGrid(Vector3D offset, Quaternion toGrid) =>
        Vector3.Transform(new Vector3((float)offset.X, (float)offset.Y, (float)offset.Z), toGrid);

    private static float Part(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static int Dominant(Vector3 v, out int sign)
    {
        int axis = MathF.Abs(v.X) >= MathF.Abs(v.Y) && MathF.Abs(v.X) >= MathF.Abs(v.Z) ? 0 : MathF.Abs(v.Y) >= MathF.Abs(v.Z) ? 1 : 2;
        sign = Part(v, axis) >= 0 ? 1 : -1;
        return axis;
    }

    /// <summary>A link's turn: about x by angle; a spare half round on its own normal too.</summary>
    private static Quaternion Turned(float angle, bool spare)
    {
        float s = MathF.Sin(angle / 2), c = MathF.Cos(angle / 2);
        return spare ? new Quaternion(0f, c, s, 0f) : new Quaternion(s, 0f, 0f, c);
    }

    /// <summary>Which of a piece's links this is, by where it starts (TreadIds.Start); -1: none.</summary>
    private static int IndexOf(RelativeTransform rt)
    {
        float[] start = TreadIds.Start;
        for (int k = 0; k * 5 + 4 < start.Length; k++)
        {
            float x = start[k * 5], y = start[k * 5 + 1], z = start[k * 5 + 2];
            float dx = rt.Position.X - x, dy = rt.Position.Y - y, dz = rt.Position.Z - z;
            if (dx * dx + dy * dy + dz * dz > 4e-6f)
                continue;

            Quaternion q = Turned(start[k * 5 + 3], start[k * 5 + 4] > 0.5f);
            Quaternion o = rt.Orientation;
            if (MathF.Abs(q.X * o.X + q.Y * o.Y + q.Z * o.Z + q.W * o.W) > 0.999f)
                return k;
        }

        return -1;
    }

    /// <summary>Forgets pieces, wheels, lanes and links no longer seen.</summary>
    private static void Clean(long now)
    {
        foreach (var kv in Pieces)
        {
            if (now - kv.Value.SeenAt > 3000)
            {
                Pieces.TryRemove(kv.Key, out _);
                if (kv.Value.InLane && Lanes.TryGetValue(kv.Value.Lane, out Lane lane))
                    lane.Pieces.TryRemove(kv.Key, out _);
            }
        }

        foreach (var kv in Wheels)
        {
            if (now - kv.Value.When > 3000)
                Wheels.TryRemove(kv.Key, out _);
        }

        foreach (var kv in Lanes)
        {
            if (now - kv.Value.SeenAt > 10000)
                Lanes.TryRemove(kv.Key, out _);
        }

        foreach (var kv in LinkOf)
        {
            if (kv.Key.Scene == null || !Pieces.ContainsKey(kv.Value.Piece))
                LinkOf.TryRemove(kv.Key, out _);
        }

        foreach (var kv in SkirtOf)
        {
            if (kv.Key.Scene == null || !Pieces.ContainsKey(kv.Value.Piece))
                SkirtOf.TryRemove(kv.Key, out _);
        }
    }
}
