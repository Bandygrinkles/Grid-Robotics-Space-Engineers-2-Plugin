using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.SecureIds;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Energy Shield. Its block is the game's gravity generator at half size (tools/energyshield): its Distance Reach
/// slider sets the bubble's radius. While it works:
/// - flying rounds coming in are stopped at the bubble: they go off there, as one that is shot down does (the game's
///   ProjectileDestroyedTag); hitscan shots coming in hit nothing past it, and their tracers end at it;
/// - other grids, loose objects and NPC characters coming in are stopped at it and pushed back out; player characters pass;
///   what was inside when it came on may stay and leave, but can't come back;
/// - its own ship can't be moved into the ground or a station: the motion that would carry the bubble into them is taken off;
/// - client: the bubble drawn with the game's safe zone sphere and Grid Robotics' less see-through copy of its material.
/// Hit points: the generator's gravity strength is the shield's strength (1 to 10, saved and synced by the game). It pulls
/// nothing: its definition generates only the game's NoGravity type, which no body takes (make_energy_shield.py), and its
/// pull is held at nothing in the generator's data for direct queries (EnergyShieldNoPull*). What it stops costs hit
/// points; at 0 it is down until recharged to full. Switched off, unpowered or switched on, it starts empty. Server only;
/// the control panel shows it (EnergyShieldUi.cs).
/// </summary>
public static class EnergyShield
{
    internal static readonly Guid Block = new("2eee875e-c2fe-e452-10af-d7f8397867a0");          // stable_id("energy-shield:Powerable")
    static readonly Guid GeneratorDef = new("292cd911-2701-d01a-74c0-0dfb8bcb223e");            // stable_id("energy-shield:Generator")
    // (the control panel's composite of a picked block: stable_id("energy-shield:Binding" / "ServerComp" / "ClientComp"))
    static readonly Guid[] Composites = { new("861ace5c-ad53-6883-0d8d-1e1bb66d2307"), new("3556797b-3128-b8ae-9978-2b7471b7cb91"), new("ee89debd-06ba-e85c-4393-f3ac0d3771f8") };
    static readonly Guid SphereModel = new("d2345520-c58c-ddd7-1822-ead91598127d");             // stable_id("energy-shield:sphere:model")
    static readonly Guid SphereMaterial = new("57eb736d-6cb7-8e06-dc9c-3aa6a3e3d2f9");          // stable_id("energy-shield:sphere:material")
    static readonly Guid BlockDamage = new("235c92de-c788-46f2-aab0-972b2e305115");             // the game's Block damage type
    // the bubble's middle in block space: the generator's sphere (make_energy_shield.py prints it)
    static readonly Vector3 Middle = new(0.25f, 0.75f, 0f);
    const float Band = 15f;          // how far outside the bubble things are watched coming in
    const float PushRate = 2f, MaxPush = 5f;   // an intruder's way out: m/s for each metre it is in, at most
    const uint Colour = 4294956800u;   // the game's safe zone colour (ColorSRGB packed)
    const float G = 9.80665f;
    internal const float MinStrength = 1f, MaxStrength = 10f;   // its generator's acceleration range in g (make_energy_shield.py)

    static bool IsShield(Entity e) => e?.TryGet<CubeBlockComponent>()?.Definition?.Guid == Block;
    internal static bool IsShieldComposite(Definition d) => d != null && Array.IndexOf(Composites, d.Guid) >= 0;

    static AccessTools.FieldRef<GravityGeneratorComponent, GravityGeneratorDefinition> _genDef;
    internal static bool IsShieldGenerator(GravityGeneratorComponent g)
    {
        if (g == null) return false;
        try { return (_genDef ??= AccessTools.FieldRefAccess<GravityGeneratorComponent, GravityGeneratorDefinition>("_definition"))(g)?.Guid == GeneratorDef; }
        catch { return false; }
    }

    static int _errors;
    static void Fail(string where, Exception e) { if (_errors++ < 10) ModLog.Error("energy shield: " + where, e); }

    static bool Live(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }

