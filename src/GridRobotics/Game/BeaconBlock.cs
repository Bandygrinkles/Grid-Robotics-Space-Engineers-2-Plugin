using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Physics;
using Keen.VRage.Physics.BreakHandler;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The thrown orbital beacon as a real Space Engineers 2 block: the mod's beacon light (Mod SDK content,
/// sdkmod/GridRobotics/Assets/Beacon: the game's Interior Light with a 0.5 m cube model, a small light on each face) on a
/// one-block dynamic grid.
/// It leaves the hand with the throw's velocity and from then on it is the game's physics that moves it, like anything
/// else dropped or thrown: it falls, bounces, tumbles and comes to rest, and landing can't break it (MakeSafe). Its
/// lights are lit in the orbital's colour, as bright as the game's small Spotlight's. At rest on the ground (terrain,
/// not a grid) it rises onto the ground as the game draws it and holds there (Rise). All engine work runs on the
/// simulation thread at the start of its frame.
/// </summary>
public static class BeaconBlock
{
    /// <summary>The bulb's server prefab (tools/beacon/make_beacon_mod.py, ServerPrefab).</summary>
    static readonly Guid Prefab = new("27fd8df8-860d-4a17-b1e1-d9e38bba86b6");
    /// <summary>How bright it shines when its beacon's row (the projectiles sheet: lightBrightness) doesn't say: the
    /// game's small Spotlight's top (make_beacon_mod.py gives its light the Spotlight's brightness range and falloff range;
    /// the Interior Light's goes to 100).</summary>
    const float Brightness = 400f;
    /// <summary>
    /// How far a beacon at rest on the ground rises (m; tuning beacon_ground_lift_m). The game draws its terrain with
    /// tessellation, its detail up to 0.2 m above or below the ground's physical surface within 30 to 40 m of the camera
    /// (TriplanarSettings.Default: offset -0.2, range 0.4), and the beacon lies on the physical surface, so on sand it
    /// looked half sunk into the ripples. Raised this far it sits on the drawn ripples' crests, as a real object on
    /// rippled sand would. Only on terrain: on a grid (a ship's deck) the drawn surface is the physical one.
    /// </summary>
    static float GroundLift => Math.Clamp(Tuning.F("beacon_ground_lift_m", 0.18f), 0f, 0.5f);
    /// <summary>Seconds the rise takes.</summary>
    const double RiseTime = 0.4;
    /// <summary>
    /// Hitting anything slower than this can't break the bulb (m/s): the game's own impact safe speed, the one that keeps
    /// a car's wheels whole (WheelSafeSpeedConfiguration: 50). Landing at a throw's speed broke a bulb's half off, or all
    /// of it, and the game's work breaking it stuttered; a fall of over 120 m still breaks it, and shots and explosions
    /// hurt it as they hurt the game's light.
    /// </summary>
    const float SafeSpeed = 50f;

    public sealed class Handle
    {
        public volatile bool Spawned, Failed, Lost, Settled;
        internal Entity Grid, Block;
        internal volatile bool RemoveWanted;
        internal Vector3D Last; internal long LastTicks, StillSince = -1, Born;
        internal bool UnlitLogged, Safe, SafeFailLogged;
        internal bool Rising; internal long RiseStart; internal WorldTransform RiseFrom; internal Vector3 RiseUp; internal float RiseBy;
        /// <summary>Where the beacon is now (written by the simulation).</summary>
        public Vector3D Position;
        /// <summary>Where it came to rest on the ground's physical surface (before it rose; written once Settled).</summary>
        public Vector3D RestPosition;
        public void Remove() => RemoveWanted = true;
    }

    static readonly ConcurrentQueue<(Handle h, Vector3D pos, Vector3 vel, Vector3 up, ColorSRGB color, float brightness)> ToSpawn = new();
    static readonly List<Handle> Live = new();   // simulation thread
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static bool _logged, _loggedFail, _loggedSafe;

    /// <summary>Client frame: throw a beacon from pos with velocity vel, lit in color, this bright.</summary>
    public static Handle Throw(Vector3D pos, Vector3 vel, Vector3 up, ColorSRGB color, float brightness = Brightness)
    {
        var h = new Handle { Position = pos };
        ToSpawn.Enqueue((h, pos, vel, up, color, brightness));
        return h;
    }

