using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;
using GridRobotics.Ships;

namespace GridRobotics.Game;

/// <summary>
/// Hostile ships from the player's own blueprints: an NPC Spawner named after a blueprint (its name, or "Ship: name")
/// brings that ship, owned by the game's hostile NPC identity (its turrets fight the player with the game's own
/// targeting), on a path past the spawner as the game's travelling encounters fly. A blueprint must have a cockpit,
/// thrusters and weapons. Flight is this pilot's (server): it decides each tick where the ship goes and where its nose
/// points; the hostile ships' motion job (src/HostileShips: ShipMotion) applies that to its main grid.
/// - Travelling: along its path at cruise speed; above a planet's ground it holds its height and climbs over terrain and
///   anything in its way.
/// - Engaged (the player within its weapons' reach): on a planet it circles above the player, nose on them, never below
///   its safe height; in space it circles round them at its reach, avoiding what's in its way. Its fixed guns fire while
///   its nose is on the player; its turrets aim and fire by themselves.
/// - Out of reach for 15 s: back on a path, the way it was heading. 8 km travelled without being engaged: removed.
/// - Its cockpit or every thruster lost, or its main grid gone: let go (a wreck on the game's physics).
/// </summary>
public static class HostileShips
{
    // ---- numbers (tuning.ini can change the first few) ----
    static float SpawnDistance => Tuning.F("ship_spawn_distance_m", 2000f);   // how far from the spawner it starts
    static float Cruise => Tuning.F("ship_cruise_mps", 60f);                  // its travelling speed
    static float CombatSpeed => Tuning.F("ship_combat_mps", 45f);             // its speed round the player
    static float Altitude => Tuning.F("ship_altitude_m", 250f);               // its height over a planet's ground, travelling
    static float MinAltitude => Tuning.F("ship_min_altitude_m", 80f);         // never lower than this over the ground
    static float Accel => Tuning.F("ship_accel_mps2", 15f);                   // how fast it changes its velocity
    const float MaxTurn = 1.2f;              // rad/s: its fastest turn
    const double UnengagedRemoveM = 8000;    // removed after travelling this far without being engaged
    const double FarRemoveM = 20000;         // removed this far from the player
    const double DisengageS = 15;            // the player out of reach this long: back on its way
    const float FireCone = 0.996f;           // cos(5 degrees): its fixed guns fire with the player within this of its nose
    const float DefaultRange = 800f;

    sealed class Ship
    {
        public string Name;
        public Entity Main;
        public Entity[] Grids;
        public Entity Cockpit;
        public List<ProjectileWeaponComponent> Fixed = new();
        public float Range = DefaultRange;
        public Vector3 PathDir, LastUp;
        public double Travelled, LastInRange = -1, SpawnedAt;
        public long SpawnFrame;
        public bool Ready, Engaged, Told;
        public float OrbitSign = 1;
        public Vector3 OrbitAxis;
        public ShipMotion.Want Want = new();
        // (raycasts every few ticks: their last answers)
        public float Ground = float.MaxValue, Ahead = float.MaxValue;
    }