    static GravityGeneratorComponent Generator(Entity e)
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is GravityGeneratorComponent g) return g;
        return null;
    }

    static Vector3D MiddleOf(Entity block)
    {
        var wt = block.Data.GetWorldTransform();
        return wt.Position + (Vector3D)Vector3.Transform(Middle, wt.Orientation);
    }

    // ---------------------------------------------------------------- strength: hit points, recharge, draw
    static float Fraction(float s) => Math.Clamp((s - MinStrength) / (MaxStrength - MinStrength), 0f, 1f);
    static float Grow(string lo, float loDef, string hi, float hiDef, float t)
    {
        float a = MathF.Max(1e-3f, Tuning.F(lo, loDef)), b = MathF.Max(a, Tuning.F(hi, hiDef));
        return a * MathF.Pow(b / a, t);
    }
    internal static float StrengthOf(GravityGeneratorComponent g) => Math.Clamp(g.GravitationalAcceleration / G, MinStrength, MaxStrength);
    /// <summary>Hit points when full: 5,000 at strength 1 to 200,000 at 10, growing by the same factor each step.</summary>
    internal static float MaxHp(float s) => Grow("energy_shield_hp_min", 5000f, "energy_shield_hp_max", 200000f, Fraction(s));
    /// <summary>Seconds from empty to full: 60 s at strength 1 to 15 minutes at 10. A damaged one refills at the same rate.</summary>
    internal static float FullSeconds(float s) => Grow("energy_shield_recharge_min_s", 60f, "energy_shield_recharge_max_s", 900f, Fraction(s));
    /// <summary>Its draw while up: the radius term times 1 (strength 1) to 25 (strength 10), exponential.</summary>
    internal static float FullDraw(float s, float r) =>
        (Tuning.F("energy_shield_draw_base", 400f) + Tuning.F("energy_shield_draw_per_m", 20f) * MathF.Max(0f, r))
        * MathF.Pow(MathF.Max(1f, Tuning.F("energy_shield_draw_strength_mult", 25f)), Fraction(s));
    internal static float IdleDraw(float full) => MathF.Max(1f, full * Tuning.F("energy_shield_idle_fraction", 0.1f));
    static float UpAt => Math.Clamp(Tuning.F("energy_shield_up_at", 1f), 0.01f, 1f);   // (charge a down shield needs to come back)

    /// <summary>The working bubbles, for the projectile hooks (any thread reads the array it is given).</summary>
    internal readonly struct Sphere
    {
        public readonly Vector3D C; public readonly double R; public readonly HashSet<Entity> Own;   // (its own ship's grids: their rounds pass it)
        public readonly Shield Sh; public readonly float Frac;   // (its hit points as a fraction: the bubble's look)
        public Sphere(Vector3D c, double r, HashSet<Entity> own, Shield sh, float frac) { C = c; R = r; Own = own; Sh = sh; Frac = frac; }
    }
    internal static volatile Sphere[] Active = Array.Empty<Sphere>();

    /// <summary>Where the line from a (outside a bubble) along dir first meets one, within len (null: it doesn't).</summary>
    internal static double? Entry(Sphere[] spheres, Vector3D a, Vector3D dir, double len, Entity fromTop = null) => Entry(spheres, a, dir, len, fromTop, out _);

    internal static double? Entry(Sphere[] spheres, Vector3D a, Vector3D dir, double len, Entity fromTop, out int which)
    {
        which = -1;
        if (!double.IsFinite(dir.X + dir.Y + dir.Z) || !double.IsFinite(len)) return null;
        double? best = null;
        for (int i = 0; i < spheres.Length; i++)
        {
            var s = spheres[i];
            if (fromTop != null && s.Own != null && s.Own.Contains(fromTop)) continue;   // (its own ship's shot)
            var m = a - s.C;
            double c = m.LengthSquared() - s.R * s.R;
            if (c <= 0) continue;   // (starts inside: leaving it is free)
            double b = Vector3D.Dot(m, dir);
            if (b > 0) continue;    // (pointing away)
            double disc = b * b - c;
            if (disc < 0) continue;
            double t = -b - Math.Sqrt(disc);
            if (!double.IsFinite(t) || t < 0 || t > len) continue;
            if (best == null || t < best) { best = t; which = i; }
        }
        return best;
    }

    // ---------------------------------------------------------------- damage (any thread adds, the server tick takes it)
    static bool _toldHit;
    static void Hit(Shield sh, double hp, string what)
    {
        if (sh == null || !(hp > 0) || !double.IsFinite(hp)) return;
        lock (sh) sh.Taken += hp;
        if (!_toldHit) { _toldHit = true; ModLog.Write($"energy shield: a bubble took {hp:0} hit points from {what}"); }
    }

    static float BlockDamageOf(DictionaryReader<DamageTypeDefinition, float> damage)
    {
        foreach (var kv in damage) if (kv.Key?.Guid == BlockDamage) return kv.Value;
        return 0f;
    }

    /// <summary>What a round or shot would do to a block: its block damage (a piercing one's remaining integrity, if more),
    /// and an explosive round's blast.</summary>
    static float ShotDamage(ProjectileDefinition def, float integrity)
    {
        if (def == null) return 0f;
        float d = MathF.Max(BlockDamageOf(def.DamageTypeToDamage), integrity);
        if (def is SimulatedProjectileDefinition sp && sp.ExplosionDefinition != null) d += BlockDamageOf(sp.ExplosionDefinition.DamageTypeToDamage);
        return d * Tuning.F("energy_shield_shot_mult", 1f);
    }

    static float HpPerKj => Tuning.F("energy_shield_hp_per_kj", 1f);   // (bodies stopped: their kinetic energy, kJ)

    // ---------------------------------------------------------------- server
    internal sealed class Shield
    {
        public HashSet<Entity> Own; public long OwnAt; public bool Fresh = true; public float R = -1f;
        public readonly HashSet<DEntity> Inside = new(), Outside = new();   // (let in; seen outside it lately)
        public readonly Dictionary<DEntity, long> Seen = new();   // (watched near it: the tick last seen)
        public double Floor = -1;   // how near the ground (or a station) the bubble's middle may come
        public float Hp, Max = 1f, Strength = MinStrength, Draw = -1f;
        public volatile bool Up;    // (its bubble is up: hit points left)
        public bool On;             // (switched on and powered)
        public long OffSince = -1, At;
        public double Taken;        // damage not yet taken off (under lock)
    }
    static readonly Dictionary<Entity, Shield> Shields = new();
    static readonly List<Entity> ServerShields = new();
    static long _scanAt, _tick;
    static bool _toldFirst, _toldPush, _toldNpc, _toldGround, _toldBump, _toldDown, _toldUp, _toldEmpty, _toldHard;

    static Shield StateOf(Entity blk) { lock (Shields) return Shields.TryGetValue(blk, out var sh) ? sh : null; }

    public static void ServerTick(Session s)
    {
        _tick++;
        long ms = Environment.TickCount64;
        if (ms >= _scanAt)
        {
            _scanAt = ms + 1000;
            ServerShields.Clear();
            try { foreach (var e in s.GetEntitiesOfType<GravityGeneratorComponent>()) if (IsShield(e)) ServerShields.Add(e); }
            catch (Exception e) { Fail("finding the shields", e); }
            if (ServerShields.Count > 0 && !_toldFirst) { _toldFirst = true; ModLog.Write($"energy shield: {ServerShields.Count} shield(s) in the world; a working one keeps rounds, other grids, loose objects and NPCs out of its bubble, and meets the ground, until its hit points run out"); }
        }
        if (ServerShields.Count == 0)
        {
            if (Active.Length > 0) Active = Array.Empty<Sphere>();
            lock (Shields) if (Shields.Count > 0) Shields.Clear();
            return;
        }
        var physics = s.TryGet<IPhysics>();
        if (physics == null) return;
        var npcs = s.TryGet<INPCIdentityProvider>();
        var active = _activeList; active.Clear();
        for (int i = ServerShields.Count - 1; i >= 0; i--)
        {
            var blk = ServerShields[i];
            try
            {
                if (!Live(blk)) { ServerShields.RemoveAt(i); lock (Shields) Shields.Remove(blk); continue; }
                var sh = StateOf(blk);
                if (sh == null) { sh = new Shield { At = ms }; lock (Shields) Shields[blk] = sh; }
                var gen = Generator(blk);
                if (gen == null) continue;
                // (a shield from before Shield Strength has 0 g: set to the weakest, which its slider's range starts at)
                if (gen.GravitationalAcceleration < MinStrength * G - 1e-3f)
                {
                    gen.GravitationalAcceleration = MinStrength * G;
                    if (!_toldBump) { _toldBump = true; ModLog.Write("energy shield: a shield from before Shield Strength was set to strength 1"); }
                }
                NoPull.Check(blk, true);
                if (gen.GravityShape != Keen.VRage.Core.Game.GameSystems.Gravity.GravityShapeType.Spherical) gen.GravityShape = Keen.VRage.Core.Game.GameSystems.Gravity.GravityShapeType.Spherical;   // (always a sphere: its panel offers every shape)
                var grid = blk.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                float r = gen.AffectDistance;
                sh.R = r;
                float strength = StrengthOf(gen), max = MaxHp(strength);
                sh.Strength = strength;
                if (MathF.Abs(max - sh.Max) > 0.5f) { sh.Max = max; if (sh.Hp > max) sh.Hp = max; }
                double dt = Math.Clamp((ms - sh.At) / 1000.0, 0.0, 0.25);
                sh.At = ms;
                bool on = grid != null && r >= 0.5f && OrbitalRelay.Working(blk) && !GridNpc.IsEditorGrid(grid);
                double taken; lock (sh) { taken = sh.Taken; sh.Taken = 0; }
                if (!on)
                {
                    // switched off empties it at once; anything else (no power, broken) after a second, so a moment's dip
                    // in supply as its draw rises doesn't
                    if (sh.OffSince < 0) sh.OffSince = ms;
                    var pb = OrbitalRelay.Find<PowerableBlockComponent>(blk);
                    if ((pb != null && !pb.Enabled) || ms - sh.OffSince > 1000)
                    {
                        if ((sh.Hp > 0f || sh.Up) && !_toldEmpty) { _toldEmpty = true; ModLog.Write("energy shield: a shield was switched off or lost power: it starts empty when it works again"); }
                        sh.Hp = 0f; sh.Up = false; sh.On = false;
                    }
                    Reset(sh);
                    SetDraw(blk, sh, gen, strength, r);
                    continue;
                }
                sh.OffSince = -1;
                if (!sh.On) { sh.On = true; sh.Hp = 0f; sh.Up = false; }   // (switched on: it charges from nothing)
                if (sh.Up && taken > 0)
                {
                    sh.Hp = (float)Math.Max(0.0, sh.Hp - taken);
                    if (sh.Hp <= 0f)
                    {
                        sh.Up = false;
                        if (!_toldDown) { _toldDown = true; ModLog.Write($"energy shield: a shield's hit points ran out: it is down until it recharges ({FullSeconds(strength):0} s from empty at strength {strength:0.0})"); }
                    }
                }
                if (sh.Hp < sh.Max) sh.Hp = MathF.Min(sh.Max, sh.Hp + (float)(sh.Max / FullSeconds(strength) * dt));
                if (!sh.Up && sh.Hp >= sh.Max * UpAt - 1e-3f)
                {
                    sh.Up = true; Reset(sh);
                    if (!_toldUp) { _toldUp = true; ModLog.Write($"energy shield: a shield charged and its bubble is up ({sh.Hp:0} hit points)"); }
                }
                SetDraw(blk, sh, gen, strength, r);
                if (!sh.Up) { Reset(sh); continue; }
                if (sh.Own == null || ms - sh.OwnAt > 5000) { sh.Own = ShipOf(grid); sh.OwnAt = ms; }
                var c = MiddleOf(blk);
                active.Add(new Sphere(c, r, sh.Own, sh, sh.Max > 0f ? sh.Hp / sh.Max : 1f));
                Keep(s, physics, npcs, sh, grid, c, r);
                sh.Fresh = false;
            }
            catch (Exception e) { Fail("a shield", e); }
        }
        Active = active.ToArray();
        _serverAt = ms;
    }

    static readonly List<Sphere> _activeList = new();
    static long _serverAt;   // (the last server tick: a client in the same process reads its bubbles)

    static void Reset(Shield sh) { sh.Fresh = true; sh.Inside.Clear(); sh.Outside.Clear(); sh.Seen.Clear(); sh.Floor = -1; }

    /// <summary>Its draw asked again when it changes (its size, strength, or down/up).</summary>
    static void SetDraw(Entity blk, Shield sh, GravityGeneratorComponent gen, float strength, float r)
    {
        float full = FullDraw(strength, r), want = sh.Up ? full : IdleDraw(full);
        if (MathF.Abs(want - sh.Draw) <= 0.5f) return;
        sh.Draw = want;
        try { OrbitalRelay.Find<PowerableBlockComponent>(blk)?.UpdateConsumedResource(); } catch (Exception e) { Fail("its power draw", e); }
    }

    static HashSet<Entity> ShipOf(Entity grid)
    {
        var top = grid.GetTopLevelParent() ?? grid;
        var set = new HashSet<Entity> { grid, top };
        try { foreach (var g in ShipWarp.Assembly(top)) if (g != null) { set.Add(g); set.Add(g.GetTopLevelParent() ?? g); } }
        catch (Exception e) { Fail("its ship's grids", e); }
        return set;
    }

    static bool IsTerrain(Entity e) => Voxel(e) || Voxel(e.GetTopLevelParent());
    static bool Voxel(Entity x) => x != null && (x.TryGet<Keen.Game2.Simulation.WorldObjects.Voxels.VoxelOperationsComponent>() != null ||
                                                 x.TryGet<Keen.VRage.Voxels.Components.VoxelPhysicsComponent>() != null);

    /// <summary>A grid the physics moves (not a station, not a grid held still).</summary>
    static bool Dynamic(Entity grid)
    {
        if (grid?.TryGet<CubeGridComponent>() == null || grid.Scene == null || !grid.Data.Has<DynamicTag>()) return false;
        var ph = grid.TryGet<GridPhysicsComponent>();
        return ph == null || ph.GridMotionType == BodyArgs.Motion.Dynamic;
    }

    static float MassOf(Entity e) => e.Data.TryGet<RigidBodyMassProperties>(out var mp) && mp.InvMass > 1e-9f ? 1f / mp.InvMass : 0f;

    static readonly HashSet<DEntity> Bodies = new();

    /// <summary>One frame of a working bubble: what is near it sorted out (each body's nearest point: a grid's box, a
    /// character's or a loose object's place, the ground's own nearest point), intruders put back, its ship kept off the
    /// ground and off stations.</summary>
    static void Keep(Session s, IPhysics physics, INPCIdentityProvider npcs, Shield sh, Entity grid, Vector3D c, float r)
    {
        double reach = r + Band;
        using Buffer<DEntity> buffer = default;
        BufferReference<DEntity> hits = buffer;
        var args = new AABBQueryArgs(new BoundingBoxD(c - new Vector3D(reach), c + new Vector3D(reach)));
        physics.QueryAABB(hits, in args, CollisionPreset.Default);
        var ship = grid.GetTopLevelParent() ?? grid;
        Vector3 shipV = ship.Data.TryGet<RigidBodyData>(out var srb) ? srb.LinearVelocity : Vector3.Zero;
        double floorD = double.MaxValue; Vector3 floorN = default;
        bool ground = false;
        Bodies.Clear();
        for (int i = 0; i < buffer.Count; i++)
        {
            var body = buffer[i];
            if (!Bodies.Add(body)) continue;
            var e = Entity.TryGetFromDataEntity(new DEntityContext(s.Scene, body));
            if (e == null) continue;
            var top = e.GetTopLevelParent() ?? e;
            if (sh.Own.Contains(top) || sh.Own.Contains(e) || GridNpc.IsEditorGrid(top)) continue;
            if (e.TryGet<SimulatedProjectileComponent>() != null || top.TryGet<SimulatedProjectileComponent>() != null) continue;   // (rounds: the hooks')
            if (IsTerrain(e)) { ground = true; continue; }
            bool isGrid = e.TryGet<CubeGridComponent>() != null;
            if (isGrid && GridNpc.IsBodyGrid(e)) continue;   // (a walking mech: its own driver moves it, and a push per grid would fight it)
            bool character = !isGrid && top.TryGet<CharacterLifeComponent>() != null;
            bool loose = !isGrid && !character && (e.TryGet<FloatingObjectComponent>() != null || top.TryGet<FloatingObjectComponent>() != null);
            if (!isGrid && !character && !loose) continue;
            if (character && !(npcs != null && npcs.IsNPC(top))) continue;   // (players pass)
            var who = character ? top : e;
            var p = isGrid ? NearestOnGrid(e, c) : who.Data.GetWorldTransform().Position;
            var away = p - c;
            double dist = away.Length() - (isGrid ? 0.0 : character ? 0.5 : 0.3);
            Vector3 n = away.Length() > 1e-3 ? (Vector3)(away / away.Length())
                      : Vector3.Normalize((Vector3)(who.Data.GetWorldTransform().Position - c) + new Vector3(0f, 1e-3f, 0f));
            if (isGrid && !Dynamic(e))   // (a station: the ship is held off it, as off the ground)
            {
                if (dist < r && dist < floorD) { floorD = Math.Max(0.0, dist); floorN = n; }
                continue;
            }
            sh.Seen[body] = _tick;
            if (dist >= r) { sh.Inside.Remove(body); sh.Outside.Add(body); continue; }   // (outside: watched coming in)
            if (sh.Fresh || sh.Inside.Contains(body)) { sh.Inside.Add(body); continue; }   // (inside when it came on, or let in)
            if (!sh.Outside.Contains(body)) { sh.Inside.Add(body); continue; }   // (never seen outside: it appeared inside)
            float depth = (float)Math.Max(0.0, r - dist);
            if (character) PushCharacter(sh, top, n, depth);
            else Push(sh, e, n, depth, shipV);
        }
        // the ground (its nearest point within the bubble, the ship's own grids left out of the query)
        if (ground)
        {
            var ignored = new Buffer<DEntity>(Allocator.Heap);
            try
            {
                foreach (var g in sh.Own) if (g != null) ignored.Add(g.DEntity);
                using Buffer<NearestQueryHit> near = default;
                BufferReference<NearestQueryHit> nh = near;
                var pargs = new PointQueryArgs(in c, r) { IgnoredEntities = ignored };
                physics.QueryPoint(nh, in pargs, CollisionPreset.Default);
                for (int i = 0; i < near.Count; i++)
                {
                    var h = near[i];
                    if (h.SeparatingDistance >= floorD || h.SeparatingDistance >= r) continue;
                    var e = Entity.TryGetFromDataEntity(new DEntityContext(s.Scene, h.Body));
                    if (e == null || !IsTerrain(e)) continue;
                    var away = h.Position - c;
                    double al = away.Length();
                    floorD = h.SeparatingDistance;
                    floorN = al > 1e-3 ? (Vector3)(away / al) : -Vector3.Normalize(shipV + new Vector3(0f, 1e-3f, 0f));
                }
            }
            finally { ignored.Dispose(); }
        }
        if (floorD < double.MaxValue) Ground(sh, floorD, floorN, shipV);
        else sh.Floor = -1;
        // (things no longer near it forgotten)
        if (_tick % 120 == 0)
        {
            var old = new List<DEntity>();
            foreach (var kv in sh.Seen) if (kv.Value < _tick - 120) old.Add(kv.Key);
            foreach (var k in old) { sh.Seen.Remove(k); sh.Inside.Remove(k); sh.Outside.Remove(k); }
        }
    }

    /// <summary>The nearest point of a grid's box to a point (its blocks' bounds, turned with it).</summary>
    static Vector3D NearestOnGrid(Entity g, Vector3D c)
    {
        var wt = g.Data.GetWorldTransform();
        if (!g.Data.TryGet<BoundingBoxData>(out var bb) || bb.BoundingBox.Size == Vector3.Zero) return wt.Position;
        var local = CubeGridCoords.WorldToLocal(c, wt);
        var box = bb.BoundingBox;
        var clamped = new Vector3(Math.Clamp(local.X, box.Min.X, box.Max.X), Math.Clamp(local.Y, box.Min.Y, box.Max.Y), Math.Clamp(local.Z, box.Min.Z, box.Max.Z));
        return CubeGridCoords.LocalToWorld(clamped, wt);
    }

    /// <summary>An intruder (a grid or a loose object) stopped coming in and sent back out, relative to the bubble's ship.
    /// The speed it came in with costs the shield its kinetic energy.</summary>
    static void Push(Shield sh, Entity e, Vector3 n, float depth, Vector3 shipV)
    {
        var d = e.Data;
        if (!d.TryGet<RigidBodyData>(out var rb)) return;
        float vn = Vector3.Dot(rb.LinearVelocity - shipV, n);
        float want = MathF.Min(MaxPush, depth * PushRate);
        if (vn >= want) return;
        if (vn < -0.05f) Hit(sh, 0.5 * MassOf(e) * vn * vn / 1000.0 * HpPerKj, e.TryGet<CubeGridComponent>() != null ? "a grid it stopped" : "a loose object it stopped");
        rb.LinearVelocity += n * (want - vn);
        d.Set(rb);
        if (!_toldPush) { _toldPush = true; ModLog.Write($"energy shield: something coming in was stopped at a bubble and sent back out ({e.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "a loose object"})"); }
    }

    /// <summary>An NPC coming in is put back just outside.</summary>
    static void PushCharacter(Shield sh, Entity who, Vector3 n, float depth)
    {
        var wt = who.Data.GetWorldTransform();
        who.Data.Teleport(new WorldTransform(wt.Position + (Vector3D)(n * (depth + 0.3f)), wt.Orientation));
        Hit(sh, Tuning.F("energy_shield_npc_cost", 50f), "an NPC it put back");
        if (!_toldNpc) { _toldNpc = true; ModLog.Write("energy shield: an NPC walking in was put back outside a bubble"); }
    }

    /// <summary>The bubble touching the ground (or a station): its ship's motion toward it taken off, and the ship held no
    /// nearer than when it first touched (a bubble switched on already near it keeps the ship where it is). Meeting it hard
    /// (energy_shield_hard_mps and over) costs the ship's kinetic energy toward it; resting on it costs nothing.</summary>
    static void Ground(Shield sh, double d, Vector3 toward, Vector3 shipV)
    {
        if (sh.Floor < 0 || d > sh.Floor) sh.Floor = Math.Min(d, sh.R);
        float vn = Vector3.Dot(shipV, toward);
        float back = sh.Floor - d > 0.02 ? (float)Math.Min(2.0, (sh.Floor - d) * 2.0) : 0f;
        float dv = (vn > 0f ? vn : 0f) + back;
        if (dv <= 1e-4f) return;
        if (vn >= Tuning.F("energy_shield_hard_mps", 4f))
        {
            float mass = 0f;
            foreach (var g in sh.Own) if (Dynamic(g)) mass += MassOf(g);
            Hit(sh, 0.5 * mass * vn * vn / 1000.0 * HpPerKj, "meeting the ground or a station");
            if (!_toldHard) { _toldHard = true; ModLog.Write($"energy shield: a bubble met the ground or a station hard ({vn:0.0} m/s): it cost hit points"); }
        }
        var change = -toward * dv;
        foreach (var g in sh.Own)
        {
            if (!Dynamic(g)) continue;
            var data = g.Data;
            if (!data.TryGet<RigidBodyData>(out var rb)) continue;
            rb.LinearVelocity += change;
            data.Set(rb);
        }
        if (!_toldGround) { _toldGround = true; ModLog.Write("energy shield: a bubble met the ground (or a station): its ship held off it"); }
    }

    // ---------------------------------------------------------------- the block's power draw: radius and strength
    internal static FixedPoint? DrawOf(PowerableBlockComponent p)
    {
        if (p?.Definition == null || p.Definition.Guid != Block) return null;
        var gen = Generator(p.Entity);
        if (gen == null) return null;
        float full = FullDraw(StrengthOf(gen), gen.AffectDistance);
        var sh = StateOf(p.Entity);
        return (FixedPoint)Math.Max(1f, sh != null && !sh.Up ? IdleDraw(full) : full);
    }

    // ---------------------------------------------------------------- its control panel (EnergyShieldUi.cs asks through RoboBrain.ServerQueue)
    internal sealed class View
    {
        public EntityId Id; public bool Shield, On, Up;
        public float Hp, Max, ToFull, FullTime, Strength, Draw;
    }
    internal static volatile View LastView;   // the latest answer

    internal static void Ask(Session server, EntityId id)
    {
        var v = new View { Id = id };
        try
        {
            var e = server.TryGet<ISecureEntityIds>()?.TryGetEntity(id, null);
            var gen = IsShield(e) ? Generator(e) : null;
            if (gen != null)
            {
                v.Shield = true;
                float s = StrengthOf(gen);
                var sh = StateOf(e);
                v.Strength = s; v.Max = sh?.Max ?? MaxHp(s); v.FullTime = FullSeconds(s);
                v.Hp = sh?.Hp ?? 0f; v.Up = sh?.Up ?? false; v.On = sh?.On ?? false;
                v.ToFull = v.Max > v.Hp ? (v.Max - v.Hp) / (v.Max / v.FullTime) : 0f;
                float full = FullDraw(s, gen.AffectDistance);
                v.Draw = v.Up ? full : IdleDraw(full);
            }
        }
        catch (Exception ex) { Fail("its control panel", ex); }
        LastView = v;
    }

    // ---------------------------------------------------------------- client: the bubble drawn
    sealed class Bubble { public RootEntity Root; public ModelEntity Model; public bool Made; public float R = -1f; public int Look = -1; }
    static readonly Dictionary<Entity, Bubble> Shown = new();
    static readonly List<Entity> ClientShields = new();
    static double _clientScanAt;
    static bool _looked, _noModel, _toldDrawn, _toldFade;

    public static void ClientTick(double now)
    {
        var client = World.Client;
        if (client == null || World.Render == null) return;
        if (!_looked)
        {
            _looked = true;
            if (!Singleton<DefinitionManager>.Instance.TryGetDefinition(SphereMaterial, out Keen.VRage.Library.Definitions.Definition _))
            {
                _noModel = true;
                ModLog.Write($"energy shield: its bubble's material isn't in the game ({SphereMaterial}: the SDK content isn't built): bubbles aren't drawn (they still work)");
            }
        }
        if (_noModel) return;
        if (now >= _clientScanAt)
        {
            _clientScanAt = now + 1.0;
            ClientShields.Clear();
            try { foreach (var e in client.GetEntitiesOfType<GravityGeneratorComponent>()) if (IsShield(e)) ClientShields.Add(e); }
            catch (Exception e) { Fail("finding the shields to draw", e); }
            foreach (var gone in new List<Entity>(Shown.Keys)) if (!ClientShields.Contains(gone)) Drop(gone);
        }
        // (the server in this process: its bubbles say which are up and how strong; a client of another server draws a working one whole)
        bool host = World.Server != null && Environment.TickCount64 - _serverAt < 2000;
        var spheres = Active;
        foreach (var blk in ClientShields)
        {
            try
            {
                var gen = Generator(blk);
                float r = gen?.AffectDistance ?? 0f;
                if (!Live(blk) || gen == null || r < 0.5f || !OrbitalRelay.Working(blk)) { Drop(blk); continue; }
                NoPull.Check(blk, false);
                var mid = MiddleOf(blk);
                float frac = 1f;
                if (host)
                {
                    int best = -1; double bestD = Math.Max(3.0, r * 0.1);
                    for (int i = 0; i < spheres.Length; i++) { double dd = (spheres[i].C - mid).Length(); if (dd < bestD) { bestD = dd; best = i; } }
                    if (best < 0) { Drop(blk); continue; }   // (down)
                    frac = spheres[best].Frac;
                }
                if (!Shown.TryGetValue(blk, out var b)) Shown[blk] = b = new Bubble();
                var place = new WorldTransform(mid, blk.Data.GetWorldTransform().Orientation);
                if (!b.Made)
                {
                    var render = World.Render;
                    var model = SphereModel;
                    b.Root = render.CreateRootEntity("GridRobotics energy shield", in place);
                    b.Model = render.CreateModelEntity("GridRobotics energy shield", new ResourceHandle(in model), RelativeTransform.Identity, b.Root,
                                                       RenderFlags.Visible | RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
                    b.Made = true;
                    if (!_toldDrawn) { _toldDrawn = true; ModLog.Write($"energy shield: a bubble is drawn ({r:0} m, the game's safe zone sphere with Grid Robotics' less see-through material)"); }
                }
                else b.Root.UpdateTransform(in place);
                // (fainter as it weakens: its colour scaled from 40 % at empty to whole at full, in 5 % steps)
                int look = (int)MathF.Round(Math.Clamp(frac, 0f, 1f) * 20f);
                if (MathF.Abs(r - b.R) > 0.01f || look != b.Look)
                {
                    b.Model.SetEntityCustomData(new SafeZoneMeshData(r, new ColorSRGB { PackedValue = Fade(Colour, 0.4f + 0.6f * look / 20f) }));
                    b.R = r;
                    if (b.Look >= 0 && look != b.Look && !_toldFade) { _toldFade = true; ModLog.Write($"energy shield: a bubble fades with its hit points (now {look * 5} %)"); }
                    b.Look = look;
                }
            }
            catch (Exception e) { Fail("drawing a bubble", e); Drop(blk); }
        }
    }

    static uint Fade(uint packed, float f)
    {
        uint o = 0;
        for (int sh = 0; sh < 32; sh += 8) o |= (uint)Math.Clamp((int)MathF.Round(((packed >> sh) & 0xFF) * f), 0, 255) << sh;
        return o;
    }

    static void Drop(Entity blk)
    {
        if (!Shown.Remove(blk, out var b) || !b.Made) return;
        try { if (b.Model.IsValid) b.Model.Dispose(); } catch { }
        try { if (b.Root.IsValid) b.Root.Dispose(); } catch { }
    }

    public static void Clear()
    {
        foreach (var k in new List<Entity>(Shown.Keys)) Drop(k);
        Shown.Clear(); ClientShields.Clear(); ServerShields.Clear();
        lock (Shields) Shields.Clear();
        Active = Array.Empty<Sphere>();
        LastView = null;
        _clientScanAt = 0; _scanAt = 0; _looked = false; _noModel = false;
    }

    // ---------------------------------------------------------------- the generator's pull held at nothing
    /// <summary>The gravity sum reads the generator's data (GravityGeneratorData), which its Init and its gravity strength's
    /// change handler write; the shield's strength lives in the synced, saved property beside it. Both writers are patched
    /// (EnergyShieldNoPull*); this also checks a shield's data each tick and says so once if anything put a pull back.</summary>
    internal static class NoPull
    {
        static Type _data;
        static Func<Entity, float> _read;
        static Action<Entity> _zero;
        static bool _off, _toldFound, _toldZeroed;

        static bool Ready()
        {
            if (_off) return false;
            if (_zero != null) return true;
            try
            {
                _data = AccessTools.Inner(typeof(GravityGeneratorComponent), "GravityGeneratorData") ?? throw new MissingMemberException("GravityGeneratorComponent", "GravityGeneratorData");
                _read = typeof(NoPull).GetMethod(nameof(Read), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(_data).CreateDelegate<Func<Entity, float>>();
                _zero = typeof(NoPull).GetMethod(nameof(ZeroData), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(_data).CreateDelegate<Action<Entity>>();
                return true;
            }
            catch (Exception e) { _off = true; ModLog.Error("energy shield: its generator's data (a shield's pull can't be checked)", e); return false; }
        }

        static class F<T> where T : unmanaged
        {
            public static readonly AccessTools.StructFieldRef<T, float> Accel = AccessTools.StructFieldRefAccess<T, float>("GravitationalAcceleration");
        }
        static float Read<T>(Entity e) where T : unmanaged => e.Data.Has<T>() ? F<T>.Accel(ref Unsafe.AsRef(in e.Data.GetReadPtr<T>())) : 0f;
        // (its own name: beside Zero(GravityGeneratorComponent, string) the lookup by name was ambiguous, log)
        static void ZeroData<T>(Entity e) where T : unmanaged
        {
            if (!e.Data.Has<T>()) return;
            ref T d = ref e.Data.GetWritePtr<T>();
            F<T>.Accel(ref d) = 0f;
        }

        /// <summary>After the generator's Init or change handler wrote its strength into its data: taken out again.</summary>
        internal static void Zero(GravityGeneratorComponent g, string when)
        {
            var e = g?.Entity;
            if (e == null || !Ready()) return;
            _zero(e);
            if (!_toldZeroed) { _toldZeroed = true; ModLog.Write($"energy shield: a shield's generator {when}: its data pulls nothing (its strength is kept for the shield)"); }
        }

        /// <summary>The server sets a pull found back to nothing; a client only says so (its data is the game's thread's).</summary>
        internal static void Check(Entity blk, bool server)
        {
            if (!Ready()) return;
            if (_read(blk) == 0f) return;
            if (server) _zero(blk);
            if (!_toldFound) { _toldFound = true; ModLog.Write($"energy shield: a shield's generator had a pull in its data ({(server ? "server: set back to nothing" : "client")})"); }
        }
    }

    // ---------------------------------------------------------------- flying rounds (the server's, each tick)
    static AccessTools.FieldRef<ProjectileSystemSessionComponent, HashSet<DEntityContext>> _active;
    static bool _toldRound, _toldRay;

    internal static Action<ProjectileSystemSessionComponent> Make()
    {
        _active = AccessTools.FieldRefAccess<ProjectileSystemSessionComponent, HashSet<DEntityContext>>("_activeSimulatedProjectiles");
        var data = AccessTools.Inner(typeof(ProjectileSystemSessionComponent), "SimulatedProjectileData")
                   ?? throw new MissingMemberException("ProjectileSystemSessionComponent", "SimulatedProjectileData");
        var step = typeof(EnergyShield).GetMethod(nameof(Rounds), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(data);
        return step.CreateDelegate<Action<ProjectileSystemSessionComponent>>();
    }

    static class Fields<T> where T : struct
    {
        public static readonly AccessTools.StructFieldRef<T, Vector3> Velocity = AccessTools.StructFieldRefAccess<T, Vector3>("Velocity");
        public static readonly AccessTools.StructFieldRef<T, Vector3> Inherited = AccessTools.StructFieldRefAccess<T, Vector3>("InheritedVelocity");
        public static readonly PropertyInfo Source = typeof(T).GetProperty("SourceEntity");   // (who fired it)
        public static readonly AccessTools.StructFieldRef<T, ReferenceHandle<SimulatedProjectileDefinition>> Definition = Try<ReferenceHandle<SimulatedProjectileDefinition>>("ProjectileDefinition");
        public static readonly AccessTools.StructFieldRef<T, float> Integrity = Try<float>("ProjectileCurrentIntegrity");
        static AccessTools.StructFieldRef<T, F> Try<F>(string name) { try { return AccessTools.StructFieldRefAccess<T, F>(name); } catch { return null; } }
    }

    /// <summary>Before the rounds move: one whose next step goes into a bubble from outside is set at the bubble's face and
    /// marked shot down (the game then sets it off there, or removes it). Its damage comes off that shield.</summary>
    static void Rounds<T>(ProjectileSystemSessionComponent sys) where T : unmanaged
    {
        var spheres = Active;
        if (spheres.Length == 0) return;
        var active = _active(sys);
        if (active == null || active.Count == 0) return;
        foreach (var round in active)
        {
            if (!round.Has<T>() || round.Has<ProjectileHitReceiverComponent.ProjectileDestroyedTag>()) continue;
            ref T data = ref Unsafe.AsRef(in round.GetReadPtr<T>());
            var v = Fields<T>.Velocity(ref data) + Fields<T>.Inherited(ref data);
            double speed = v.Length();
            if (!double.IsFinite(speed)) continue;
            var wt = round.Get<WorldTransform>();
            // (a round only just fired can be still: along its nose, as the game sends it. Normalised, a still one was NaN)
            Vector3D dir = speed > 1e-3 ? (Vector3D)(v / (float)speed) : (Vector3D)wt.Orientation.GetForward();
            double step = speed / 60.0 + 0.5;
            Entity fromTop = null;
            if (Fields<T>.Source != null)
            {
                try { var src = Fields<T>.Source.GetValue(data) as Entity; fromTop = src?.GetTopLevelParent() ?? src; } catch { }
            }
            var t = Entry(spheres, wt.Position, dir, step, fromTop, out int which);
            if (t == null) continue;
            float dmg = 0f;
            try
            {
                if (Fields<T>.Definition != null)
                {
                    var h = Fields<T>.Definition(ref data);
                    if (!h.IsEmpty) dmg = ShotDamage(h.Value, Fields<T>.Integrity != null ? Fields<T>.Integrity(ref data) : 0f);
                }
            }
            catch { }
            round.Set(new WorldTransform(wt.Position + dir * Math.Max(0.0, t.Value - 0.05), wt.Orientation));
            round.Set(default(ProjectileHitReceiverComponent.ProjectileDestroyedTag));
            Hit(spheres[which].Sh, dmg, "a round");
            if (!_toldRound) { _toldRound = true; ModLog.Write($"energy shield: a flying round was stopped at a bubble ({dmg:0} hit points)"); }
        }
    }

    /// <summary>The hitscan shot being fired now on this thread (EnergyShieldShotPatch): its rays cost the shield they meet.
    /// Other rays (rounds' sweeps, a turret's line-of-fire checks) cost nothing.</summary>
    [ThreadStatic] internal static ProjectileDefinition Firing;

    /// <summary>A hitscan shot (or a round's sweep) from outside a bubble: what lies past the bubble isn't hit.</summary>
    internal static void Clip(Vector3D from, Vector3 dir, float range, ref Buffer<SweepQueryHit, Inline8<SweepQueryHit>> hits)
    {
        var spheres = Active;
        if (spheres.Length == 0) return;
        var d = (Vector3D)dir;
        var t = Entry(spheres, from, d, range, null, out int which);
        if (t == null) return;
        var shot = Firing;
        if (shot != null) { Firing = null; Hit(spheres[which].Sh, ShotDamage(shot, shot.Integrity), "a hitscan shot"); }
        if (hits.Count == 0) return;
        int keep = 0;
        while (keep < hits.Count && Vector3D.Dot(hits[keep].Position - from, d) <= t.Value) keep++;
        if (keep >= hits.Count) return;
        hits.SetCount(keep);
        if (!_toldRay) { _toldRay = true; ModLog.Write("energy shield: a shot from outside a bubble was stopped at it"); }
    }

    /// <summary>A tracer from outside a bubble ends at it.</summary>
    internal static void Tracer(Vector3D from, ref Vector3D to)
    {
        var spheres = Active;
        if (spheres.Length == 0) return;
        var d = to - from;
        double len = d.Length();
        if (len < 1e-3) return;
        var t = Entry(spheres, from, d / len, len);
        if (t != null) to = from + d / len * t.Value;
    }
}

[Feature(Features.EnergyShield)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), "SimulateProjectiles")]
static class EnergyShieldRoundsPatch
{
    static Action<ProjectileSystemSessionComponent> _step;
    static bool _off;

    static void Prefix(ProjectileSystemSessionComponent __instance)
    {
        if (_off || EnergyShield.Active.Length == 0) return;
        try { (_step ??= EnergyShield.Make())(__instance); }
        catch (Exception e) { _off = true; ModLog.Error("energy shield: rounds in flight (stopped for this run)", e); }
    }
}

/// <summary>The rays every shot casts (FillAllHits: hitscan shots, rounds' sweeps, shot checks).</summary>
[Feature(Features.EnergyShield)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), "FillAllHits")]
static class EnergyShieldRayPatch
{
    static bool _off;

