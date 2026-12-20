using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Throwables;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Grenade Launcher Turret and the Mine Layer fire the game's own frag grenade. Each weapon fires a round of its own
/// (its content: a harmless round without the plugin). Its shot is caught as the game fires it
/// (ProjectileSystemSessionComponent.ShootProjectile: the weapon's cooldown, ammo, reload, flash and sound stay the game's)
/// and a frag grenade is thrown from its muzzle instead at the start of the next server frame, as the game's own throw
/// spawns one (armed, its fuse set to start later). The launcher's grenade starts its 3 s fuse when it first touches
/// anything other than its own ship (or after 120 s); the layer's grenades (a cluster: the shot's frag and up to five more
/// from the block and what its conveyors reach) go off at once when a grid other than the one that dropped them, or a
/// character, touches them; the ground, each other and their own ship never set them off; in space they slow to a stop and
/// float, in gravity they fall and settle. Their blasts have no owner (as a thrown grenade's): near your own ship they hurt
/// it too.
/// </summary>
public static class GrenadeWeapons
{
    static readonly Guid FragItemId = new("f6bdfed0-e151-494a-9153-5061fd934ff8");   // the game's frag grenade item
    static readonly Guid FragToolId = new("23ffc668-9ecd-4e6a-938e-cc75f6afac3c");   // its throw (release orientation, spin)
    // the weapons' own rounds (tools/grenadelauncher, tools/minelayer: stable_id("grenade-launcher:Round"), ("mine-layer:Round"))
    public static readonly Guid LauncherRound = new("7e0723ed-8920-fa2b-d222-05a5bdcdbec1"), MineRound = new("16ac0d2d-0aa6-82e6-3510-7726b47c6370");
    static readonly TimeSpan Flight = TimeSpan.FromSeconds(120);
    // (a mine untouched goes off by itself after this)
    static TimeSpan MineLife => TimeSpan.FromMinutes(Math.Clamp(Tuning.F("mine_life_min", 3f), 0.25f, 600f));
    const int ClusterSize = 6;

    public sealed record Shot(Entity Source, RelativeTransform Offset, SimulatedProjectileDefinition Round);
    internal static readonly ConcurrentQueue<Shot> Shots = new();      // (the weapons' shot jobs: queued only)

    sealed class Grenade { public Entity E; public ThrowableFuseComponent Fuse; public HashSet<Entity> Own; public bool Mine; public DateTime Due = DateTime.MaxValue; }   // (Due: a mine goes off then, touched or not)
    static readonly List<Grenade> Live = new();                         // (the server's frame only)
    static readonly HashSet<DEntity> Ours = new();
    static readonly Dictionary<Entity, int> Groups = new();             // the launching grid -> its grenades' collision group
    static readonly Dictionary<Entity, (HashSet<Entity> Grids, long At)> Ships = new();   // the launching grid -> its whole ship's grids (looked up again after 5 s)
    // (a mark in the fuse's start time's fraction of a second: after a load, a mine is told from a launched grenade by it)
    const long MineMark = 7_777_777, LaunchMark = 3_333_333;
    static bool _adopted, _loadLogged, _launchLogged, _mineLogged, _off;
    static int _errors;

    // ---- the fuse's own members (ThrowableFuseComponent, game 4.1.1.97)
    static readonly AccessTools.FieldRef<ThrowableFuseComponent, IDisposable> FuseTimer = AccessTools.FieldRefAccess<ThrowableFuseComponent, IDisposable>("_fuseTimer");
    static readonly AccessTools.FieldRef<ThrowableFuseComponent, ITimer> Timer = AccessTools.FieldRefAccess<ThrowableFuseComponent, ITimer>("_timer");
    static readonly AccessTools.FieldRef<ThrowableFuseComponent, ThrowableFuseDefinition> FuseDef = AccessTools.FieldRefAccess<ThrowableFuseComponent, ThrowableFuseDefinition>("_definition");
    static readonly AccessTools.FieldRef<ThrowableFuseComponent, DateTime?> Release = AccessTools.FieldRefAccess<ThrowableFuseComponent, DateTime?>("<ReleaseTime>k__BackingField");
    static readonly MethodInfo GoOffM = AccessTools.Method(typeof(ThrowableFuseComponent), "GoOff");
    // (the weapon's own inventory: a block may have more than one, and the game's TryGet<InventoryComponent> has no default
    // to pick)
    static readonly AccessTools.FieldRef<ProjectileWeaponComponent, InventoryComponent> WeaponInventory = AccessTools.FieldRefAccess<ProjectileWeaponComponent, InventoryComponent>("_inventory");
    static bool _clusterLogged;

