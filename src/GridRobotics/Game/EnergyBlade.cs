using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.Spot;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Fractures;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Energy Blade. Two sizes, each one of the game's Spotlights copied (tools/energyblade): the 5 m one with a 10 m
/// blade, drawing 2000 switched on and powered; the small one with a 2.2 m blade, drawing 500. While one works:
/// - server, at the start of each frame: the blocks of other grids its blade passes through are cut (a line out of its
///   emitter, its Radius round, swept from where it was the frame before) through the game's own damage path
///   (GridDamageReceiverComponent.DealDamage, broken along the blade). Never its own ship (the grids joined to it by rotors,
///   hinges, pistons and connectors) or the rig editor's grids.
/// - client: the blade drawn (EnergyBlade_Fx: one jet of ion-blue energy), lit up over a quarter of a second, ending at
///   the first thing it touches.
/// </summary>
public static class EnergyBlade
{
    /// <summary>One size of the block: its id, its blade, its emitter's mouth, its draw and damage.</summary>
    internal sealed class Kind
    {
        public Guid Block; public string Name;
        public float Length, Radius;    // its blade (m), and how far round its line it cuts
        public Vector3 Mouth;           // its emitter's mouth in block space (make_energy_blade.py prints it); the blade runs along the block's forward
        public float FxScale;           // its blade's effect: its width (EmitterScaleMultiplier)
        public float Power;             // its draw (make_energy_blade.py BLADES)
        public string DpsKey, ShareKey; public float Dps, Share;
        public float DamagePerTick => Math.Max(0f, Tuning.F(DpsKey, Dps)) / 60f;
        public float HealthShare => Math.Clamp(Tuning.F(ShareKey, Share), 0f, 1f);
    }
    internal static readonly Kind Large = new()
    {
        Block = new("79ff452e-223b-3d7b-e8a8-e91794209e25"), Name = "Energy Blade (5 m)", Length = 10f, Radius = 0.2f,   // stable_id("energy-blade:Powerable")
        Mouth = new(0.125f, 0.125f, -2.325f), FxScale = 1f, Power = 2000f,
        DpsKey = "energy_blade_dps", Dps = 30000f, ShareKey = "energy_blade_share", Share = 0.12f,
    };
    internal static readonly Kind Small = new()
    {
        Block = new("31b3c3e1-d92d-2206-ffe7-a83496b34306"), Name = "Energy Blade (small)", Length = 2.2f, Radius = 0.1f,   // stable_id("energy-blade-small:Powerable")
        Mouth = new(0.125f, 0.125f, -0.9417f), FxScale = 0.5f, Power = 500f,
        DpsKey = "energy_blade_small_dps", Dps = 9000f, ShareKey = "energy_blade_small_share", Share = 0.05f,
    };
    static readonly Kind[] Kinds = { Large, Small };
    static readonly Guid FxId = new("9034da31-9d89-8d29-c6ef-b3d32755dc5a");             // stable_id("energy-blade:fx:Effect")
    const float Step = 0.125f;          // how finely the blade's line is walked through a grid's cells
    const int MaxSweeps = 8;            // lines between last frame's blade and this one's, at most

    /// <summary>The size of Energy Blade a block is (null: not one).</summary>
    internal static Kind KindOf(Entity e)
    {
        var g = e?.TryGet<CubeBlockComponent>()?.Definition?.Guid;
        if (g == null) return null;
        foreach (var k in Kinds) if (k.Block == g.Value) return k;
        return null;
    }
    internal static bool IsBlade(Entity e) => KindOf(e) != null;
    internal static float LengthOf(Entity e) => (KindOf(e) ?? Large).Length;
    internal static Vector3 MouthOf(Entity e) => (KindOf(e) ?? Large).Mouth;
    internal static float PowerOf(Entity e) => (KindOf(e) ?? Large).Power;

    static int _errors;
    static void Fail(string where, Exception e) { if (_errors++ < 10) ModLog.Error("energy blade: " + where, e); }

    static bool Live(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }

    /// <summary>Where a blade starts and which way it points, in the world.</summary>
    static (Vector3D At, Vector3 Fwd, Vector3 Up) Emitter(Entity block, Kind k)
    {
        var wt = block.Data.GetWorldTransform();
        return (wt.Position + (Vector3D)Vector3.Transform(k.Mouth, wt.Orientation),
                Vector3.Transform(Vector3.Forward, wt.Orientation), Vector3.Transform(Vector3.Up, wt.Orientation));
    }