    static void Postfix(WorldTransform transform, Vector3 projectileDirection, ref Buffer<SweepQueryHit, Inline8<SweepQueryHit>> allHits, float projectileRange)
    {
        if (_off) return;
        try { EnergyShield.Clip(transform.Position, projectileDirection, projectileRange, ref allHits); }
        catch (Exception e) { _off = true; ModLog.Error("energy shield: shots' rays (stopped for this run)", e); }
    }
}

/// <summary>A hitscan shot being fired (its spawn info is a private struct: read from __args): EnergyShield.Firing while
/// it casts its ray.</summary>
[Feature(Features.EnergyShield)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), "SpawnHitscanProjectile")]
static class EnergyShieldShotPatch
{
    static FieldInfo _def;
    static bool _off;

    static void Prefix(object[] __args)
    {
        EnergyShield.Firing = null;
        if (_off || EnergyShield.Active.Length == 0) return;
        try
        {
            var info = __args[0];
            if (info == null) return;
            _def ??= AccessTools.Field(info.GetType(), "ProjectileDefinition") ?? throw new MissingFieldException("ProjectileSpawnInfo", "ProjectileDefinition");
            EnergyShield.Firing = _def.GetValue(info) as ProjectileDefinition;
        }
        catch (Exception e) { _off = true; ModLog.Error("energy shield: hitscan shots' damage (not counted for this run)", e); }
    }