    static ItemDefinition _frag; static ThrowableToolDefinition _tool; static FloatingObjectPrefabsConfiguration _floating;

    static bool Load()
    {
        if (_floating != null) return true;
        if (_off) return false;
        var defs = Singleton<DefinitionManager>.Instance;
        if (!defs.TryGetDefinition(FragItemId, out _frag) || !defs.TryGetDefinition(FragToolId, out _tool))
        {
            _off = true; ModLog.Write("grenade weapons: the game's frag grenade isn't where it was (its item or throw): the launcher and mine layer fire nothing"); return false;
        }
        _floating = defs.GetConfiguration<FloatingObjectPrefabsConfiguration>();
        if (!_loadLogged) { _loadLogged = true; ModLog.Write("grenade weapons: the Grenade Launcher Turret and the Mine Layer throw the game's frag grenade (fuse from first touch or 120 s; mines go off when another grid or a character touches them)"); }
        return _floating != null;
    }

    static bool IsOurs(ProjectileDefinition d) => d is SimulatedProjectileDefinition s && (s.Guid == LauncherRound || s.Guid == MineRound);

    /// <summary>The launcher's launch speed, if this round is its (the turret's aim: ArtilleryAim).</summary>
    public static float? LaunchSpeed(ProjectileDefinition p) => p is SimulatedProjectileDefinition sp && sp.Guid == LauncherRound ? sp.Velocity : null;

    // ---------------------------------------------------------------- gravity for the turret's arc (looked up on the server's frame)
    sealed class Probe { public Vector3D Pos; public Vector3 G; public long Seen; }
    static readonly ConcurrentDictionary<object, Probe> Turrets = new(ReferenceEqualityComparer.Instance);
    static float _gravityK = 2f;   // (the physics' GravityMultiplier: what a body falls at, times the field)

    /// <summary>What a grenade from this turret falls at (the field x the physics' multiplier), as last looked up; its muzzle noted for the next.</summary>
    public static Vector3 FallAt(object turret, Vector3D pos)
    {
        var p = Turrets.GetOrAdd(turret, _ => new Probe());
        p.Pos = pos; p.Seen = Environment.TickCount64;
        return p.G;
    }