    // ---------------------------------------------------------------- server: cutting
    sealed class Cutter { public Kind Kind; public Vector3D A, B; public bool Had; public HashSet<Entity> Own; public long OwnAt; }
    static readonly Dictionary<Entity, Cutter> Cutters = new();
    static readonly List<Entity> ServerBlades = new();
    static long _scanAt;
    static bool _toldCut, _toldFirst;

    /// <summary>The server's frame, at its start (blocks it cuts may break off and split their grids).</summary>
    public static void ServerUpdate(Session s)
    {
        long ms = Environment.TickCount64;
        if (ms >= _scanAt)
        {
            _scanAt = ms + 1000;
            ServerBlades.Clear();
            try { foreach (var e in s.GetEntitiesOfType<SpotLightComponent>()) if (IsBlade(e)) ServerBlades.Add(e); }
            catch (Exception e) { Fail("finding the blades", e); }
            Darken();
            if (ServerBlades.Count > 0 && !_toldFirst) { _toldFirst = true; ModLog.Write($"energy blade: {ServerBlades.Count} blade(s) in the world; a working one cuts the blocks of other grids its blade passes through ({Large.Length:0} m, small {Small.Length:0.#} m)"); }
        }
        if (ServerBlades.Count == 0) { if (Cutters.Count > 0) Cutters.Clear(); return; }
        var physics = s.TryGet<IPhysics>();
        if (physics == null) return;
        for (int i = ServerBlades.Count - 1; i >= 0; i--)
        {
            var blk = ServerBlades[i];
            try
            {
                if (!Live(blk)) { ServerBlades.RemoveAt(i); Cutters.Remove(blk); continue; }
                if (!Cutters.TryGetValue(blk, out var c)) Cutters[blk] = c = new Cutter { Kind = KindOf(blk) ?? Large };
                var grid = blk.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                if (grid == null || !OrbitalRelay.Working(blk) || GridNpc.IsEditorGrid(grid)) { c.Had = false; continue; }
                var (a, f, _) = Emitter(blk, c.Kind);
                var b = a + (Vector3D)(f * c.Kind.Length);
                if (c.Own == null || ms - c.OwnAt > 5000) { c.Own = ShipOf(grid); c.OwnAt = ms; }
                Cut(s, physics, c, a, b, f);
                c.A = a; c.B = b; c.Had = true;
            }
            catch (Exception e) { Fail("a blade", e); }
        }
    }

    /// <summary>Its light never lights the world: a placed blade's brightness kept at 0 (its definition allows 0.01 at
    /// most).</summary>
    static void Darken()
    {
        int n = 0;
        foreach (var blk in ServerBlades)
        {
            try
            {
                if (OrbitalRelay.Find<Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.LightComponent>(blk) is { } light && light.LightBrightness > 0f)
                { light.LightBrightness = 0f; n++; }
            }
            catch (Exception e) { Fail("its light", e); }
        }
        if (n > 0 && !_toldDark) { _toldDark = true; ModLog.Write($"energy blade: {n} blade(s)' spotlight brightness set to 0 (a blade lights nothing round it)"); }
    }
    static bool _toldDark;

    /// <summary>The grids of the ship a grid is part of (it, and those joined to it by rotors, hinges, pistons and connectors).</summary>
    static HashSet<Entity> ShipOf(Entity grid)
    {
        var top = grid.GetTopLevelParent() ?? grid;
        var set = new HashSet<Entity> { grid, top };
        try { foreach (var g in ShipWarp.Assembly(top)) if (g != null) { set.Add(g); set.Add(g.GetTopLevelParent() ?? g); } }
        catch (Exception e) { Fail("its ship's grids", e); }
        return set;
    }

    static readonly HashSet<Vector3I> Cells = new();
    static readonly HashSet<Entity> Hit = new();