    static Exception Finalizer(Exception __exception) { EnergyShield.Firing = null; return __exception; }
}

[Feature(Features.EnergyShield)]
[HarmonyPatch(typeof(ProjectileVisualsServerSessionComponent), nameof(ProjectileVisualsServerSessionComponent.ShowTracer))]
static class EnergyShieldTracerPatch
{
    static void Prefix(Vector3D startPosition, ref Vector3D endPosition)
    {
        try { EnergyShield.Tracer(startPosition, ref endPosition); } catch { }
    }
}

/// <summary>The shield's power draw by its radius and strength (an interface call from UpdateConsumedResource: never inlined).</summary>
[Feature(Features.EnergyShield)]
[HarmonyPatch(typeof(PowerableBlockComponent), nameof(PowerableBlockComponent.RecomputeConsumedResource))]
static class EnergyShieldDrawPatch
{
    static void Postfix(PowerableBlockComponent __instance, ref FixedPoint __result)
    {
        try { if (EnergyShield.DrawOf(__instance) is FixedPoint draw) __result = draw; } catch { }
    }
}

/// <summary>A shield's generator built (a new block, a loaded one, a client's copy): the data its Init set (Component.SetData:
/// the entity's data at once) gets no pull; its strength stays in the property the game saves and syncs. (Init is called by
/// the game's component code; not inlined.) Always on, as the strength is there with the feature off too.</summary>
[HarmonyPatch(typeof(GravityGeneratorComponent), "Init", new[] { typeof(GravityGeneratorObjectBuilder) })]
static class EnergyShieldNoPullInitPatch
{
    static void Postfix(GravityGeneratorComponent __instance)
    {
        try { if (EnergyShield.IsShieldGenerator(__instance)) EnergyShield.NoPull.Zero(__instance, "built"); }
        catch (Exception e) { ModLog.Error("energy shield: a shield's generator built", e); }
    }
}

/// <summary>A shield's strength changed (its slider, a paste, the server): the handler wrote it into the generator's data;
/// it is taken out again. (Called through the game's signal table, so not inlined.) Always on.</summary>
[HarmonyPatch(typeof(GravityGeneratorComponent), "OnGravitationalAccelerationChanged")]
static class EnergyShieldNoPullChangePatch
{
    static void Postfix(GravityGeneratorComponent __instance)
    {
        try { if (EnergyShield.IsShieldGenerator(__instance)) EnergyShield.NoPull.Zero(__instance, "strength set"); }
        catch (Exception e) { ModLog.Error("energy shield: a shield's strength changed", e); }
    }
}