    /// <summary>Simulation tick, at the start of the frame.</summary>
    internal static void ServerUpdate(Session server)
    {
        while (ToSpawn.TryDequeue(out var job)) { Spawn(server, job.h, job.pos, job.vel, job.up, job.color, job.brightness); Live.Add(job.h); }
        long now = Clock.ElapsedTicks;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var h = Live[i];
            if (h.Failed) { Live.RemoveAt(i); continue; }
            if (h.RemoveWanted) { Delete(server, h); Live.RemoveAt(i); continue; }
            if (!h.Spawned || h.Lost) continue;
            try
            {
                if (h.Block == null || h.Block.Scene == null) { h.Lost = true; ModLog.Write("beacon block destroyed"); continue; }
                // being taken apart (broken: it hit something too hard): lost, read no further
                if (!Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(h.Block)) { h.Lost = true; ModLog.Write("beacon block lost (broken)"); continue; }
                if (!h.Safe) MakeSafe(h);
                var p = h.Block.Data.GetWorldTransform().Position;
                h.Position = p;
                // lit, as far as it still can be: a damaged bulb still marks the spot, lit or not
                try { KeepLit(h); }
                catch (Exception e) { if (!h.UnlitLogged) { h.UnlitLogged = true; ModLog.Write($"beacon: can't keep it lit ({e.GetType().Name}); it still marks the spot"); } }
                // Down: it sticks where it first touches the ground or a grid, stood upright on it (one slid 10 s down a
                // slope and broke)
                if (!h.Settled && (now - h.Born) / (double)Stopwatch.Frequency > 0.15 && TouchDown(server, h, p, out var ground, out var on))
                {
                    Stick(server, h, ground, on);
                    continue;
                }
                // At rest: the game's physics has stopped it (under 0.3 m/s for half a second), or 12 s have passed.
                double dt = (now - h.LastTicks) / (double)Stopwatch.Frequency;
                if (dt > 0.05)
                {
                    double speed = (p - h.Last).Length() / dt;
                    h.Last = p; h.LastTicks = now;
                    if (speed < 0.3) { if (h.StillSince < 0) h.StillSince = now; }
                    else h.StillSince = -1;
                    bool still = h.StillSince >= 0 && (now - h.StillSince) / (double)Stopwatch.Frequency > 0.5;
                    if (!h.Settled && (still || (now - h.Born) / (double)Stopwatch.Frequency > 12))
                    {
                        h.RestPosition = p;
                        h.Settled = true;
                        StartRise(server, h);
                    }
                }
                if (h.Rising) Rise(h, now);
            }
            catch (Exception e)
            {
                // (its block being broken by the game: it never came back in a second of trying, every time it was
                // logged; and an error a frame for that second cost the server about 1.3 s, lost at once)
                h.Lost = true;
                ModLog.Write($"beacon block lost (its block can't be read: {e.GetType().Name}: {e.Message})");
            }
        }
    }

    static void Spawn(Session server, Handle h, Vector3D pos, Vector3 vel, Vector3 up, ColorSRGB color, float brightness)
    {
        try
        {
            var defs = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;
            if (!defs.TryGetDefinition<PrefabDefinition>(Prefab, out var prefab))
                throw new InvalidOperationException("beacon block (Mod SDK content, Assets/Beacon) not loaded");
            var builder = new GridBuilder(server);
            var owner = server.TryGet<IPlayerIdentityProvider>()?.GetPlayerIdentityIds().FirstOrDefault() ?? default;
            builder.SetOwner(owner);
            builder.SetMotionType(BodyArgs.Motion.Dynamic);
            builder.SetDampeners(false);
            var fwd = vel.LengthSquared() > 1e-4f ? Vector3.Normalize(vel) : Vector3.Cross(up, Vector3.Right);
            builder.SetTransform(World.Stand(pos, fwd, up));
            builder.SetLinearVelocity(vel);
            builder.SetAngularVelocity(Vector3.Cross(up, fwd) * 4f);   // a little spin off the fingers
            builder.AddBlock(Vector3I.Zero, IntegerOrientation.Identity, prefab);
            h.Grid = builder.BuildOne();
            if (h.Grid == null) throw new InvalidOperationException("grid builder returned nothing");
            h.Block = h.Grid.TryGet<HierarchyComponent>()?.Children?.FirstOrDefault();
            h.Last = pos; h.Born = h.LastTicks = Clock.ElapsedTicks;
            h.Spawned = true;
            MakeSafe(h);   // before it can touch anything (if the new grid won't take it yet, the next frame tries again)

            // light it in the orbital's colour, brighter than the light's own top setting (that only bounds its control
            // panel's slider; the game syncs both to every client)
            int lit = 0;
            foreach (var l in Components<LightComponent>(h.Block))
            {
                l.LightColor = new ColorLinear(Lin(color.R), Lin(color.G), Lin(color.B));
                l.LightBrightness = brightness;
                lit++;
            }
            var power = Components<PowerableBlockComponent>(h.Block).FirstOrDefault();
            if (!_logged)
            {
                _logged = true;
                var block = h.Block?.TryGet<CubeBlockComponent>()?.Definition;
                ModLog.Write($"beacon: bulb light block thrown on a dynamic grid ({lit} light(s) lit; power: enabled={power?.Enabled} supplied={power?.Supplied} needs={power?.Definition.ConsumedResource.HasValue}; {block?.Mass:0.0} kg, {block?.MaxHealth:0} health)");
            }
            KeepLit(h);
        }
        catch (Exception e)
        {
            h.Failed = true;
            if (!_loggedFail) { _loggedFail = true; ModLog.Error("beacon block", e); }
        }
    }

    /// <summary>
    /// The game's impact safe speed on the beacon's grid (its AsymmetricDestructionData, as the game's wheel component
    /// writes on a car on its wheels): in a collision slower than SafeSpeed with anything (every layer), the game's break
    /// handler takes no impulse as breaking the bulb (its group's breaking impulse goes to infinity), nor what it hits.
    /// Collisions are the only thing it changes: shots and explosions damage it as before.
    /// </summary>
    static void MakeSafe(Handle h)
    {
        try
        {
            var every = EntityLayerFilter.GetSanitized(EntityLayerFilter.Empty);   // (an empty filter sanitises to every layer)
            h.Grid.Data.Set(new AsymmetricDestructionData
            {
                SafeVelocity = SafeSpeed,
                LayersEntityInvulnerableTo = every,
                LayersInvulnerableFromEntity = every,
            });
            h.Safe = true;
            if (!_loggedSafe) { _loggedSafe = true; ModLog.Write($"beacon: hitting anything under {SafeSpeed:0} m/s can't break it (the game's impact safe speed, as on a car's wheels)"); }
        }
        catch (Exception e)
        {
            if (!h.SafeFailLogged) { h.SafeFailLogged = true; ModLog.Write($"beacon: can't give it the impact safe speed yet ({e.GetType().Name}: {e.Message}); trying again"); }
        }
    }

    /// <summary>
    /// At rest: on the ground (terrain), it is fixed where it lies (the game's own switch of a grid to a station, so
    /// nothing moves it before its call arrives and takes it away) and rises GroundLift onto the ground as the game draws
    /// it, over RiseTime. On a grid, or on nothing found below, it stays as it lies.
    /// </summary>
    static void StartRise(Session server, Handle h)
    {
        try
        {
            float lift = GroundLift;
            if (lift <= 0) return;
            var wt = h.Grid.Data.GetWorldTransform();
            var up = UpAt(server, wt.Position);
            var under = Under(server, h, wt.Position, up);
            if (under != "terrain") { ModLog.Write($"beacon at rest on {under ?? "nothing found"}: stays as it lies"); return; }
            h.Grid.TryGet<GridPhysicsComponent>()?.SetGridMotion(true);
            h.RiseFrom = wt; h.RiseUp = up; h.RiseBy = lift; h.RiseStart = Clock.ElapsedTicks; h.Rising = true;
            ModLog.Write($"beacon at rest on terrain: fixed there, rising {lift:0.00} m onto the ground as the game draws it");
        }
        catch (Exception e) { ModLog.Error("beacon: rising onto the ground", e); }
    }

    /// <summary>
    /// Is it touching down: the ground or a grid (not a character, nor a loose item) within its own half size and a little
    /// below its middle, the way "down" is where it is? ground: the point under it.
    /// </summary>
    static bool TouchDown(Session server, Handle h, Vector3D centre, out Vector3D ground, out string on)
    {
        ground = default; on = null;
        var up = UpAt(server, centre);
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return false;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = centre, Direction = -up * 0.5f };   // (its corner, tumbling, is 0.43 m out)
        physics.CastRay(hits, in args, default(CollisionPreset));
        double best = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            var hit = buffer[i];
            var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hit.Body));
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && top == h.Grid) continue;
            string what = top == null ? "terrain"
                : top.TryGet<CubeGridComponent>() != null ? "a grid"
                : top.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null ? null
                : top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null ? null
                : "terrain";
            if (what == null) continue;
            double d = (hit.Position - centre).LengthSquared();
            if (d < best) { best = d; ground = hit.Position; on = what; }
        }
        return on != null;
    }

    /// <summary>
    /// It sticks: fixed where it touched down (the game's own switch of a grid to a station: nothing moves it before its
    /// call arrives), stood upright on the point under it, still facing the way it flew; on terrain it then rises onto the
    /// ground as the game draws it (Rise).
    /// </summary>
    static void Stick(Session server, Handle h, Vector3D ground, string on)
    {
        try
        {
            var wt = h.Grid.Data.GetWorldTransform();
            var up = UpAt(server, wt.Position);
            var fwd = Vector3.Transform(Vector3.Forward, wt.Orientation);
            fwd -= up * Vector3.Dot(fwd, up);
            if (fwd.LengthSquared() < 1e-4f) fwd = Vector3.Cross(up, Vector3.Right);
            h.Grid.TryGet<GridPhysicsComponent>()?.SetGridMotion(true);
            var at = World.Stand(ground + (Vector3D)(up * 0.25f), Vector3.Normalize(fwd), up);   // (its middle 0.25 m up: lying on a face)
            h.Grid.Data.Teleport(in at);
            h.RestPosition = at.Position; h.Position = at.Position;
            h.Settled = true;
            float lift = GroundLift;
            if (on == "terrain" && lift > 0) { h.RiseFrom = at; h.RiseUp = up; h.RiseBy = lift; h.RiseStart = Clock.ElapsedTicks; h.Rising = true; }
            ModLog.Write($"beacon stuck where it touched down on {on}{(h.Rising ? $" (rising {lift:0.00} m onto the ground as the game draws it)" : "")}");
        }
        catch (Exception e) { ModLog.Error("beacon: sticking where it landed", e); h.Settled = true; h.RestPosition = h.Position; }
    }

    static void Rise(Handle h, long now)
    {
        double k = Math.Min(1.0, (now - h.RiseStart) / (double)Stopwatch.Frequency / RiseTime);
        double eased = 1 - (1 - k) * (1 - k);   // (quick, then easing into place)
        var to = new WorldTransform(h.RiseFrom.Position + (Vector3D)(h.RiseUp * (float)(h.RiseBy * eased)), h.RiseFrom.Orientation);
        h.Grid.Data.Teleport(in to);
        if (k >= 1) h.Rising = false;
    }

    /// <summary>What the beacon lies on, looking down from its middle past its own grid: "terrain", "a grid", "a loose
    /// item", "a character", or null (nothing within a metre).</summary>
    static string Under(Session server, Handle h, Vector3D centre, Vector3 up)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return null;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = centre, Direction = -up * 1.0f };
        physics.CastRay(hits, in args, default(CollisionPreset));   // (every hit: the nearest not the beacon's own)
        string what = null; double best = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            var hit = buffer[i];
            var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hit.Body));
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && top == h.Grid) continue;
            double d = (hit.Position - centre).LengthSquared();
            if (d >= best) continue;
            best = d;
            what = top == null ? "terrain"
                : top.TryGet<CubeGridComponent>() != null ? "a grid"
                : top.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null ? "a loose item"
                : top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null ? "a character"
                : "terrain";
        }
        return what;
    }

    /// <summary>"Up" at a point: against the gravity the server feels there (else the world's up).</summary>
    static Vector3 UpAt(Session server, Vector3D pos)
    {
        try
        {
            var felt = server.TryGet<IGravitySystem>()?.GetGravityAtPoint(default, pos).GravitySum ?? Vector3.Zero;
            if (felt.LengthSquared() > 1e-4f) return -Vector3.Normalize(felt);
        }
        catch { }
        return World.Up;
    }

    /// <summary>
    /// The bulb is a light block alone on its grid, with no battery: its power definition needs nothing
    /// (make_beacon_mod.py), and in case the game still waits for a supply it is switched on and marked supplied, so
    /// it works: its light shines and its bulb glows.
    /// </summary>
    static void KeepLit(Handle h)
    {
        foreach (var p in Components<PowerableBlockComponent>(h.Block))
        {
            if (!p.Enabled) p.Enabled = true;
            if (!p.Supplied) p.Supplied = true;
        }
    }

    static float Lin(byte c) { float s = c / 255f; return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f); }

    static IEnumerable<T> Components<T>(Entity e, int depth = 0) where T : Component
    {
        if (e == null || depth > 4) yield break;
        if (!e.Components.IsDefault) foreach (var c in e.Components) if (c is T t) yield return t;
        var kids = e.TryGet<HierarchyComponent>()?.Children;
        if (kids != null) foreach (var k in kids.ToList()) foreach (var c in Components<T>(k, depth + 1)) yield return c;
    }

    static void Delete(Session server, Handle h)
    {
        if (!h.Spawned || h.Grid == null) return;
        try { if (h.Grid.Scene != null) server.TryGet<IEntitySpawner>()?.DeleteEntity(h.Grid); }
        catch (NullReferenceException) { }
        catch (Exception e) { ModLog.Error("remove beacon block", e); }
        h.Grid = null; h.Block = null;
    }

    /// <summary>Server: is this grid a thrown beacon's?</summary>
    internal static bool IsBeacon(Entity grid)
    {
        foreach (var h in Live) if (h.Grid == grid) return true;
        return false;
    }

    /// <summary>World closed: forget everything (the engine has removed the grids itself).</summary>
    internal static void Clear() { Live.Clear(); while (ToSpawn.TryDequeue(out _)) { } }
}