    /// <summary>One frame of a blade: the lines from where it was to where it is, walked through the cells of every other grid
    /// near them; each block they pass through takes a cut.</summary>
    static void Cut(Session s, IPhysics physics, Cutter c, Vector3D a1, Vector3D b1, Vector3 fwd)
    {
        var a0 = c.Had ? c.A : a1; var b0 = c.Had ? c.B : b1;
        double moved = Math.Max((b1 - b0).Length(), (a1 - a0).Length());
        if (moved > 30) { a0 = a1; b0 = b1; moved = 0; }   // (jumped: a warp, a load)
        int sweeps = c.Had ? Math.Clamp((int)Math.Ceiling(moved / 0.25), 1, MaxSweeps) : 1;
        var box = BoundingBoxD.CreateInvalid();
        box.Include(a0); box.Include(b0); box.Include(a1); box.Include(b1);
        var kd = c.Kind;
        box = box.Inflate(kd.Radius + 0.3);
        using Buffer<DEntity> buffer = default;
        BufferReference<DEntity> hits = buffer;
        var args = new AABBQueryArgs(box);
        physics.QueryAABB(hits, in args, CollisionPreset.Default);
        if (buffer.Count == 0) return;
        var swing = (Vector3)((b1 - b0) * 60.0);   // (the tip's speed: the pieces cut off are thrown along it)
        for (int h = 0; h < buffer.Count; h++)
        {
            var e = Entity.TryGetFromDataEntity(new DEntityContext(s.Scene, buffer[h]));
            var grid = e?.TryGet<CubeGridComponent>();
            if (grid == null || c.Own.Contains(e) || c.Own.Contains(e.GetTopLevelParent() ?? e) || GridNpc.IsEditorGrid(e)) continue;
            var receiver = e.TryGet<GridDamageReceiverComponent>();
            if (receiver == null) continue;
            var gwt = e.Data.GetWorldTransform();
            BoundingBox? bounds = e.Data.TryGet<BoundingBoxData>(out var bbd) && bbd.BoundingBox.Size != Vector3.Zero ? bbd.BoundingBox.Inflate(0.5f) : null;
            Cells.Clear(); Hit.Clear();
            for (int k = 1; k <= sweeps; k++)
            {
                double t = (double)k / sweeps;
                Walk(grid, gwt, bounds, a0 + (a1 - a0) * t, b0 + (b1 - b0) * t, kd.Radius);
            }
            if (Hit.Count == 0) continue;
            float perTick = kd.DamagePerTick, share = kd.HealthShare;
            var line = new LineD(in a1, fwd, kd.Length);
            foreach (var blk in Hit)
            {
                var cb = blk.TryGet<CubeBlockComponent>();
                if (cb == null || cb.IsDestroyed) continue;
                float dmg = Math.Max(perTick, cb.Definition.MaxHealth * share);
                var bwt = blk.Data.GetWorldTransform();
                var push = swing.LengthSquared() > 1e-4f ? Vector3.Normalize(swing) * 60f : fwd * 20f;
                receiver.DealDamage(cb, dmg, null, new FracturingParameters
                {
                    LineRelativeToBlock = (Line)WorldTransform.TransformInv(in line, in bwt),
                    FracturingArgs = new IFractureSpawner.FracturingArgs { LinearImpulse = push, AngularImpulse = Vector3.Zero }
                });
            }
            if (!_toldCut) { _toldCut = true; ModLog.Write($"energy blade: a blade ({kd.Name}) cut {Hit.Count} block(s) of '{grid.DisplayName}' (the game's damage path, {perTick:0} a tick or {share:P0} of a block's health, whichever is more)"); }
        }
    }

    /// <summary>The blocks of a grid within the blade's radius of the line a..b (grid space, walked every Step).</summary>
    static void Walk(CubeGridComponent grid, in WorldTransform gwt, BoundingBox? bounds, Vector3D a, Vector3D b, float radius)
    {
        var la = CubeGridCoords.WorldToLocal(a, gwt);
        var lb = CubeGridCoords.WorldToLocal(b, gwt);
        if (bounds is BoundingBox box && !Clip(box, ref la, ref lb)) return;
        var d = lb - la;
        float len = d.Length();
        var dir = len > 1e-4f ? d / len : Vector3.Forward;
        var u = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        var w = Vector3.Cross(dir, u);
        Span<Vector3> across = stackalloc Vector3[] { Vector3.Zero, u * radius, -u * radius, w * radius, -w * radius };
        int n = Math.Max(1, (int)MathF.Ceiling(len / Step));
        for (int i = 0; i <= n; i++)
        {
            var p = la + dir * (len * i / n);
            foreach (var o in across)
            {
                var cell = CubeGridCoords.LocalToGrid(p + o);
                if (!Cells.Add(cell)) continue;
                var blk = grid.GetBlock(cell);
                if (blk != null) Hit.Add(blk);
            }
        }
    }

