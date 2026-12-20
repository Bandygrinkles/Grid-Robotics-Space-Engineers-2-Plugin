using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// The salvos: when a Salvo Beacon's call arrives, the turrets in the matching block group ("Salvo Group 1", 2 or 3) on
/// the Orbital Relay's ship fire at the beacon's area for the call's seconds (fireS); the Planet Buster has every turret
/// in those groups fire everything it holds. Any turret works: its own weapon fires (its rounds, ammo, reloads, flashes
/// and sounds), each round at a point of its own within the call's radius.
///
/// Each turret is taken from its own targeting (nobody is put at its controls), turned to its point at its own speeds
/// and fires once on target, then is handed back. Turrets keep their normal range: a round whose point is past its own
/// Range is fired again (Pending) from short of its point, as the same round by the same turret, so a salvo reaches as
/// far as the relay's antenna. Explosive rounds land one at a time (RoundGap): the game's physics crashed under 30
/// craters within 15 m in 5 s. Server thread.
/// </summary>
public static class OrbitalGuns
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static double Now => Clock.Elapsed.TotalSeconds;
    static readonly Random Rng = new(7);

    const float NearBlockM = 200f;       // a line of fire blocked this close to the muzzle: the turret doesn't fire
    const float MinFallMps = 1500f;      // a round going past its own range travels on at least this fast
    const float LeadInM = 250f;          // and is fired again at most this far short of its point
    const double AlignTimeoutS = 20;     // a turret not on target by then gives up
    const double BusterMaxS = 120;       // the Planet Buster's longest fire for one turret
    const double UnlimitedS = 15;        // a turret with unlimited ammo (creative) fires the Planet Buster this long
    const float DefaultRange = 800f;     // a round with no Range of its own

    /// <summary>The world closed: forget every firing (the guns go with the world).</summary>
    public static void Clear()
    {
        Firings.Clear(); _turn = null; _nextExplosiveAt = 0;
        lock (Pending) Pending.Clear();
    }

    static AccessTools.FieldRef<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition> _weaponDefRef;
    static AccessTools.FieldRef<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition> WeaponDef => _weaponDefRef ??= AccessTools.FieldRefAccess<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition>("_definition");

    /// <summary>The rounds a turret holds: loaded in its weapon, and in its inventory (the ammo its weapon takes).</summary>
    internal static int RoundsIn(Entity block)
    {
        int n = 0;
        try
        {
            var weapon = Find<ProjectileWeaponComponent>(block);
            if (weapon == null) return 0;
            var ammo = WeaponDef(weapon).AmmoTypes;
            foreach (var inv in BlockFill.AllComponents<InventoryComponent>(block))
                foreach (var item in ammo) n += (int)(float)inv.CountItem(item);
            if (weapon.LoadedAmmoItem != null) n += block.Data.GetReadPtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>().Ammo;
        }
        catch { }
        return n;
    }

    /// <summary>A turret that never runs out (creative mode).</summary>
    static bool Unlimited(Entity block)
    {
        try { return block.Data.GetReadPtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>().HasUnlimitedAmmo; }
        catch { return false; }
    }

    // ================= firing at a beacon =================
    sealed class Firing
    {
        public OrbitalsRow Call;
        public Entity Block;
        public AutoTargetingComponent Aim;
        public ProjectileWeaponComponent Weapon;
        public DEntity Own;                  // the turret's own grid (its rounds pass through it)
        public List<Vector3D> Points;        // the call's points: each round goes to one of them, drawn at random
        public Vector3D Target;
        public int Shots, Seen;              // shots the weapon reported (its signal), shots taken in hand here
        public bool Everything, Endless;     // the Planet Buster; unlimited ammo
        public double Started, AlignedAt = -1, FireUntil;
        public ProjectileWeaponBaseComponent.ShotFiredSignal.ExternalApi OnShot;
    }

    static readonly List<Firing> Firings = new();   // server thread only

    /// <summary>A round going on past its range: fired at At from From to To, as the same round, by its turret.</summary>
    sealed record Later(double At, Entity Block, ProjectileDefinition Round, Vector3D From, Vector3D To, DEntity Own);

    static readonly List<Later> Pending = new();

    /// <summary>Client: a call's beacon came to rest: its points go to the server's turrets.</summary>
    public static void Request(OrbitalsRow call, Vector3D beacon, List<Vector3D> points) =>
        RoboBrain.ServerQueue.Enqueue(server => Start(server, call, beacon, points));

    static void Tell(string text, Hud.Kind kind = Hud.Kind.Info) => RoboBrain.NotifyLater(text, kind);

    static string Plural(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    static string Who(OrbitalsRow call) => call.Group > 0 ? $"Salvo Group {call.Group}" : "the Salvo Groups";

    static void Start(Session server, OrbitalsRow call, Vector3D beacon, List<Vector3D> points)
    {
        var turrets = OrbitalRelay.GroupBlocks(call.Group);
        if (turrets.Count == 0) { Tell($"No turrets in {Who(call)} on the relay ship", Hud.Kind.Error); return; }
        IProjectileSystem shots = null;
        try { shots = server.TryGet<IProjectileSystem>(); } catch { }
        string why = null;
        int started = 0;
        double km = double.MaxValue;
        bool everything = call.Effect == "planet_buster" || call.FireS <= 0;
        foreach (var b in turrets)
        {
            try
            {
                var aim = Find<AutoTargetingComponent>(b);
                var weapon = Find<ProjectileWeaponComponent>(b);
                if (b.Scene == null || aim == null || weapon == null || !OrbitalRelay.Working(b) || !aim.IsPowered) { why ??= "Some turrets aren't working"; continue; }
                if (Firings.Any(f => f.Block == b)) { why ??= "Some turrets are still firing"; continue; }
                bool endless = Unlimited(b);
                if (!endless && RoundsIn(b) == 0) { why ??= "Some turrets have no ammo"; continue; }
                var (_, el, origin) = Angles(b, aim, weapon, beacon);
                if (el < AimDef(aim).MinElevationRad - 0.01f) { why ??= "Some turrets can't aim there. Turn them to face it"; continue; }
                double d = (beacon - origin).Length();
                if (d > OrbitalRelay.RangeM) { why ??= $"Too far: salvos reach {OrbitalRelay.RangeM / 1000:0.#} km"; continue; }
                var round = weapon.LoadedProjectile;
                if (shots != null && round != null && Blocked(shots, round, b, origin, beacon)) { why ??= "Some turrets' line of fire is blocked"; continue; }
                var f = new Firing
                {
                    Call = call, Block = b, Aim = aim, Weapon = weapon, Points = points, Everything = everything, Endless = endless,
                    Own = b.TryGet<CubeBlockComponent>()?.Grid?.Entity?.DEntity ?? default, Started = Now,
                };
                f.Target = Pick(f);
                f.OnShot = _ => Interlocked.Increment(ref f.Shots);
                TakeOver(aim, weapon);   // (its own targeting rests; nobody is put at its controls)
                ProjectileWeaponBaseComponent.ShotFiredSignal.Subscribe(b, f.OnShot);
                Firings.Add(f);
                started++;
                km = Math.Min(km, d / 1000);
            }
            catch (Exception e) { ModLog.Error("salvo: getting a turret ready", e); }
        }
        if (started == 0)
        {
            Tell(why ?? $"No turret in {Who(call)} can fire", Hud.Kind.Warning);
            ModLog.Write($"salvo: {call.Name}: none fires ({why})");
            return;
        }
        // (two short notices: one line each)
        Tell($"{call.Name}: {Plural(started, "turret")} firing");
        Tell(everything ? $"Everything they hold, from {km:0.0} km" : $"{call.FireS:0.#} s each, from {km:0.0} km");
        if (why != null) Tell(why, Hud.Kind.Warning);
        ModLog.Write($"salvo: {call.Name}: {started} of {turrets.Count} turret(s) in {Who(call)} on '{OrbitalRelay.Ship}' fire, " +
                     $"{km:0.00} km to the beacon{(everything ? ", everything they hold" : $", {call.FireS:0.#} s each")}, radius {call.RadiusM:0} m");
    }

    /// <summary>A turret's next point: one of the call's, nudged a little so rounds don't stack.</summary>
    static Vector3D Pick(Firing f)
    {
        var p = f.Points[Rng.Next(f.Points.Count)];
        return p + new Vector3D(Rng.NextDouble() * 2 - 1, Rng.NextDouble() * 2 - 1, Rng.NextDouble() * 2 - 1);
    }

    /// <summary>The least time between two explosive rounds (s; tuning orbital_round_gap_s): they land one at a time,
    /// so the game's physics keeps up with the craters.</summary>
    static double RoundGap => Math.Clamp(Tuning.F("orbital_round_gap_s", 0.25f), 0f, 5f);
    static Firing _turn;                  // the explosive turret whose round is next (it may fire until its round goes)
    static int _turnSeen; static double _turnSince, _nextExplosiveAt;

    /// <summary>Server thread, every tick: the turrets firing for a call, and the rounds going on past their range.</summary>
    public static void ServerTick(Session server)
    {
        FirePending(server);
        if (_turn != null && (_turn.Seen > _turnSeen || Now - _turnSince > 1.0 || !Firings.Contains(_turn)))
        {
            _turn = null;
            _nextExplosiveAt = Now + RoundGap;
        }
        for (int i = Firings.Count - 1; i >= 0; i--)
        {
            var f = Firings[i];
            try
            {
                if (f.Block.Scene == null || !OrbitalRelay.Working(f.Block)) { Release(f, "A turret stopped working"); continue; }
                int shots = Volatile.Read(ref f.Shots);
                while (f.Seen < shots)   // a round went: on past its range if need be, then to the next point
                {
                    f.Seen++;
                    Fired(f);
                    f.Target = Pick(f);
                }
                if (f.AlignedAt < 0 && Now - f.Started > AlignTimeoutS) { Release(f, "A turret couldn't get on target"); continue; }
                if (f.AlignedAt >= 0)
                {
                    bool over = f.Everything
                        ? (!f.Endless && RoundsIn(f.Block) == 0 && !f.Weapon.IsReloading) || Now - f.AlignedAt > (f.Endless ? UnlimitedS : BusterMaxS)
                        : Now >= f.FireUntil;
                    if (over) { Release(f, null); continue; }
                }
                bool aligned = Turn(f);
                if (aligned && f.AlignedAt < 0) { f.AlignedAt = Now; f.FireUntil = Now + f.Call.FireS; }
                f.Weapon.SetCanShoot(true);
                bool may = aligned && f.AlignedAt >= 0;
                if (may && Explosive(f.Weapon.LoadedProjectile))
                {
                    if (_turn == null && Now >= _nextExplosiveAt) { _turn = f; _turnSeen = f.Seen; _turnSince = Now; }
                    may = _turn == f;
                }
                f.Weapon.IsShooting = may;   // (its own weapon: ammo, reloads, effects, the round)
            }
            catch (Exception e) { ModLog.Error("salvo: firing", e); Release(f, null); }
        }
    }

    static bool Explosive(ProjectileDefinition round) => round is SimulatedProjectileDefinition sim && sim.ExplosionDefinition != null;

    /// <summary>A round left the turret: past its own range, it goes on from short of its point (Pending).</summary>
    static void Fired(Firing f)
    {
        var round = f.Weapon.LoadedProjectile;
        if (round == null) return;
        var (_, _, muzzle) = Angles(f.Block, f.Aim, f.Weapon, f.Target);
        double d = (f.Target - muzzle).Length();
        float range = round.Range > 0 ? round.Range : DefaultRange;
        if (d <= range * 0.98) return;
        var dir = Vector3D.Normalize(f.Target - muzzle);
        double lead = Math.Min(range * 0.5, LeadInM);
        var from = f.Target - dir * lead;
        float speed = MathF.Max(round is SimulatedProjectileDefinition sim ? sim.Velocity : 0f, MinFallMps);
        lock (Pending) Pending.Add(new Later(Now + (from - muzzle).Length() / speed, f.Block, round, from, f.Target, f.Own));
        Once("reach", $"salvo: a round went past its range ({range:0} m) to its point {d:0} m away: fired on from {lead:0} m short of it");
    }

    /// <summary>The rounds going on past their range, each fired as its time comes (as the same round, by its turret).</summary>
    static void FirePending(Session server)
    {
        lock (Pending)
        {
            if (Pending.Count == 0) return;
            IProjectileSystem system = null;
            try { system = server.TryGet<IProjectileSystem>(); } catch { }
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                var p = Pending[i];
                if (p.At > Now) continue;
                Pending.RemoveAt(i);
                if (system == null || p.Block.Scene == null) continue;
                try
                {
                    var dir = (Vector3)Vector3D.Normalize(p.To - p.From);
                    var shot = new WorldTransform(p.From, Quaternion.CreateFromForwardUp(dir, MathF.Abs(dir.Y) < 0.95f ? Vector3.Up : Vector3.Right));
                    system.ShootProjectile(p.Round, Relative(p.Block.Data.GetWorldTransform(), shot), p.Block, p.Own);
                }
                catch (Exception e) { ModLog.Error("salvo: a round past its range", e); }
            }
        }
    }

    /// <summary>A world transform in another's frame.</summary>
    static RelativeTransform Relative(WorldTransform of, WorldTransform world)
    {
        var inv = Quaternion.Inverse(of.Orientation);
        return new RelativeTransform((Vector3)Vector3D.Transform(world.Position - of.Position, inv), inv * world.Orientation);
    }

    static readonly HashSet<string> Logged = new();
    static void Once(string key, string line) { if (Logged.Add(key)) ModLog.Write(line); }

    // the game's turret targeting, driven as its direct control drives it (its own fields and rotation update)
    static AccessTools.FieldRef<AutoTargetingComponent, float> _curAzRef;
    static AccessTools.FieldRef<AutoTargetingComponent, float> CurAz => _curAzRef ??= AccessTools.FieldRefAccess<AutoTargetingComponent, float>("_currentAzimuth");
    static AccessTools.FieldRef<AutoTargetingComponent, float> _curElRef;
    static AccessTools.FieldRef<AutoTargetingComponent, float> CurEl => _curElRef ??= AccessTools.FieldRefAccess<AutoTargetingComponent, float>("_currentElevation");
    static AccessTools.FieldRef<AutoTargetingComponent, AutoTargetingDefinition> _aimDefRef;
    static AccessTools.FieldRef<AutoTargetingComponent, AutoTargetingDefinition> AimDef => _aimDefRef ??= AccessTools.FieldRefAccess<AutoTargetingComponent, AutoTargetingDefinition>("_definition");
    static MethodInfo _updateRotationRef;
    static MethodInfo UpdateRotation => _updateRotationRef ??= AccessTools.Method(typeof(AutoTargetingComponent), "UpdateRotation");
    static MethodInfo _untargetRef;
    static MethodInfo Untarget => _untargetRef ??= AccessTools.Method(typeof(AutoTargetingComponent), "Untarget");
    // its direct-control state (a private tag: while it is set the turret's own aiming, idle turning and picking of
    // targets rest), set without the signals SetControl(true) sends: those tell the game the turret is controlled, and
    // the game then puts its owner, the player, at its controls, frozen in the turret's view while it fires
    static readonly Type DirectControlTag = typeof(AutoTargetingComponent).GetNestedType("DirectControlTag", BindingFlags.NonPublic);
    static MethodInfo _setTag, _removeTag;

    static MethodInfo TagMethod(string name, int args) =>
        typeof(AutoTargetingComponent).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .First(m => m.Name == name && m.IsGenericMethodDefinition && m.GetParameters().Length == args)
            .MakeGenericMethod(DirectControlTag);

    /// <summary>Takes the turret from its own targeting, as SetControl(true) does (its target dropped, its weapon
    /// allowed to fire, the direct-control tag set), but quietly: nobody is put at its controls.</summary>
    internal static void TakeOver(AutoTargetingComponent aim, ProjectileWeaponComponent weapon)
    {
        Untarget.Invoke(aim, new object[] { true });
        weapon.SetConstantShooting(false);
        weapon.SetCanShoot(true);
        _setTag ??= TagMethod("SetData", 1);
        _setTag.Invoke(aim, new[] { Activator.CreateInstance(DirectControlTag) });
    }

    /// <summary>Gives the turret back to its own targeting (as SetControl(false) does, quietly).</summary>
    internal static void HandBack(AutoTargetingComponent aim, ProjectileWeaponComponent weapon)
    {
        weapon.IsShooting = false;
        weapon.SetCanShoot(false);
        _removeTag ??= TagMethod("TryRemoveData", 0);
        _removeTag.Invoke(aim, null);
    }

    /// <summary>Turns the turret a tick's worth towards its point, as the game's turret turns (its speeds, its limits,
    /// its rotation update, which also turns it on the clients); true once it points there.</summary>
    static bool Turn(Firing f)
    {
        var def = AimDef(f.Aim);
        var (az, el, _) = Angles(f.Block, f.Aim, f.Weapon, f.Target);
        el = Math.Clamp(el, def.MinElevationRad, def.MaxElevationRad);
        ref float curAz = ref CurAz(f.Aim);
        ref float curEl = ref CurEl(f.Aim);
        curAz = MoveTowards(curAz, az, def.AzimuthSpeedRad / 60f);
        curEl = MoveTowards(curEl, el, def.ElevationSpeedRad / 60f);
        UpdateRotation.Invoke(f.Aim, null);
        // (on target within about 0.06°; once firing, a little looser, so it keeps firing while it follows its points)
        float tol = f.AlignedAt >= 0 ? 0.004f : 0.001f;
        return Math.Abs(Shortest(curAz, az)) < tol && Math.Abs(curEl - el) < tol;
    }

    /// <summary>The turret's azimuth and elevation to a point, as the game's turret works them out (from where its shot
    /// leaves, in the block's own frame), and where its shot leaves.</summary>
    static (float Az, float El, Vector3D Origin) Angles(Entity block, AutoTargetingComponent aim, ProjectileWeaponComponent weapon, Vector3D target)
    {
        var wt = block.Data.GetWorldTransform();
        var origin = wt.Position + (Vector3D)Vector3.Transform(weapon.GetProjectileTransform().Position, wt.Orientation);
        var v = (Vector3)Vector3D.Transform(target - origin, Quaternion.Inverse(wt.Orientation));
        float az = MathF.Atan2(v.X, v.Z) + AimDef(aim).AzimuthRotationOffsetRad;
        float el = MathF.Atan2(v.Y, MathF.Sqrt(v.X * v.X + v.Z * v.Z));
        return (az, el, origin);
    }

    /// <summary>Is the line of fire blocked close to the turret (its own ship, a mountain)? The game's own test of where a
    /// shot stops, ignoring the turret's own grid where the shot leaves it.</summary>
    static bool Blocked(IProjectileSystem shots, ProjectileDefinition proj, Entity block, Vector3D origin, Vector3D target)
    {
        try
        {
            var grid = block.TryGet<CubeBlockComponent>()?.Grid;
            if (grid == null) return false;
            var dir = Vector3D.Normalize(target - origin);
            var shot = block.Data.GetWorldTransform();
            shot.Position = origin;
            shot.Orientation = Quaternion.CreateFromForwardUp((Vector3)dir, (Vector3)Vector3D.CalculatePerpendicularVector(in dir));
            if (!shots.TryGetShotHit(proj, shot, grid.DEntity, out var hit, out _)) return false;
            double h = (hit - origin).Length();
            return h < Math.Min(NearBlockM, (target - origin).Length() - 25);
        }
        catch (Exception e) { ModLog.Error("salvo: line of fire", e); return false; }
    }

    static void Release(Firing f, string why)
    {
        Firings.Remove(f);
        try { ProjectileWeaponBaseComponent.ShotFiredSignal.Unsubscribe(f.Block, f.OnShot); } catch { }
        try { HandBack(f.Aim, f.Weapon); } catch (Exception e) { ModLog.Error("salvo: handing back", e); }   // (back to its own targeting)
        ModLog.Write($"salvo: {f.Call.Name}: a turret fired {Plural(f.Seen, "round")}{(why != null ? "; " + why : "")}");
        if (why != null) Tell(why, Hud.Kind.Warning);
    }

    static float MoveTowards(float current, float target, float maxDelta)
    {
        float d = Shortest(current, target);
        return Math.Abs(d) <= maxDelta ? target : current + Math.Sign(d) * maxDelta;
    }

    static float Shortest(float current, float target)
    {
        float d = target - current;
        while (d > MathF.PI) d -= MathF.PI * 2;
        while (d < -MathF.PI) d += MathF.PI * 2;
        return d;
    }

    static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }
}