    // ---------------------------------------------------------------- the server's frame, at its start
    public static void ServerUpdate(Session s)
    {
        long ms = Environment.TickCount64;
        try
        {
            var phys = s.TryGet<IPhysics>();
            if (phys != null) _gravityK = phys.GravityMultiplier;
            foreach (var kv in Turrets)
                if (ms - kv.Value.Seen > 5000) Turrets.TryRemove(kv.Key, out _);
                else kv.Value.G = GravityField.At(s, kv.Value.Pos) * _gravityK;
        }
        catch (Exception e) { Fail("gravity", e); }
        int ask = System.Threading.Volatile.Read(ref _setOffAsk);
        if (ask != _setOffSeen) { _setOffSeen = ask; try { SetOffAll(s); } catch (Exception e) { Fail("setting them off", e); } }
        if (Shots.IsEmpty && Live.Count == 0 && _adopted) return;
        if (!Load()) { while (Shots.TryDequeue(out _)) { } return; }
        var now = s.TryGet<IGameTime>()?.CurrentGameTime ?? DateTime.MinValue;
        if (now == DateTime.MinValue) return;
        if (!_adopted) { _adopted = true; Adopt(s, now); }
        while (Shots.TryDequeue(out var shot)) { try { Fire(s, shot, now); } catch (Exception e) { Fail("firing", e); } }
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var gr = Live[i];
            try
            {
                if (!Alive(gr.E) || gr.Fuse == null || !Release(gr.Fuse).HasValue) { Drop(i); continue; }   // (gone off, or taken away)
                if (gr.Mine) Float(gr);
                if (gr.Mine && now >= gr.Due)
                {
                    GoOffNow(gr.Fuse); Drop(i);
                    if (!_mineDueLogged) { _mineDueLogged = true; ModLog.Write($"grenade weapons: a mine went off by itself ({MineLife.TotalMinutes:0.#} min untouched; tuning mine_life_min)"); }
                    continue;
                }
                var hit = Touched(s, gr);
                if (hit == null) continue;
                if (gr.Mine) { GoOffNow(gr.Fuse); ModLog.Write($"grenade weapons: a mine went off ({hit} touched it)"); }
                else StartFuse(gr.Fuse, now);
                Drop(i);   // (the game's own fuse does the rest)
            }
            catch (Exception e) { Fail("a grenade", e); Drop(i); }
        }
    }

    /// <summary>Still in the world: a grenade that went off is destroyed while it keeps its scene.</summary>
    static bool Alive(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }

    // ---------------------------------------------------------------- set off from the guns (Ctrl + right click)
    static int _setOffAsk, _setOffSeen, _setOff = -1;
    static bool _rmbWas, _setOffTold;

    /// <summary>Client frame: Ctrl + right click asks the server to set off the player's grenades and mines.</summary>
    public static void ClientTick()
    {
        bool rmb = GridNpc.RigKeyDown(0x02), ctrl = GridNpc.RigKeyDown(0x11);
        if (rmb && !_rmbWas && ctrl && World.HasCamera && !RigUi.TerminalOpen && !RigUi.WorldPosing && !RigUi.PickOn) System.Threading.Interlocked.Increment(ref _setOffAsk);
        _rmbWas = rmb;
        int n = System.Threading.Interlocked.Exchange(ref _setOff, -1);
        if (n > 0) RoboBrain.Notify($"Set off {n} of your grenades and mines");
    }

    /// <summary>Server: the grenades and mines from the ship the player pilots or the turret they control go off now (those
    /// whose ship isn't known after a load too). Nothing happens unless they control one.</summary>
    static void SetOffAll(Session s)
    {
        var player = GridNpc.PlayerCharacter(s);
        if (player == null) return;
        var ctl = new HashSet<Entity>();
        foreach (var seat in s.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable.SeatComponent>())
            if (seat.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable.SeatComponent>()?.Pilot == player &&
                seat.TryGet<CubeBlockComponent>()?.Grid?.Entity is { } g) ctl.Add(g.GetTopLevelParent() ?? g);
        foreach (var t in s.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons.AutoTargetingComponent>())
        {
            if (t == null || t.Components.IsDefault) continue;
            foreach (var c in t.Components)
                if (c is Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons.AutoTargetingComponent at && at.IsControlling) ctl.Add(t.GetTopLevelParent() ?? t);
        }
        if (ctl.Count == 0) return;
        int n = 0;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var gr = Live[i];
            if (!Alive(gr.E) || gr.Fuse == null) { Drop(i); continue; }
            bool ours = gr.Own == null;
            if (!ours) foreach (var o in gr.Own) if (o != null && ctl.Contains(o.GetTopLevelParent() ?? o)) { ours = true; break; }
            if (!ours) continue;
            try { GoOffNow(gr.Fuse); n++; }
            catch (Exception e) { Fail("setting one off", e); }
            Drop(i);
        }
        System.Threading.Volatile.Write(ref _setOff, n);
        if (n > 0 && !_setOffTold) { _setOffTold = true; ModLog.Write($"grenade weapons: Ctrl + right click set off {n} grenade(s)/mine(s) from the ship or turret the player controls"); }
    }

    static void Drop(int i) { var g = Live[i]; if (g.E != null) Ours.Remove(g.E.DEntity); Live.RemoveAt(i); }

    static bool _mineDueLogged;

    static void Fail(string where, Exception e) { if (_errors++ < 10) ModLog.Error("grenade weapons: " + where, e); }

    /// <summary>After a load: the armed grenades whose fuse starts later (never a throw's: its fuse starts as it leaves the
    /// hand) are ours, watched again (the ship that dropped a mine isn't known any more: any grid sets it off).</summary>
    static void Adopt(Session s, DateTime now)
    {
        int n = 0;
        try
        {
            foreach (var e in s.GetEntitiesOfType<ThrowableFuseComponent>())
            {
                var f = e?.TryGet<ThrowableFuseComponent>();
                if (f == null || !(f.ReleaseTime is DateTime at) || at <= now + TimeSpan.FromSeconds(1)) continue;
                long mark = at.Ticks % TimeSpan.TicksPerSecond;
                bool mine = mark == MineMark || (mark != LaunchMark && at - now > Flight + TimeSpan.FromSeconds(5));
                // (a mine saved with a longer life than mines have now goes off within theirs from the load)
                Live.Add(new Grenade { E = e, Fuse = f, Mine = mine, Due = mine ? (at < now + MineLife ? at : now + MineLife) : DateTime.MaxValue });
                Ours.Add(e.DEntity); n++;
            }
        }
        catch (Exception e) { Fail("finding the grenades of a loaded world", e); }
        if (n > 0) ModLog.Write($"grenade weapons: {n} launched grenade(s) and mine(s) found in the world, watched again");
    }

    // ---------------------------------------------------------------- a shot
    static void Fire(Session s, Shot shot, DateTime now)
    {
        var src = shot.Source;
        if (src?.Scene == null) return;
        var block = BlockOf(src);
        var top = src.GetTopLevelParent() ?? src;
        var muzzle = src.Data.GetWorldTransform() * shot.Offset;   // (as the game places a flying round)
        var fwd = muzzle.Orientation.GetForward();
        bool mine = shot.Round.Guid == MineRound;
        var at = muzzle.Position + (Vector3D)(fwd * 0.3f);   // (clear of the barrel)
        Vector3 inherited = Vector3.Zero;
        try
        {
            if (top.Data.TryGet<RigidBodyData>(out var rb) && top.Data.TryGet<RigidBodyMassProperties>(out var mp))
                inherited = rb.GetLinearVelocityAtPoint(in mp, top.Data.GetWorldTransform(), in at);
        }
        catch { }
        var gravity = GravityField.At(s, at);
        var group = GroupFor(s, top);
        var own = ShipOf(top);
        // (the Mine Layer: a shotgun of mines, the whole cluster every shot; the frags it can find past the one the shot
        // took, in its magazine and what its conveyors reach, are used up for it)
        int count = 1;
        if (mine)
        {
            int took = TakeFrags(InventoryOf(src, block), ClusterSize - 1);
            count = ClusterSize;
            if (!_clusterLogged) { _clusterLogged = true; ModLog.Write($"grenade weapons: a Mine Layer's shot drops {ClusterSize} mines in a spread (it used {took} more frag(s) for them from its inventory and conveyors)"); }
        }
        int made = 0;
        for (int k = 0; k < count; k++)
        {
            var v = inherited + fwd * shot.Round.Velocity;
            if (mine) v = inherited + Cone(fwd, 0.45f) * (shot.Round.Velocity * (0.7f + 0.6f * Random.Shared.NextSingle()));   // (a spread up to 26 degrees off the barrel)
            var rot = _tool.GetReleaseOrientation(muzzle.Orientation, Random.Shared);
            var e = Spawn(s, new WorldTransform(at, rot), v, _tool.GetSpin(rot, Random.Shared), gravity, Marked(now + (mine ? MineLife : Flight), mine ? MineMark : LaunchMark), group);
            if (e == null) continue;
            var fuse = e.TryGet<ThrowableFuseComponent>();
            if (fuse == null) continue;
            Live.Add(new Grenade { E = e, Fuse = fuse, Own = own, Mine = mine, Due = mine ? now + MineLife : DateTime.MaxValue });
            Ours.Add(e.DEntity); made++;
            if (!mine && made == 1 && Features.On(Features.ProjectileCamera)) ProjectileCam.Thrown(e, block ?? src);   // (Ctrl + fire: the shot camera follows the launcher's grenade; a dropped mine only floats)
        }
        if (mine && !_mineLogged && made > 0) { _mineLogged = true; ModLog.Write($"grenade weapons: a Mine Layer dropped {made} mine(s) (frag grenades: they go off when another grid or a character touches them)"); }
        if (!mine && !_launchLogged && made > 0) { _launchLogged = true; ModLog.Write($"grenade weapons: a Grenade Launcher Turret threw a frag grenade at {shot.Round.Velocity:0} m/s (its fuse starts when it touches something, or after 120 s)"); }
    }

    /// <summary>A time with its fraction of a second set to a mark (at most a second earlier).</summary>
    static DateTime Marked(DateTime t, long mark) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond + mark, t.Kind);

    /// <summary>The grids of the ship a grid is part of (the grid itself, and those joined to it by rotors, hinges, pistons and
    /// connectors), kept for 5 s.</summary>
    static HashSet<Entity> ShipOf(Entity top)
    {
        if (top == null) return null;
        long ms = Environment.TickCount64;
        if (Ships.TryGetValue(top, out var had) && ms - had.At < 5000) return had.Grids;
        var set = new HashSet<Entity> { top };
        try { foreach (var g in ShipWarp.Assembly(top)) if (g != null) set.Add(g.GetTopLevelParent() ?? g); }
        catch (Exception e) { Fail("the ship's grids", e); }
        if (Ships.Count > 256) Ships.Clear();
        Ships[top] = (set, ms);
        return set;
    }

    /// <summary>A frag grenade thrown as the game's throw spawns one: armed, its fuse set to start at releaseTime.</summary>
    static Entity Spawn(Session s, in WorldTransform at, Vector3 velocity, Vector3 spin, Vector3 gravity, DateTime releaseTime, GroupCollisionFilterData? group)
    {
        var ob = _floating.GetOB(new ItemStack(_frag, FixedPoint.One));
        int fuse = ob.TryGetIndexOf<ThrowableFuseComponent>();
        if (fuse == -1) return null;
        ob.ObjectBuilders[fuse] = new ThrowableFuseComponentObjectBuilder { ReleaseTime = releaseTime };
        ob.OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform = at;
        var data = default(Keen.VRage.DCS.Builders.DEntityBuilder);
        if (group is { } g) data.Set(g);   // (read as its body is made: in its group from its first step)
        var spawner = s.TryGet<IEntitySpawner>();
        if (spawner == null) return null;
        var e = spawner.SpawnEntity(ob, data);
        if (e == null) return null;
        var d = e.Data;
        ref RigidBodyData rb = ref d.GetWritePtr<RigidBodyData>();
        rb.LinearVelocity = velocity;
        rb.AngularVelocity = spin;
        if (gravity != Vector3.Zero)
        {
            d.Set(new GravityEffectData { GravitySum = gravity });
            d.Set(new CustomGravity { Value = gravity });
        }
        return e;
    }

    /// <summary>The grenades of one ship never meet each other: all in a collision group of their own, none colliding with
    /// another of it (the game's own way for a wheel's parts). The ship itself isn't touched: they may bump it, but never
    /// go off from it.</summary>
    static GroupCollisionFilterData? GroupFor(Session s, Entity top)
    {
        try
        {
            if (top == null) return null;
            if (!Groups.TryGetValue(top, out int id))
            {
                var physics = s.TryGet<IPhysics>();
                if (physics == null) return null;
                if (Groups.Count > 256) Groups.Clear();
                Groups[top] = id = physics.AllocateCollisionSystemGroupId();
            }
            return new GroupCollisionFilterData { SystemGroupId = id, SubsystemId = 1, SubsystemNotToCollideWith = 1 };
        }
        catch (Exception e) { Fail("a collision group", e); return null; }
    }

    /// <summary>The block a weapon is (its own entity, or the block over a turret's moving part).</summary>
    static Entity BlockOf(Entity e)
    {
        if (e == null) return null;
        if (e.TryGet<CubeBlockComponent>() != null) return e;
        foreach (var p in e.GetParentsSequence())
            if (p != null && p.TryGet<CubeBlockComponent>() != null) return p;
        return null;
    }

    /// <summary>A direction within a cone (half its angle, radians) round f, spread evenly over its face.</summary>
    static Vector3 Cone(Vector3 f, float half)
    {
        var any = MathF.Abs(f.Y) < 0.9f ? Vector3.Up : Vector3.Right;
        var u = Vector3.Normalize(Vector3.Cross(f, any)); var w = Vector3.Cross(f, u);
        float phi = Random.Shared.NextSingle() * MathF.Tau, th = half * MathF.Sqrt(Random.Shared.NextSingle());
        return Vector3.Normalize(f * MathF.Cos(th) + (u * MathF.Cos(phi) + w * MathF.Sin(phi)) * MathF.Sin(th));
    }

    /// <summary>The weapon's own inventory (its magazine's source): the one its ProjectileWeaponComponent reloads from, else the
    /// block's first.</summary>
    static InventoryComponent InventoryOf(Entity src, Entity block)
    {
        foreach (var e in new[] { src, block })
        {
            if (e == null || e.Components.IsDefault) continue;
            try { foreach (var comp in e.Components) if (comp is ProjectileWeaponComponent pw && WeaponInventory(pw) is InventoryComponent inv) return inv; }
            catch (Exception ex) { Fail("the weapon's inventory", ex); }
        }
        try { if (block != null && !block.Components.IsDefault) foreach (var comp in block.Components) if (comp is InventoryComponent ic) return ic; }
        catch { }
        return null;
    }

    /// <summary>Up to n more frags from the weapon's inventory, then from what its conveyors reach (as the weapon's own reload does).</summary>
    static int TakeFrags(InventoryComponent inv, int n)
    {
        if (inv == null || n <= 0) return 0;
        int got = (int)inv.RemoveItemByDef(_frag, n).Amount;
        if (got >= n || inv.ConveyorSystem == null) return got;
        var others = new List<InventoryComponent>();   // (gathered first: no inventory is changed while the walk runs)
        foreach (InventoryComponent o in ConveyorSystemComponent.IterateReachableInventories(inv, _frag, followEdgeDirection: false, mustContainTheItem: true)) others.Add(o);
        foreach (var o in others) { if (o == inv) continue; got += (int)o.RemoveItemByDef(_frag, n - got).Amount; if (got >= n) break; }
        return got;
    }

    // ---------------------------------------------------------------- a grenade in the world
    /// <summary>What touched it last step that sets it off (its name for the log), or null: for a mine, a grid other than
    /// the ship that dropped it, or a character (the ground, other grenades and its own ship never); for the launcher's,
    /// anything but its own ship.</summary>
    static string Touched(Session s, Grenade gr)
    {
        if (!gr.E.Data.TryGet<ContactImpulseData>(out var c)) return null;
        for (int i = 0; i < c.ImpulsesFromLastFrame.Count; i++)
        {
            var other = c.ImpulsesFromLastFrame[i].OtherBody;
            if (Ours.Contains(other)) continue;
            var e = Entity.TryGetFromDataEntity(new DEntityContext(gr.E.Scene, other));
            var top = e?.GetTopLevelParent() ?? e;
            if (gr.Own != null && top != null && gr.Own.Contains(top)) continue;   // (its own ship, any grid of it)
            if (!gr.Mine) return "something";
            if (top == null) continue;
            if (top.TryGet<CubeGridComponent>() != null) return "a grid";
            if (top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>() != null) return "a character";
        }
        return null;
    }

    /// <summary>A mine in space (no gravity where it is) slows to a stop and floats there.</summary>
    static void Float(Grenade gr)
    {
        var d = gr.E.Data;
        if (d.TryGet<GravityEffectData>(out var g) && g.GravitySum.LengthSquared() > 0.05f * 0.05f) return;
        if (!d.TryGet<RigidBodyData>(out var rb)) return;
        if (rb.LinearVelocity.LengthSquared() < 1e-4f && rb.AngularVelocity.LengthSquared() < 1e-4f) return;
        rb.LinearVelocity *= 0.96f; rb.AngularVelocity *= 0.95f;
        d.Set(rb);
    }

    /// <summary>First touch: its 3 s count starts now (a save meanwhile keeps the rest of it).</summary>
    static void StartFuse(ThrowableFuseComponent f, DateTime now)
    {
        FuseTimer(f)?.Dispose();
        Release(f) = now;
        var goOff = (Action)Delegate.CreateDelegate(typeof(Action), f, GoOffM);
        FuseTimer(f) = Timer(f).InvokeOnce(FuseDef(f).Fuse, goOff);
    }

    /// <summary>Now (its old timer first: GoOff only forgets it, and a live one would call GoOff again on a gone entity).</summary>
    static void GoOffNow(ThrowableFuseComponent f)
    {
        FuseTimer(f)?.Dispose();
        FuseTimer(f) = null;
        GoOffM.Invoke(f, null);
    }

    public static void Clear()
    {
        while (Shots.TryDequeue(out _)) { }
        Live.Clear(); Ours.Clear(); Groups.Clear(); Ships.Clear(); Turrets.Clear();
        _adopted = false; _frag = null; _tool = null; _floating = null; _off = false;
    }
}

/// <summary>A grenade weapon's shot: the game's round not fired; a frag grenade thrown in its place next frame (GrenadeWeapons).
/// ShootProjectile is reached through IProjectileSystem (an interface call from the weapon's shot job): never inlined.</summary>
[Feature(Features.GrenadeWeapons)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), nameof(ProjectileSystemSessionComponent.ShootProjectile),
    new[] { typeof(ProjectileDefinition), typeof(RelativeTransform), typeof(Entity), typeof(Entity), typeof(DEntity?), typeof(RelativeTransform?), typeof(ProjectileVisualEffectOptions?) })]
static class GrenadeShotPatch
{
    static bool Prefix(ProjectileDefinition projectileDefinition, RelativeTransform offsetFromEntityTransform, Entity sourceEntity)
    {
        try
        {
            if (sourceEntity == null || projectileDefinition is not SimulatedProjectileDefinition round) return true;
            if (round.Guid != GrenadeWeapons.LauncherRound && round.Guid != GrenadeWeapons.MineRound) return true;
            GrenadeWeapons.Shots.Enqueue(new GrenadeWeapons.Shot(sourceEntity, offsetFromEntityTransform, round));
            return false;
        }
        catch { return true; }
    }
}