    /// <summary>The part of the line a..b inside a box (false: none of it).</summary>
    static bool Clip(BoundingBox box, ref Vector3 a, ref Vector3 b)
    {
        float t0 = 0f, t1 = 1f;
        var d = b - a;
        for (int k = 0; k < 3; k++)
        {
            float s = k == 0 ? a.X : k == 1 ? a.Y : a.Z, v = k == 0 ? d.X : k == 1 ? d.Y : d.Z;
            float lo = k == 0 ? box.Min.X : k == 1 ? box.Min.Y : box.Min.Z, hi = k == 0 ? box.Max.X : k == 1 ? box.Max.Y : box.Max.Z;
            if (MathF.Abs(v) < 1e-6f) { if (s < lo || s > hi) return false; continue; }
            float ta = (lo - s) / v, tb = (hi - s) / v;
            if (ta > tb) (ta, tb) = (tb, ta);
            t0 = MathF.Max(t0, ta); t1 = MathF.Min(t1, tb);
            if (t0 > t1) return false;
        }
        var a0 = a;
        a = a0 + d * t0; b = a0 + d * t1;
        return true;
    }

    // ---------------------------------------------------------------- client: the blade drawn One jet of ion-blue energy
    // (EnergyBlade_Fx: one emitter, each particle an axis billboard from the mouth as long as its aspect ratio says),
    // ending at the first thing along it
    sealed class Drawn
    {
        public RootEntity Root; public ParticleEffectEntity Effect; public bool Made; public double Since;
        public float Scale = -1f, Aspect = -1f; public HashSet<Entity> Own; public double OwnAt = -100; public bool Touching;
        public ColorSRGB Tint = new(255, 255, 255, 255);
    }
    static readonly Dictionary<Entity, Drawn> Shown = new();
    static readonly List<Entity> ClientBlades = new();
    static double _clientScanAt;
    static ParticleEffectDefinition _fx;
    static bool _looked, _noFx, _toldFound, _toldDrawn, _toldOff, _toldTouch;
    const float JetFull = 0.88f;   // of the jet's picture: full strength this far, its point after (make_energy_blade.py JET_FULL)
    const float JetBack = 0.06f;   // m (x its width): the jet starts this far inside the lens

    /// <summary>Client frame: each working blade drawn from its emitter, lit up over a quarter of a second, up to what it
    /// touches; gone when its block stops working or is gone.</summary>
    public static void ClientTick(double now)
    {
        var client = World.Client;
        if (client == null || World.Render == null) return;
        if (!_looked)
        {
            _looked = true;
            if (!Singleton<DefinitionManager>.Instance.TryGetDefinition<ParticleEffectDefinition>(FxId, out _fx) || _fx == null)
            {
                _noFx = true;
                ModLog.Write($"energy blade: its blade effect isn't in the game ({FxId}: the SDK content isn't built): blades aren't drawn (they still cut)");
            }
        }
        if (_noFx) return;
        if (now >= _clientScanAt)
        {
            _clientScanAt = now + 1.0;
            ClientBlades.Clear();
            try { foreach (var e in client.GetEntitiesOfType<SpotLightComponent>()) if (IsBlade(e)) ClientBlades.Add(e); }
            catch (Exception e) { Fail("finding the blades to draw", e); }
            foreach (var gone in new List<Entity>(Shown.Keys)) if (!ClientBlades.Contains(gone)) Drop(gone);
            if (ClientBlades.Count > 0 && !_toldFound) { _toldFound = true; ModLog.Write($"energy blade: {ClientBlades.Count} blade(s) to draw on this client; each is drawn while it works"); }
        }
        var physics = client.TryGet<IPhysics>();
        foreach (var blk in ClientBlades)
        {
            try
            {
                var k = KindOf(blk);
                if (k == null || !Live(blk)) { Drop(blk); continue; }
                if (!OrbitalRelay.Working(blk))
                {
                    if (!_toldOff && OrbitalRelay.Find<PowerableBlockComponent>(blk)?.Enabled == true)
                    {
                        _toldOff = true;
                        ModLog.Write($"energy blade: a blade ({k.Name}) is switched on but not drawn: it's {OrbitalRelay.WhyNotWorking(blk) ?? "not working"} (it draws {k.Power:0})");
                    }
                    Drop(blk); continue;
                }
                if (!Shown.TryGetValue(blk, out var d)) Shown[blk] = d = new Drawn { Since = now };
                float lit = (float)Math.Clamp((now - d.Since) / 0.25, 0.0, 1.0);
                float len = MathF.Max(0.05f, k.Length * lit);
                var (a, f, up) = Emitter(blk, k);
                if (now - d.OwnAt > 5.0)
                {
                    d.OwnAt = now;
                    var grid = blk.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                    d.Own = grid != null ? ShipOf(grid) : new HashSet<Entity>();
                }
                float hit = Touch(physics, client, d.Own, a, f, len);
                float back = JetBack * k.FxScale;
                // (to what it touches: its full strength up to it, its point just into it; else its point at the tip)
                float jet = hit < len ? (hit + back) / 0.96f : len + back;
                var place = new WorldTransform(a - (Vector3D)(f * back), Quaternion.CreateFromForwardUp(f, up));
                // (its colour: its block's light colour, from the light menu, at full strength; the jet itself is white)
                var tint = new ColorSRGB(0x4c, 0x8c, 0xff, 255);
                try { if (OrbitalRelay.Find<Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.LightComponent>(blk) is { } lc && GravityBeam.TintOfLight(lc.LightColor) is ColorSRGB t) tint = t; } catch { }
                Place(d, place, k.FxScale, jet / k.FxScale, tint);
                d.Touching = hit < len;
                if (!_toldDrawn) { _toldDrawn = true; ModLog.Write($"energy blade: a blade is drawn ({k.Name}: one jet of ion-blue energy, {k.Length:0.#} m, ending at what it touches)"); }
                if (d.Touching && !_toldTouch) { _toldTouch = true; ModLog.Write($"energy blade: a blade's jet ends where something crosses it ({hit:0.0} m out)"); }
            }
            catch (Exception e) { Fail("drawing a blade", e); Drop(blk); }
        }
    }