    static readonly ConcurrentQueue<(string Blueprint, Vector3D Near, Vector3 Up, Vector3 Forward)> Requests = new();
    static readonly List<Ship> Ships = new();   // server thread
    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    static readonly Random Rng = new();
    static long _frame;
    static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>The player's saved blueprints (the game's own folder).</summary>
    static string BlueprintsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "AppData", "Blueprints");

    static string Key(string s) => Regex.Replace(s ?? "", @"[\s_\-]", "").ToLowerInvariant();

    /// <summary>The player's saved blueprints' names (the NPC Spawner's menu).</summary>
    public static string[] BlueprintNames()
    {
        try
        {
            if (!Directory.Exists(BlueprintsDir)) return Array.Empty<string>();
            return Directory.GetDirectories(BlueprintsDir)
                .Where(d => File.Exists(Path.Combine(d, "grid.json.vrb")) || File.Exists(Path.Combine(d, "snapshot.vrb")))
                .Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) { ModLog.Error("hostile ships: listing the blueprints", e); return Array.Empty<string>(); }
    }

    /// <summary>The folder of the player's blueprint with this name (spaces, dashes, underscores and case aside), or null.</summary>
    public static string FindBlueprint(string name)
    {
        try
        {
            if (!Directory.Exists(BlueprintsDir)) return null;
            var k = Key(name);
            foreach (var d in Directory.GetDirectories(BlueprintsDir))
                if (Key(Path.GetFileName(d)) == k && (File.Exists(Path.Combine(d, "grid.json.vrb")) || File.Exists(Path.Combine(d, "snapshot.vrb"))))
                    return d;
        }
        catch (Exception e) { ModLog.Error("hostile ships: looking for a blueprint", e); }
        return null;
    }

    /// <summary>Any thread: a hostile ship from this blueprint, on a path past this point (where the spawner stands).</summary>
    public static void Request(string blueprint, Vector3D near, Vector3 up, Vector3 forward) => Requests.Enqueue((blueprint, near, up, forward));

    public static void Clear()
    {
        while (Requests.TryDequeue(out _)) { }
        foreach (var s in Ships) ShipMotion.Ships.TryRemove(s.Main, out _);
        Ships.Clear();
    }

    /// <summary>Server, at the start of its frame: ships asked for are spawned; every ship flown.</summary>
    internal static void ServerUpdate(Session server)
    {
        _frame++;
        while (Requests.TryDequeue(out var r))
        {
            try { Spawn(server, r.Blueprint, r.Near, r.Up, r.Forward); }
            catch (Exception e) { ModLog.Error($"hostile ships: spawning '{r.Blueprint}'", e); Tell($"Couldn't spawn the ship '{r.Blueprint}'", Hud.Kind.Error); }
        }
        for (int i = Ships.Count - 1; i >= 0; i--)
        {
            var s = Ships[i];
            try
            {
                string end = Fly(server, s);
                if (end != null) { Let(s, end); Ships.RemoveAt(i); }
            }
            catch (Exception e) { ModLog.Error("hostile ships: flying", e); Let(s, "an error"); Ships.RemoveAt(i); }
        }
    }

    static void Tell(string text, Hud.Kind kind = Hud.Kind.Info) => RoboBrain.NotifyLater(text, kind);

    // ================= spawning =================
    static object _hostile;
    static object HostileOwner => _hostile ??= AccessTools.Property(typeof(IdentitiesSessionComponent), "HostileNPCIdentity").GetValue(null);

    static void Spawn(Session server, string blueprint, Vector3D near, Vector3 spawnerUp, Vector3 spawnerForward)
    {
        var dir = FindBlueprint(blueprint);
        if (dir == null) { Tell($"No blueprint named '{blueprint}'", Hud.Kind.Error); return; }
        var spawner = server.TryGet<IEntitySpawner>();
        if (spawner == null) return;
        var (ver, build) = BundleStore.CurrentGameVersion();
        var store = BundleStore.LoadFrom(dir, ver, build);
        if (store == null) { Tell($"The blueprint '{blueprint}' couldn't be read", Hud.Kind.Error); return; }
        var bundle = store.Read();
        // the game's hostile NPCs' own identity owns it all: its turrets fight the player with the game's targeting
        var owner = (IdentityId)HostileOwner;
        foreach (var ob in bundle.Builders)
            if (ob != null && ob.Has<OwnershipComponent>()) ob.OB<OwnershipComponent, OwnershipObjectBuilder>().Owner = owner;
        var roots = bundle.RootBuilders;
        if (roots.Length == 0) { Tell($"The blueprint '{blueprint}' has no grid", Hud.Kind.Error); return; }

        // its path: a line past the spawner, level with the ground on a planet; it starts SpawnDistance before the spawner
        var g = GravityAt(server, near);
        bool planet = g.LengthSquared() > 0.25f;
        var up = planet ? -Vector3.Normalize(g) : spawnerUp;
        var heading = Flat(RandomDir(), up);
        var side = Vector3.Normalize(Vector3.Cross(heading, up));
        var start = near - (Vector3D)(heading * SpawnDistance) + (Vector3D)(side * (float)(Rng.NextDouble() * 400 - 200));
        if (planet)
        {
            var ground = GroundUnder(server, start, up, null);
            start = (ground ?? start) + (Vector3D)(up * Altitude);
        }
        else start += (Vector3D)(up * (float)(Rng.NextDouble() * 300 - 150));

        var baseWT = roots[0].GetWorldTransform();
        var place = new WorldTransform(start, Quaternion.CreateFromForwardUp(heading, up));
        for (int i = 0; i < roots.Length; i++)
        {
            var rel = WorldTransform.GetRelativeTransform(roots[i].GetWorldTransform(), baseWT);
            roots[i].GetWorldTransform() = new RelativeTransform((Vector3)rel.Position, rel.Orientation) * place;
            var gb = new GridBuilder(server, roots[i]);
            gb.SetMotionType(BodyArgs.Motion.Dynamic);
            gb.SetLinearVelocity(heading * Cruise);
        }
        var ents = spawner.SpawnBundle(bundle);
        var grids = ents.Where(e => e.TryGet<CubeGridComponent>() != null).ToArray();
        if (grids.Length == 0) { Tell($"The ship '{blueprint}' didn't spawn", Hud.Kind.Error); return; }
        var main = grids.OrderByDescending(gr => BlocksOf(gr).Count).First();
        try { main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(Path.GetFileName(dir) + " (hostile)"); } catch { }
        var ship = new Ship { Name = Path.GetFileName(dir), Main = main, Grids = grids, PathDir = heading, LastUp = up, SpawnedAt = Now, SpawnFrame = _frame,
                              OrbitSign = Rng.Next(2) == 0 ? 1 : -1 };
        Ships.Add(ship);
        ModLog.Write($"hostile ships: '{ship.Name}' spawned ({grids.Length} grid(s)) {(start - near).Length():0} m out, {(planet ? "over a planet" : "in space")}, heading past the spawner");
    }

    /// <summary>A few frames after it spawned: is it a warship (a cockpit, thrusters, weapons)? Its fixed guns and reach.</summary>
    static string Check(Ship s)
    {
        var blocks = s.Grids.Where(g => g.Scene != null).SelectMany(BlocksOf).ToList();
        s.Cockpit = blocks.FirstOrDefault(b => Find<SeatComponent>(b) != null);
        var thrusters = blocks.Where(b => Find<ThrusterComponent>(b) != null).ToList();
        var weapons = blocks.Select(b => (b, w: Find<ProjectileWeaponComponent>(b))).Where(x => x.w != null).ToList();
        var missing = new List<string>();
        if (s.Cockpit == null) missing.Add("a cockpit");
        if (thrusters.Count == 0) missing.Add("thrusters");
        if (weapons.Count == 0) missing.Add("weapons");
        if (missing.Count > 0) return "it has no " + string.Join(", no ", missing);
        s.Fixed = weapons.Where(x => Find<AutoTargetingComponent>(x.b) == null).Select(x => x.w).ToList();
        float reach = 0;
        foreach (var (_, w) in weapons)
            try { var r = w.LoadedProjectile?.Range ?? 0f; if (r > reach) reach = r; } catch { }
        s.Range = reach > 0 ? Math.Clamp(reach, 200f, 3000f) : DefaultRange;
        ModLog.Write($"hostile ships: '{s.Name}' is a warship: {thrusters.Count} thruster(s), {weapons.Count} weapon(s) " +
                     $"({s.Fixed.Count} fixed), reach {s.Range:0} m");
        return null;
    }

    // ================= flying =================
    /// <summary>One tick of one ship. Null while it flies on; else why it was let go.</summary>
    static string Fly(Session server, Ship s)
    {
        if (s.Main.Scene == null) return "its main grid is gone";
        if (!s.Ready)
        {
            if (_frame - s.SpawnFrame < 10) return null;   // (its blocks come into the world first)
            var why = Check(s);
            if (why != null)
            {
                Tell($"'{s.Name}' isn't a warship: {why}", Hud.Kind.Error);
                Remove(server, s);
                return why;
            }
            s.Ready = true;
            Tell($"Hostile ship inbound: '{Hud.Name(s.Name, 24)}'", Hud.Kind.Warning);
        }
        if (_frame % 30 == 0)
        {
            if (s.Cockpit == null || s.Cockpit.Scene == null || !OrbitalRelay.Working(s.Cockpit)) return "its cockpit was lost";
            if (!BlocksOf(s.Main).Any(b => Find<ThrusterComponent>(b) != null && OrbitalRelay.Working(b))) return "its thrusters were lost";
        }

        double now = Now;
        float dt = 1f / 60f;
        var wt = s.Main.Data.GetWorldTransform();
        var pos = wt.Position;
        var vel = s.Main.Data.TryGet<RigidBodyData>(out RigidBodyData rb) ? rb.LinearVelocity : Vector3.Zero;
        var g = GravityAt(server, pos);
        bool planet = g.LengthSquared() > 0.25f;
        var cwt = s.Cockpit.Data.GetWorldTransform();
        var nose = Vector3.Transform(Vector3.Forward, cwt.Orientation);
        var roof = Vector3.Transform(Vector3.Up, cwt.Orientation);
        var up = planet ? -Vector3.Normalize(g) : s.LastUp;
        s.LastUp = up;

        // the player: within its reach, it is engaged
        bool havePlayer = World.HasPlayer;
        var target = World.PlayerPos;
        double d = havePlayer ? (target - pos).Length() : double.MaxValue;
        if (d > FarRemoveM && now - s.SpawnedAt > 30) { Remove(server, s); return $"{d / 1000:0} km from the player"; }
        if (d <= s.Range)
        {
            if (!s.Engaged) { s.Engaged = true; ModLog.Write($"hostile ships: '{s.Name}' engages the player ({d:0} m)"); }
            s.LastInRange = now;
            s.Travelled = 0;
        }
        else if (s.Engaged && now - s.LastInRange > DisengageS)
        {
            s.Engaged = false;
            s.PathDir = Flat(vel.LengthSquared() > 1 ? Vector3.Normalize(vel) : nose, up);
            ModLog.Write($"hostile ships: '{s.Name}' lost the player: back on its way");
        }

        // where it wants to go, and where its nose points
        Vector3 want, face;
        float speed;
        if (s.Engaged)
        {
            speed = CombatSpeed;
            float radius = Math.Clamp(s.Range * 0.45f, 120f, 900f);
            Vector3D centre;
            Vector3 axis;
            if (planet)
            {
                axis = up;
                centre = target + (Vector3D)(up * Math.Clamp(s.Range * 0.35f, MinAltitude + 60f, 600f));   // above the player
            }
            else
            {
                if (s.OrbitAxis == Vector3.Zero) s.OrbitAxis = Vector3.Normalize(Vector3.Cross((Vector3)(pos - target), Perp((Vector3)(pos - target))));
                axis = s.OrbitAxis;
                centre = target;
            }
            var radial = (Vector3)(pos - centre);
            radial -= axis * Vector3.Dot(radial, axis);
            radial = radial.LengthSquared() > 1 ? Vector3.Normalize(radial) : Perp(axis);
            var tangent = Vector3.Normalize(Vector3.Cross(axis, radial)) * s.OrbitSign;
            var onCircle = centre + (Vector3D)(radial * radius);
            want = tangent * speed + Clamp((Vector3)(onCircle - pos) * 0.6f, speed);
            face = Vector3.Normalize((Vector3)(target - pos));   // its nose on the player: its fixed guns
        }
        else
        {
            speed = Cruise;
            // back towards its path line's height, on along it
            want = s.PathDir * speed;
            face = s.PathDir;
            if (planet && s.Ground < float.MaxValue)
                want += up * Math.Clamp((Altitude - s.Ground) * 0.5f, -15f, 25f);
        }

        // never too near the ground; climb over what lies ahead
        if (_frame % 5 == 0)
        {
            s.Ground = planet ? (float)((GroundUnder(server, pos, up, s.Grids) is { } gr) ? (pos - gr).Length() : float.MaxValue) : float.MaxValue;
            var look = want.LengthSquared() > 1 ? Vector3.Normalize(want) : nose;
            s.Ahead = Distance(server, pos, look, speed * 4f + 120f, s.Grids);
        }
        if (planet && s.Ground < MinAltitude) want += up * (MinAltitude - s.Ground) * 1.5f;
        float reachAhead = speed * 4f + 120f;
        if (s.Ahead < reachAhead)
        {
            var away = planet ? up : Perp(want.LengthSquared() > 1 ? Vector3.Normalize(want) : nose);
            want += away * speed * 1.5f * (1f - s.Ahead / reachAhead);
        }
        float maxSpeed = Math.Max(Cruise, CombatSpeed) * 1.3f;
        if (want.Length() > maxSpeed) want = Vector3.Normalize(want) * maxSpeed;
        if (!s.Engaged) s.Travelled += vel.Length() * dt;
        if (!s.Engaged && s.Travelled >= UnengagedRemoveM) { Remove(server, s); return $"travelled {UnengagedRemoveM / 1000:0} km without meeting the player"; }

        // its velocity, at most Accel's change a second; its spin, nose to face, roof to up (banked a little in a turn)
        var change = want - vel;
        float most = Accel * dt * 6f;   // (the motion job eases the rest)
        var linear = vel + (change.Length() > most ? Vector3.Normalize(change) * most : change);
        var wantRoof = planet ? Vector3.Normalize(up + Vector3.Cross(face, up) * Vector3.Dot(Vector3.Cross(nose, face), up) * 0.4f) : roof;
        var angular = Turn(nose, face, roof, wantRoof);

        s.Want.Linear = linear;
        s.Want.Angular = angular;
        s.Want.At = ShipMotion.Now;
        ShipMotion.Ships[s.Main] = s.Want;

        // its fixed guns: firing while its nose is on the player and the player is within reach
        bool fire = s.Engaged && havePlayer && d <= s.Range && Vector3.Dot(nose, Vector3.Normalize((Vector3)(target - pos))) > FireCone;
        foreach (var w in s.Fixed)
            try { if (w.Entity.Scene != null) { w.SetCanShoot(true); w.IsShooting = fire; } } catch { }
        if (fire && !s.Told) { s.Told = true; ModLog.Write($"hostile ships: '{s.Name}' fires its fixed guns"); }
        return null;
    }

    /// <summary>The spin that turns a nose to face and a roof to up (rad/s, at most MaxTurn).</summary>
    static Vector3 Turn(Vector3 nose, Vector3 face, Vector3 roof, Vector3 wantRoof)
    {
        var w = Vector3.Zero;
        float dot = Vector3.Dot(nose, face);
        var axis = Vector3.Cross(nose, face);
        if (axis.LengthSquared() < 1e-8f) axis = dot < 0 ? roof : Vector3.Zero;   // (straight behind: round its roof)
        if (axis != Vector3.Zero)
        {
            float angle = MathF.Atan2(axis.Length(), dot);
            w += Vector3.Normalize(axis) * angle * 2f;
        }
        // its roll: its roof towards wantRoof, about its nose
        var r = wantRoof - nose * Vector3.Dot(wantRoof, nose);
        if (r.LengthSquared() > 1e-6f)
        {
            r = Vector3.Normalize(r);
            float roll = MathF.Atan2(Vector3.Dot(Vector3.Cross(roof, r), nose), Vector3.Dot(roof, r));
            w += nose * roll * 1.5f;
        }
        return w.Length() > MaxTurn ? Vector3.Normalize(w) * MaxTurn : w;
    }

    static void Let(Ship s, string why)
    {
        ShipMotion.Ships.TryRemove(s.Main, out _);
        foreach (var w in s.Fixed) try { w.IsShooting = false; } catch { }
        ModLog.Write($"hostile ships: '{s.Name}' let go: {why}");
    }

    static void Remove(Session server, Ship s)
    {
        var spawner = server.TryGet<IEntitySpawner>();
        foreach (var g in s.Grids)
            try { if (g.Scene != null) spawner?.DeleteEntity(g); } catch (Exception e) { ModLog.Error("hostile ships: removing a ship", e); }
    }

    // ================= the world, read on the server =================
    static Vector3 GravityAt(Session server, Vector3D pos)
    {
        try { return server.TryGet<IGravitySystem>()?.GetGravityAtPoint(default, pos).GravitySum ?? Vector3.Zero; }
        catch { return Vector3.Zero; }
    }

    /// <summary>The ground (or anything solid) below a point, along -up, within 3 km; not the ship itself.</summary>
    static Vector3D? GroundUnder(Session server, Vector3D pos, Vector3 up, Entity[] own)
    {
        float d = Distance(server, pos + (Vector3D)(up * 2000f), -up, 5000f, own);
        return d < float.MaxValue ? pos + (Vector3D)(up * 2000f) - (Vector3D)(up * d) : null;
    }

    /// <summary>How far along a ray the first solid thing is (not the ship's own grids, not characters), or MaxValue.</summary>
    static float Distance(Session server, Vector3D from, Vector3 dir, float length, Entity[] own)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return float.MaxValue;
        try
        {
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = from, Direction = dir * length };
            physics.CastRay(hits, in args, default(CollisionPreset));
            float best = float.MaxValue;
            var scene = own != null && own.Length > 0 ? own[0].Scene : null;
            for (int i = 0; i < buffer.Count; i++)
            {
                var h = buffer[i];
                float d = (float)(h.Position - from).Length();
                if (d >= best) continue;
                if (scene != null)
                {
                    Entity e = null;
                    try { e = Entity.TryGetFromDataEntity(new DEntityContext(scene, h.Body)); } catch { }
                    var top = e?.GetTopLevelParent() ?? e;
                    if (top != null && own.Contains(top)) continue;
                }
                best = d;
            }
            return best;
        }
        catch { return float.MaxValue; }
    }

    static Vector3 Flat(Vector3 v, Vector3 up)
    {
        var f = v - up * Vector3.Dot(v, up);
        return f.LengthSquared() > 1e-6f ? Vector3.Normalize(f) : Perp(up);
    }

    static Vector3 Perp(Vector3 v)
    {
        var p = Vector3.Cross(v, MathF.Abs(v.Y) < 0.9f ? Vector3.Up : Vector3.Right);
        return p.LengthSquared() > 1e-8f ? Vector3.Normalize(p) : Vector3.Right;
    }

    static Vector3 RandomDir()
    {
        var v = new Vector3((float)(Rng.NextDouble() * 2 - 1), (float)(Rng.NextDouble() * 2 - 1), (float)(Rng.NextDouble() * 2 - 1));
        return v.LengthSquared() > 1e-4f ? Vector3.Normalize(v) : Vector3.Forward;
    }

    static Vector3 Clamp(Vector3 v, float most) => v.Length() > most ? Vector3.Normalize(v) * most : v;

    static List<Entity> BlocksOf(Entity grid) =>
        grid.TryGet<HierarchyComponent>()?.Children?.Where(c => c.TryGet<CubeBlockComponent>() != null).ToList() ?? new List<Entity>();

    static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }
}