    /// <summary>How far along the blade the first thing it meets is (grids, characters, the ground, loose objects; never its
    /// own ship); len: nothing.</summary>
    static float Touch(IPhysics physics, Session client, HashSet<Entity> own, Vector3D a, Vector3 f, float len)
    {
        if (physics == null) return len;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = a, Direction = f * len };
        physics.CastRay(hits, in args, default(CollisionPreset));
        float best = len;
        for (int i = 0; i < buffer.Count; i++)
        {
            var h = buffer[i];
            float dist = (float)Vector3D.Dot(h.Position - a, (Vector3D)f);
            if (dist < 0f || dist >= best) continue;
            var e = Entity.TryGetFromDataEntity(new DEntityContext(client.Scene, h.Body));
            if (e != null && own != null && (own.Contains(e) || own.Contains(e.GetTopLevelParent() ?? e))) continue;
            best = dist;
        }
        return best;
    }

    /// <summary>The blade's effect placed (its root moved), its width (scale) and its length (aspect: at radius 0.5, the length
    /// in m over its scale); each changed only when it does.</summary>
    static void Place(Drawn d, WorldTransform place, float scale, float aspect, ColorSRGB tint)
    {
        ParticleEffectUserParameters P() => new() { EmitterScaleMultiplier = scale, EmitterSizeMultiplier = 1f, ParticleAspectRatio = aspect, ColorMultiplier = tint };
        if (!d.Made)
        {
            var render = World.Render;
            d.Root = render.CreateRootEntity("GridRobotics energy blade", place);
            d.Effect = render.CreateParticleEffectEntity("GridRobotics energy blade", new WorldTransform(Vector3D.Zero, Quaternion.Identity), _fx, P(), d.Root);
            d.Effect.SetParameter(1f);
            d.Made = true; d.Scale = scale; d.Aspect = aspect; d.Tint = tint;
            return;
        }
        d.Root.UpdateTransform(in place);
        bool tinted = tint.R != d.Tint.R || tint.G != d.Tint.G || tint.B != d.Tint.B;
        if (MathF.Abs(aspect - d.Aspect) > 0.005f || scale != d.Scale || tinted) { d.Effect.SetParameters(P()); d.Scale = scale; d.Aspect = aspect; d.Tint = tint; }
    }

    static void Drop(Entity blk)
    {
        if (!Shown.Remove(blk, out var d) || !d.Made) return;
        try { if (d.Effect.IsValid) d.Effect.Dispose(); } catch { }
        try { if (d.Root.IsValid) d.Root.Dispose(); } catch { }
    }

    public static void Clear()
    {
        foreach (var k in new List<Entity>(Shown.Keys)) Drop(k);
        Shown.Clear(); ClientBlades.Clear(); ServerBlades.Clear(); Cutters.Clear();
        _clientScanAt = 0; _scanAt = 0; _looked = false; _noFx = false; _fx = null; _toldFound = _toldDrawn = _toldOff = _toldTouch = false;
    }
}
