// Gravity Waves: the Tractor Beam Turret, the server's side. Its block (tools/tractor/make_tractor_turret.py) is the
// game's 2.5 m Rocket Turret with a model of its own, a light, and a gyroscope's orb in its head (TractorIds).
// - A player at its controls fires to take hold of the loose grid under the crosshair, within TractorIds.Range (150 m), up
//   to TractorIds.MaxMass (25,000 t), and fires again to let go (a toggle). It fires Tractor Beam Ammo (a harmless,
//   unseen round), one shot a clip: a round really fired takes (the game's ShotFiredSignal: with ammo in its inventory,
//   or in creative mode); any press lets go. Not a station or anything jointed to one, not a grid a player pilots, not
//   what another beam holds (the gun's or another turret's), never the turret's own grid.
// - The grid is steered each frame towards its place: at the controls along the aim (the turret view's camera line), at
//   the distance it was taken; with no one at the controls, where it was, kept in the turret block's own space (a ship
//   tows what its turret holds). Carried along with the turret's own grid (its velocity, and at most TractorIds.PullSpeed
//   more), its spin damped, the grids jointed to it moved with it; it keeps its momentum when let go.
// - It lets go when fired again, when the turret stops working or is gone, when the grid is gone, out of reach
//   (Range + 150 m), jointed to a station or piloted, or when something blocks the beam for 2 s (BeamWatch).
// - Where the beam meets the grid is its grip (GravityGrip, the gun's); a spark round is fired into it every 0.12 s, so
//   the welder's sparks fly there in every player's view.
// All it needs is the server's own: the fire button (the turret weapon's IsShooting), the aim
// (AutoTargetingComponent.Orientation; the beam leaves where the weapon's projectiles would, GetProjectileTransform) and
// whether a player is at its controls (AutoTargetingComponent.IsControlling). Its beam is drawn by the players' side
// (TractorTurretClient).
// Turning: a turret's own controls can't take more keys (the game's turret controls are core definitions, which a mod's
// content can't change), so the Gravity Wave Gun's steering keys turn what it holds: aimed at it, right click held
// (Assist): A/D turn it, Q/E roll it, Shift + W/S tip it (about the player's view), W/S slide it along the beam.
// The Ship Gravity Wave Gun (ShipGunIds: a 2 m ship tool, the game's 2 m Rocket Launcher with a gyroscope's orb in a gimbal
// ring, tools/shipgun) holds the same way (ShipGunFrame) with its own reach and limit (ShipGunIds.Range, 100 m; MaxMass,
// 2,500 t): fired from the ship's controls along its front, it takes the loose grid ahead and keeps it where it was taken,
// in the block's space, so the ship tows it (as the turret with no one at its controls); fired again, it lets go. The gun's
// steering keys turn and slide what it holds, as the turret's.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Keen.Game2.Simulation.WorldObjects.Characters.Damage;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;

namespace GridRobotics.Gravity;

/// <summary>The Tractor Beam Turret's server side.</summary>
public static partial class TractorTurret
{
    private const float Own = 1.6f;   // m: hits this near the head are its own (its collision): passed through
    private const float ShipSkip = 0.3f;   // m: the ship gun's (its beam leaves at its block's front)
    private static bool _shipSaid;
    private const float NearestHold = 3f;   // m: never nearer the turret view's camera
    private const long SparkEvery = 120;   // ms between spark rounds into the grip
    internal const long BeamCheckEvery = 100;   // ms between looks along the beam for something in its way
    internal const long BlockedLetGo = 2000;   // ms something may be in the beam's way before it lets go
    // (counted in looks along the beam, not by the clock: a freeze of the game is one look, not 2 s of something in the way)
    internal const int BlockedChecks = (int)(BlockedLetGo / BeamCheckEvery);
    // frames a held grid's job may run without its turret's frame running before the turret counts as gone (half a second
    // at 60 frames a second). Frames, not the clock: a garbage-collector freeze of the game would otherwise let go
    private const int MissedLetGo = 30;
    private const float TurnRate = 30f * MathF.PI / 180f;   // rad/s: the gun's keys turn it this fast (the gun's own)
    private static Hold _assisted;   // what the gun's keys steer (picked when its right click goes down, kept while held)
    private static long _assistSeenAt, _assistLookedAt, _assistTickAt, _assistSparkAt;
    private static GravityGrip _assistGrip = new();   // where the gun's beam holds it (the gun's own grip, from its muzzle)

    /// <summary>What the players' side reads of a turret (single player: the same process): where its block is, what it
    /// holds and where it grips it, a shot's flash.</summary>
    public struct State   // (public: the players' side's scripts are another assembly)
    {
        public Vector3D BlockAt;
        public Vector3 LensLocal;   // where its beam leaves, in its block's own space (the ship gun's: drawn from there)
        public bool Holding;
        public int HoldId;   // (one more each time a grid is taken: the player's side looks for its copy of each)
        public Vector3D HeldCentre;   // the held grid's centre (the player's side finds its copy of the grid by it)
        public long HeldAt;
        public Vector3 GripLocal;   // where the beam grips it, in its own axes
        public bool GripFound;
        public long GripAt;
        public int FlashKind;   // a shot's flash: 1 at what it isn't (to where it hit, or into the air), 2 refused (red)
        public long FlashAt;
        public Vector3D FlashTo;
    }

    /// <summary>A tractor turret's hold (one grid at a time, each turret its own).</summary>
    private sealed class Hold
    {
        public Entity Block, Grid, Own;   // the turret block, what it holds, the grid it stands on
        public string Name;
        public float Range = TractorIds.Range, MaxMass = TractorIds.MaxMass;   // its reach and limit (the turret's, or the ship gun's)
        public float Skip = TractorTurret.Own;   // m: hits this near where its beam leaves are its own
        public string Label = "tractor turret";   // (the log's name for it)
        public bool Fixed;   // a ship gun: no one at its controls ever, what it holds kept in its block's space
        public List<Entity> Group = new();   // the assembly it moves (the grid first, then the loose grids jointed to it)
        public float Mass, Distance, Nearest;   // (Nearest: its centre never nearer the turret's view than its own reach + 2 m)
        public long GroupAt, ToggledAt, SparkAt, UpdatedAt;
        public long BeamCheckedAt;   // (its beam's watch for something in the way: InTheBeam)
        public int Blocked;   // (looks in a row that found something in the beam's way)
        public int Missed;   // (frames the held grid's job ran since the turret's own frame last ran: MissedLetGo)
        public int Frames, Sparks;   // (Sparks: spark rounds fired into its grip: the first counts as the turret's hit)
        public bool Kept;   // no one at the controls: kept at its place in the block's space
        public bool PressLetGo;   // its fire press let go: the round it fires takes nothing
        public Vector3D KeptAt, KeptFrom;   // (that place and the beam's start, in the block's space)
        public Vector3D Target;   // where it was steered to last (in the world)
        public Vector3 Want;   // this frame's velocity for the assembly (the grids' job sets it)
        public Vector3 Turn;   // and its turn (the gun's keys: Assist; none: its spin damped)
        public Vector3 AssistTurn;   // (the turn the gun's keys ask for, and when)
        public long AssistAt;
        public Vector3D Centre;   // the held grid's centre this frame (what jointed to it turns about)
        public GravityGrip Grip = new();
        public State Shared;   // (under lock (the hold))
    }

    private static readonly ConcurrentDictionary<Entity, Hold> Turrets = new();   // each tractor turret block (server)
    private static readonly ConcurrentDictionary<Entity, Hold> HeldBy = new();   // each grid of a held assembly: its hold
    private static readonly ConcurrentDictionary<Entity, bool> WasShooting = new();   // each turret's fire last frame
    private static readonly ConcurrentDictionary<Entity, long> Broken = new();   // turrets whose frame failed: left alone a while
    private static readonly ConcurrentDictionary<Entity, long> ShotAt = new();   // each turret's last round really fired
    private static readonly ConcurrentDictionary<Entity, bool> Listening = new();   // the turrets whose shots are listened to
    private static int _holdIds;
    private static long _cleanedAt;

    /// <summary>After the game has placed everything for the frame.</summary>
    [After(typeof(TransformsFinalized))]
    private class TractorLate : JobGroup
    {
    }

    /// <summary>Does a Tractor Beam Turret hold this grid (it, or a grid of its assembly)? (The gun takes none of it.)</summary>
    internal static bool HoldsGrid(Entity grid) => grid != null && HeldBy.ContainsKey(grid);

    /// <summary>The server's turret at a place (a player's copy of its block; single player: the same world), its state.
    /// False: none there.</summary>
    public static bool StateAt(Vector3D blockAt, out State state)
    {
        state = default;
        double best = 2.25;   // m² (1.5 m: a moving ship's two copies differ a little)
        bool found = false;
        foreach (Hold hold in Turrets.Values)
        {
            State s;
            lock (hold)
                s = hold.Shared;
            double d = (s.BlockAt - blockAt).LengthSquared();
            if (d < best)
            {
                best = d;
                state = s;
                found = true;
            }
        }

        return found;
    }

    // ---------------- each turret: its fire, its aim ----------------

    /// <summary>Each frame, each turret in the server's scene: a Tractor Beam Turret's fire (its weapon starting to shoot)
    /// takes hold or lets go; what it holds is steered (Steer).</summary>
    [TractorLate]
    [MustHave(typeof(AutoTargetingComponent))]
    private static void TurretFrame(Entity block)
    {
        try
        {
            if (block.GetComposition()?.Guid != TractorIds.ServerComposition)   // (a Tractor Beam Turret: by its composition)
                return;

            long now = GravityLink.Now;
            if (Broken.TryGetValue(block, out long brokeAt) && now - brokeAt < 10000)
                return;   // (its frame failed: not every frame again, an error each frame costs the game's frame)

            Hold hold = Turrets.GetOrAdd(block, b => new Hold { Block = b });
            AutoTargetingComponent targeting = block.Get<AutoTargetingComponent>();
            ProjectileWeaponBaseComponent weapon = block.TryGet<ProjectileWeaponBaseComponent>();
            if (weapon == null)
            {
                GravityLog.Once("tractor-no-weapon", "tractor turret: its block has no weapon component on the server (its fire and its beam's start can't be read)");
                return;
            }

            WorldTransform wt = block.Data.GetWorldTransform();
            Line(targeting, weapon, in wt, out Vector3D lens, out Vector3D eye, out Vector3 forward);
            GravityLog.Once("tractor-found", "tractor turret: one found on the server (its fire, aim and controls read there)");
            bool working = targeting.IsPowered && (block.TryGet<FunctionalBlockComponent>()?.Working ?? true);
            Frame(hold, block, weapon, working, targeting.IsControlling, in wt, lens, eye, forward, now);
        }
        catch (Exception e)
        {
            Broken[block] = GravityLink.Now;
            GravityLog.Failed("TractorTurret.TurretFrame", e);
        }
    }

    /// <summary>Each frame, each weapon block in the server's scene: a Ship Gravity Wave Gun's fire (from the ship's controls)
    /// takes hold of the loose grid ahead of it or lets go; what it holds is kept where it was taken, in the block's space
    /// (Steer, as a turret's with no one at its controls), so the ship tows it. Its beam leaves from its orb's front axle's tip
    /// (its round's barrel, just ahead of it, less the gap between them: ShipGunIds), along the block's front.</summary>
    [TractorLate]
    [MustHave(typeof(ProjectileWeaponBaseComponent))]
    private static void ShipGunFrame(Entity block)
    {
        try
        {
            if (block.GetComposition()?.Guid != ShipGunIds.ServerComposition)   // (a Ship Gravity Wave Gun: by its composition)
                return;

            long now = GravityLink.Now;
            if (Broken.TryGetValue(block, out long brokeAt) && now - brokeAt < 10000)
                return;

            Hold hold = Turrets.GetOrAdd(block, b => new Hold
            {
                Block = b, Range = ShipGunIds.Range, MaxMass = ShipGunIds.MaxMass, Skip = ShipSkip, Label = "ship gravity gun", Fixed = true,
            });
            ProjectileWeaponBaseComponent weapon = block.Get<ProjectileWeaponBaseComponent>();
            WorldTransform wt = block.Data.GetWorldTransform();
            Vector3 forward = Vector3.Normalize(Vector3.Transform(Vector3.Forward, wt.Orientation));
            Vector3D lens = wt.Position + (Vector3D)Vector3.Transform(weapon.GetProjectileTransform().Position, wt.Orientation)
                            + (Vector3D)(forward * (ShipGunIds.Lens - ShipGunIds.Shot));
            if (!_shipSaid)
            {
                _shipSaid = true;
                Vector3 local = (Vector3)ToBlock(lens, in wt);
                GravityLog.Say($"ship gravity gun: one found on the server; its beam leaves at ({local.X:0.00}, {local.Y:0.00}, {local.Z:0.00}) in its block's space");
            }

            bool working = block.TryGet<FunctionalBlockComponent>()?.Working ?? true;
            Frame(hold, block, weapon, working, false, in wt, lens, lens, forward, now);
        }
        catch (Exception e)
        {
            Broken[block] = GravityLink.Now;
            GravityLog.Failed("TractorTurret.ShipGunFrame", e);
        }
    }

    /// <summary>A tractor beam's frame (a turret's or a ship gun's): its fire (a press lets go of what it holds; a round really
    /// fired takes hold), its hold steered, now and then the beams gone forgotten.</summary>
    private static void Frame(Hold hold, Entity block, ProjectileWeaponBaseComponent weapon, bool working, bool atControls, in WorldTransform wt,
                              Vector3D lens, Vector3D eye, Vector3 forward, long now)
    {
        hold.UpdatedAt = now;
        Interlocked.Exchange(ref hold.Missed, 0);   // (its frame ran: HoldGrid)
        lock (hold)
        {
            hold.Shared.BlockAt = wt.Position;
            hold.Shared.LensLocal = (Vector3)ToBlock(lens, in wt);
        }

        if (Listening.TryAdd(block, true))
            ProjectileWeaponBaseComponent.ShotFiredSignal.Subscribe(block, OnShot);
        bool shooting = weapon.IsShooting;
        bool was = WasShooting.TryGetValue(block, out bool w) && w;
        if (shooting != was)
            WasShooting[block] = shooting;
        if (hold.Grid != null && !working)
            LetGo(hold, "it stopped working");
        if (shooting && !was)   // (a press: lets go of what it holds, no round needed)
        {
            GravityLog.Once(hold.Fixed ? "ship-gun-fire" : "tractor-fire", $"{hold.Label}: its fire button reached the server (the weapon's IsShooting)");
            hold.PressLetGo = hold.Grid != null && now - hold.ToggledAt > 250;
            if (hold.PressLetGo)
            {
                hold.ToggledAt = now;
                LetGo(hold, "fired again");
            }
        }
        else if (!shooting && was)
        {
            hold.PressLetGo = false;
        }

        if (ShotAt.TryRemove(block, out long shot) && now - shot <= 1000 && hold.Grid == null && !hold.PressLetGo && working && now - hold.ToggledAt > 250)
        {
            hold.ToggledAt = now;
            Take(hold, block, eye, forward, now);   // (a round really fired: a grab takes a shot)
        }

        if (hold.Fixed)
            Freight(hold, block, in wt, lens, now);   // (Grid Robotics: a grid mech's freight orders)
        if (hold.Grid != null)
            Steer(hold, atControls, in wt, lens, eye, forward, now);

        long cleaned = Interlocked.Read(ref _cleanedAt);   // (one beam's frame at a time: they may run side by side)
        if (now - cleaned > 10000 && Interlocked.CompareExchange(ref _cleanedAt, now, cleaned) == cleaned)
            Clean(cleaned);
    }

    /// <summary>A round really fired from a server's turret (the game's ShotFiredSignal: with ammo, or in creative mode):
    /// noted for its frame's take.</summary>
    private static void OnShot(Entity block)
    {
        ShotAt[block] = GravityLink.Now;
        GravityLog.Once("tractor-shot", "tractor beam: its round fired (the game's ShotFiredSignal): a grab takes a round");
    }

    /// <summary>The turret's aim this frame, all the server's own: where the beam leaves (the weapon's projectile
    /// transform, its Barrel1 dummy at the orb's front axle's tip, turned with the turret), the turret view's camera over
    /// the head (the crosshair's line: the head's "Barrel" dummy, TractorIds'
    /// view, from the lens in the head's axes), and the aim's way (the block's turn, then the turret's azimuth and
    /// elevation: AutoTargetingComponent.Orientation, as the game's own direct-control convergence reads it).</summary>
    private static void Line(AutoTargetingComponent targeting, ProjectileWeaponBaseComponent weapon, in WorldTransform wt,
                             out Vector3D lens, out Vector3D eye, out Vector3 forward)
    {
        Quaternion aim = targeting.Orientation;
        forward = Vector3.Normalize(Vector3.Transform(Vector3.Transform(Vector3.Forward, aim), wt.Orientation));
        lens = wt.Position + (Vector3D)Vector3.Transform(weapon.GetProjectileTransform().Position, wt.Orientation);
        Vector3 camera = new(0f, TractorIds.ViewUp, TractorIds.Lens - TractorIds.ViewAhead);
        eye = lens + (Vector3D)Vector3.Transform(Vector3.Transform(camera, aim), wt.Orientation);
    }

    // ---------------- fire: take, let go ----------------

    /// <summary>Takes the loose grid in the turret's sights (the nearest thing along the crosshair's line within Range
    /// that isn't its own head or a character), if it may.</summary>
    private static void Take(Hold hold, Entity block, Vector3D eye, Vector3 forward, long now)
    {
        Entity own = block.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        hold.Own = own;
        if (!Sight(hold, block, eye, forward, own, out Vector3D at, out Entity grid, out Entity station, out bool hit))
        {
            if (station != null)
            {
                Refuse(hold, at, now, $"won't take '{GravityGun.GridName(station)}': a station (a static grid)");
                return;
            }

            GravityLog.Say(hit ? $"{hold.Label}: what it aims at isn't a loose grid (its own, or no grid)" : $"{hold.Label}: nothing within {hold.Range:0} m");
            Flash(hold, 1, hit ? at : default, now);
            return;
        }

        Grab(hold, block, grid, at, eye, now);
    }

    /// <summary>Takes a grid (the one in its sights, at where the beam met it), if it may: not its own grid or a station, not
    /// jointed to a station, held by another beam or piloted, no heavier than it lifts. Null: it holds it now; else why not
    /// (said in the log, the beam flashing red to it).</summary>
    private static string Grab(Hold hold, Entity block, Entity grid, Vector3D at, Vector3D eye, long now)
    {
        Entity own = block.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        hold.Own = own;
        string name = GravityGun.GridName(grid);
        string why = grid == own ? $"won't take '{name}': its own grid" : !GravityGun.Loose(grid) ? $"won't take '{name}': a station (a static grid)" : null;
        if (why != null)
        {
            Refuse(hold, at, now, why);
            return why;
        }

        List<Entity> joined = GravityGrids.AssemblyOf(grid);
        string body = GravityLink.Refuses == null ? null : joined.Select(GravityLink.Refuses).FirstOrDefault(x => x != null);   // (Grid Robotics)
        if (body != null)
        {
            Refuse(hold, at, now, why = $"won't take '{name}': {body}");
            return why;
        }

        Entity anchor = GravityGun.StationIn(joined);
        if (anchor != null)
        {
            Refuse(hold, at, now, why = $"won't take '{name}': it is jointed to a station ('{GravityGun.GridName(anchor)}')");
            return why;
        }

        Entity beamed = joined.FirstOrDefault(x => GravityGun.HoldsGrid(x) || HeldBy.ContainsKey(x));
        if (beamed != null)
        {
            Refuse(hold, at, now, why = $"won't take '{name}': another beam holds {(beamed == grid ? "it" : $"'{GravityGun.GridName(beamed)}', jointed to it")}");
            return why;
        }

        Entity pilot = GravityGrids.PilotOf(block.GetSession(), joined);
        if (pilot != null)
        {
            Refuse(hold, at, now, why = $"won't take '{name}': a player is piloting it ({pilot})");
            return why;
        }

        List<Entity> group = joined.Where(x => x == grid || (GravityGun.Loose(x) && x != own)).ToList();   // (its loose part, moved as one)
        float mass = group.Sum(GravityGun.MassOf);
        if (mass > hold.MaxMass)
        {
            Refuse(hold, at, now, why = $"won't take '{name}': too heavy ({mass / 1000f:0.#} t{(group.Count > 1 ? $", {group.Count} grids jointed together" : "")}; up to {hold.MaxMass / 1000f:0.#} t)");
            return why;
        }

        if (!HeldBy.TryAdd(grid, hold))
        {
            Refuse(hold, at, now, why = $"won't take '{name}': another beam took it first");
            return why;
        }

        foreach (Entity g in group)
            HeldBy[g] = hold;
        hold.Grid = grid;
        hold.Name = name;
        hold.Group = group;
        hold.Mass = mass;
        hold.GroupAt = now;
        hold.Blocked = 0;
        hold.BeamCheckedAt = 0;
        // its centre held as far off as it is (not where the beam met its outside: a big ship's centre pulled to that
        // distance would be dragged into the turret), and never nearer than its own reach and 2 m
        WorldTransform taken = grid.Data.GetWorldTransform();
        Vector3D centre = GravityGun.Centre(grid, in taken);
        hold.Nearest = MathF.Max(NearestHold, GravityGrids.ReachRound(group, centre) + 2f);
        hold.Distance = Math.Clamp((float)(centre - eye).Length(), hold.Nearest, MathF.Max(hold.Nearest, hold.Range));
        hold.Kept = false;
        hold.Target = default;
        hold.Want = Vector3.Zero;
        hold.Grip = new GravityGrip();
        hold.Frames = 0;
        hold.SparkAt = 0;
        hold.Sparks = 0;
        int id = Interlocked.Increment(ref _holdIds);
        lock (hold)
        {
            hold.Shared.Holding = true;
            hold.Shared.HoldId = id;
            hold.Shared.GripFound = false;
            hold.Shared.FlashKind = 0;
        }

        GravityLog.Say($"{hold.Label}: holds '{name}' ({mass / 1000f:0.#} t{(group.Count > 1 ? $", {group.Count} grids jointed together, moved as one" : "")}) at {hold.Distance:0.0} m (no nearer than {hold.Nearest:0.0} m)");
        return null;
    }

    /// <summary>The nearest thing along the line within Range that isn't the turret's own head or a character: where it
    /// is (hit), and the grid if it is one the beam may take (loose, not the turret's own), or the station it is.</summary>
    private static bool Sight(Hold hold, Entity block, Vector3D from, Vector3 way, Entity own, out Vector3D at, out Entity grid, out Entity station, out bool hit)
    {
        at = default;
        grid = null;
        station = null;
        hit = false;
        IPhysics physics = block.GetSession().TryGet<IPhysics>();
        if (physics == null)
            return false;

        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        RayCastArgs args = new() { Position = from, Direction = way * hold.Range };
        physics.CastRay(hits, in args, default(CollisionPreset));
        double best = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            SweepQueryHit h = buffer[i];
            double d = (h.Position - from).LengthSquared();
            if (d >= best || (h.Position - from).Length() < hold.Skip)
                continue;   // (farther than the nearest so far, or the turret's own head under the camera)

            Entity e = Entity.TryGetFromDataEntity(new DEntityContext(block.Scene, h.Body));
            Entity top = e?.GetTopLevelParent() ?? e;
            if (top != null && top.TryGet<CharacterHitReceiverComponent>() != null)
                continue;   // (a character: the player)

            best = d;
            hit = true;
            at = h.Position;
            bool isGrid = top != null && top.TryGet<CubeGridComponent>() != null;
            grid = isGrid && top != own && GravityGun.Loose(top) ? top : null;
            station = isGrid && top != own && grid == null ? top : null;
        }

        return grid != null;
    }

    /// <summary>A shot that may not take what it hit: the log says why, the beam flashes red to it.</summary>
    private static void Refuse(Hold hold, Vector3D at, long now, string why)
    {
        GravityLog.Say(hold.Label + ": " + why);
        Flash(hold, 2, at, now);
    }

    private static void Flash(Hold hold, int kind, Vector3D to, long now)
    {
        lock (hold)
        {
            hold.Shared.FlashKind = kind;
            hold.Shared.FlashTo = to;
            hold.Shared.FlashAt = now;
        }
    }

    /// <summary>Lets the grid go (it keeps its speed), saying why.</summary>
    private static void LetGo(Hold hold, string why)
    {
        Entity grid = hold.Grid;
        if (grid == null)
            return;

        GravityLog.Say($"{hold.Label}: lets go of '{hold.Name}' ({why}) after {hold.Frames} frames");
        foreach (Entity g in hold.Group)
            Unheld(g, hold);
        Unheld(grid, hold);
        hold.Grid = null;
        hold.Group = new List<Entity>();
        hold.Kept = false;
        hold.Target = default;
        hold.Want = Vector3.Zero;
        hold.Blocked = 0;
        lock (hold)
        {
            hold.Shared.Holding = false;
            hold.Shared.GripFound = false;
        }
    }

    /// <summary>A grid no longer this hold's.</summary>
    private static void Unheld(Entity grid, Hold hold) =>
        HeldBy.TryRemove(new KeyValuePair<Entity, Hold>(grid, hold));

    // ---------------- the hold ----------------

    /// <summary>Each frame while it holds: its place (on the aim at the controls; kept in the block's space without),
    /// short of anything in the way; the velocity that takes the grid there (the grids' job, HoldGrid, gives it to the
    /// assembly); its grip and sparks; letting go when it must.</summary>
    private static void Steer(Hold hold, bool atControls, in WorldTransform wt, Vector3D lens, Vector3D eye, Vector3 forward, long now)
    {
        Entity grid = hold.Grid;
        if (grid.Scene == null || !GravityGun.Loose(grid))
        {
            LetGo(hold, "the grid is gone or no longer loose (made a station?)");
            return;
        }

        if (now - hold.GroupAt > 1000 && !Regroup(hold, now))
            return;

        WorldTransform gt = grid.Data.GetWorldTransform();
        Vector3D centre = GravityGun.Centre(grid, in gt);
        if ((centre - lens).Length() > hold.Range + 150f)
        {
            LetGo(hold, "out of reach");
            return;
        }

        Vector3D from;
        Vector3 way;
        float distance;
        if (atControls)
        {
            if (hold.Kept)   // (back at the controls: on the aim again, at the distance it is now)
            {
                hold.Kept = false;
                hold.Distance = Math.Clamp((float)(centre - eye).Length(), hold.Nearest, MathF.Max(hold.Nearest, hold.Range));
                GravityLog.Say($"{hold.Label}: at its controls again: '{hold.Name}' on the aim, {hold.Distance:0.0} m off");
            }

            from = eye;
            way = forward;
            distance = hold.Distance;
        }
        else
        {
            if (!hold.Kept)   // (no one at the controls: kept where it was going, its place moving with the turret)
            {
                hold.Kept = true;
                Vector3D place = hold.Target != default ? hold.Target : centre;
                hold.KeptAt = ToBlock(place, in wt);
                hold.KeptFrom = ToBlock(lens, in wt);
                GravityLog.Say(hold.Fixed
                    ? $"{hold.Label}: keeps '{hold.Name}' where it was taken, {(place - lens).Length():0.0} m off (its place moves with the ship: the ship tows it)"
                    : $"{hold.Label}: no one at its controls: it keeps holding '{hold.Name}', {(place - lens).Length():0.0} m off (its place moves with the turret)");
            }

            from = FromBlock(hold.KeptFrom, in wt);
            Vector3D d = FromBlock(hold.KeptAt, in wt) - from;
            double length = d.Length();
            if (length < 1e-3)
                return;

            way = (Vector3)(d / length);
            distance = (float)length;
        }

        float radius = GravityGrids.ReachRound(hold.Group, centre);
        float reach = distance;
        double? blocked = Clear(hold, from, way, distance + radius, lens);
        if (blocked.HasValue)
            reach = MathF.Max(MathF.Min(reach, (float)blocked.Value - radius), MathF.Min(distance, radius + 2f));
        Vector3D target = from + (Vector3D)(way * reach);
        Vector3 pull = (Vector3)(target - centre) * TractorIds.PullResponse;
        if (pull.Length() > TractorIds.PullSpeed)
            pull = Vector3.Normalize(pull) * TractorIds.PullSpeed;
        hold.Want = Carried(hold.Own) + pull;
        hold.Centre = centre;
        if (atControls)
            TurretControls(hold, in wt, forward, now);   // (Grid Robotics: right click + mouse, Shift + W/S)
        hold.Turn = now - hold.AssistAt < 200 ? hold.AssistTurn : Vector3.Zero;
        hold.Target = from + (Vector3D)(way * distance);
        if (++hold.Frames % 600 == 1)
            GravityLog.Say($"{hold.Label}: holds '{hold.Name}': {distance:0.0} m out{(blocked.HasValue ? $" (something in the way: held at {reach:0.0} m)" : "")}, "
                           + $"{(target - centre).Length():0.00} m off its place{(hold.Kept ? ", kept (no one at the controls)" : "")}");

        hold.Grip.Update(grid, hold.Group, in gt, centre, lens, hold.Name);
        lock (hold)
        {
            hold.Shared.HeldCentre = centre;
            hold.Shared.HeldAt = now;
            hold.Shared.GripLocal = hold.Grip.Local;
            hold.Shared.GripFound = hold.Grip.Has;
            hold.Shared.GripAt = now;
        }

        // something in the beam's way (from its lens to its grip, as it is drawn) for 2 s: it lets go
        if (now - hold.BeamCheckedAt >= BeamCheckEvery)
        {
            hold.BeamCheckedAt = now;
            Vector3D end = hold.Grip.Has ? gt.Position + (Vector3D)Vector3.Transform(hold.Grip.Local, gt.Orientation) : centre;
            string what = InTheBeam(hold.Block, FreightPasses(hold), lens, end, hold.Skip, 0.5f);   // (Grid Robotics: through its mech)
            if (!BeamWatch(hold.Label, hold.Name, what, ref hold.Blocked, out string why))
            {
                LetGo(hold, why);
                return;
            }
        }

        if (!hold.Grip.Has || now - hold.SparkAt < SparkEvery)
            return;

        hold.SparkAt = now;
        Vector3D grip = gt.Position + (Vector3D)Vector3.Transform(hold.Grip.Local, gt.Orientation);
        Vector3 line = (Vector3)(grip - lens);
        float lineLength = line.Length();
        if (lineLength > 0.05f)
            GravityGun.Spark(hold.Block, grid, grip, line / lineLength, hold.Sparks++ == 0);
    }

    /// <summary>Each frame the Gravity Wave Gun is aimed down its sights holding nothing itself (the gun's AimFrame, server):
    /// the grid a Tractor Beam Turret holds that it is aimed at (picked when its right click goes down: the first thing on
    /// the view's line, within 200 m, a held grid or a grid jointed to one; kept while right click is held) is steered by
    /// its keys (the player's game's, as the gun's own steering reads them: GravityLink's, single player): A/D turn it about
    /// the view's up, Q/E roll it about the view's line, Shift + W/S tip it about the view's right, W/S slide it nearer or
    /// farther along the turret's beam. The engineer is held still meanwhile (GravityGun.Hush: GravityLink.AssistAt).</summary>
    internal static void Assist(Entity gun, long now)
    {
        try
        {
            Vector3D from;
            Vector3 forward, up, right, move;
            float roll;
            bool shift;
            long viewAt, keysAt;
            lock (GravityLink.Gate)
            {
                from = GravityLink.ViewFrom;
                forward = GravityLink.ViewForward;
                up = GravityLink.ViewUp;
                right = GravityLink.ViewRight;
                viewAt = GravityLink.ViewAt;
                move = GravityLink.Move;
                roll = GravityLink.Roll;
                shift = GravityLink.Shift;
                keysAt = GravityLink.KeysAt;
            }

            if (now - _assistSeenAt > 300)
                _assisted = null;   // (right click went down again: what it steers picked anew)
            _assistSeenAt = now;
            if (HeldBy.IsEmpty || now - viewAt > 500)
                return;

            if ((_assisted == null || _assisted.Grid == null) && now - _assistLookedAt > 250)
            {
                _assistLookedAt = now;
                _assisted = Pick(gun, from, forward);
                _assistGrip = new GravityGrip();
                if (_assisted != null)
                    GravityLog.Say($"the gun's keys steer what a tractor beam holds ({_assisted.Label}): '{_assisted.Name}'");
            }

            Hold hold = _assisted;
            if (hold == null || hold.Grid == null)
                return;

            float dt = Math.Clamp((now - _assistTickAt) / 1000f, 0f, 0.1f);
            _assistTickAt = now;
            Vector3 turn = Vector3.Zero;
            if (now - keysAt < 300)
            {
                float ahead = Math.Clamp(-move.Z, -1f, 1f);   // W +1, S -1 (ControlData: backward minus forward)
                float aside = Math.Clamp(move.X, -1f, 1f);   // D +1, A -1
                float spin = MathF.Abs(roll) > 0.001f ? MathF.Sign(roll) : 0f;   // E +1, Q -1
                if (ahead != 0f && !shift)
                    Slide(hold, ahead, dt);
                if (ahead != 0f && shift)
                    turn -= right * (ahead * TurnRate);   // W: its top away from you
                if (aside != 0f)
                    turn -= up * (aside * TurnRate);   // A: to the left
                if (spin != 0f)
                    turn += forward * (spin * TurnRate);   // E: clockwise as you see it
            }

            hold.AssistTurn = turn;
            hold.AssistAt = now;
            // the gun's beam holds its outside as the gun's own does (its grip from the gun's muzzle: where the line to its
            // centre first meets it, snapped to its nearest face where it misses), the welder's sparks there
            Vector3D muzzle;
            long muzzleAt;
            lock (GravityLink.Gate)
            {
                muzzle = GravityLink.Muzzle;
                muzzleAt = GravityLink.MuzzleAt;
            }

            Vector3D to = hold.Centre;
            if (now - muzzleAt < 500)
            {
                WorldTransform gt = hold.Grid.Data.GetWorldTransform();
                Vector3D centre = GravityGun.Centre(hold.Grid, in gt);
                _assistGrip.Update(hold.Grid, hold.Group, in gt, centre, muzzle, hold.Name);
                to = _assistGrip.Has ? gt.Position + (Vector3D)Vector3.Transform(_assistGrip.Local, gt.Orientation) : centre;
                Vector3 line = (Vector3)(to - muzzle);
                float length = line.Length();
                if (_assistGrip.Has && length > 0.05f && now - _assistSparkAt >= 120)
                {
                    _assistSparkAt = now;
                    GravityGun.Spark(gun, hold.Grid, to, line / length);
                }
            }

            lock (GravityLink.Gate)
                GravityLink.AssistTo = to;
            GravityLink.AssistAt = now;
        }
        catch (Exception e)
        {
            GravityLog.Failed("TractorTurret.Assist", e);
        }
    }

    /// <summary>The hold the gun's view is on: the first thing on its line within 200 m that isn't a character, if it is a
    /// grid a Tractor Beam Turret holds (or one jointed to it); none otherwise.</summary>
    private static Hold Pick(Entity gun, Vector3D from, Vector3 way)
    {
        IPhysics physics = gun.GetSession().TryGet<IPhysics>();
        if (physics == null)
            return null;

        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        RayCastArgs args = new() { Position = from + (Vector3D)(way * 0.6f), Direction = way * 200f };
        physics.CastRay(hits, in args, default(CollisionPreset));
        double best = double.MaxValue;
        Hold found = null;
        for (int i = 0; i < buffer.Count; i++)
        {
            SweepQueryHit h = buffer[i];
            double d = (h.Position - from).LengthSquared();
            if (d >= best)
                continue;

            Entity e = Entity.TryGetFromDataEntity(new DEntityContext(gun.Scene, h.Body));
            Entity top = e?.GetTopLevelParent() ?? e;
            if (top != null && top.TryGet<CharacterHitReceiverComponent>() != null)
                continue;   // (a character: the player)

            best = d;
            found = top != null && HeldBy.TryGetValue(top, out Hold hold) && hold.Grid != null ? hold : null;
        }

        return found;
    }

    /// <summary>The gun's W/S: the held grid's place nearer or farther along the turret's beam (kept in the block's space
    /// with no one at the controls; else its distance on the aim), as fast as the gun's own (at least 2 m/s, 80 % of the
    /// distance a second), between NearestHold and the turret's reach.</summary>
    private const float ControlsTurnGain = 1f;   // the grid turns as far as the turret's aim would have (radians for radians)
    private static long _controlsTickAt;

    /// <summary>At the turret's controls (Grid Robotics' plugin reads the keys: TractorControls): right click held turns what
    /// it holds with the mouse, about the view's up (left and right) and right (up and down), as far as the turret would
    /// have turned (its aim stays: the plugin keeps the mouse from it); Shift + W/S slide it nearer or farther.</summary>
    private static void TurretControls(Hold hold, in WorldTransform wt, Vector3 forward, long now)
    {
        float yaw, pitch, slide;
        Vector3D at;
        long when;
        lock (TractorControls.Gate)
        {
            yaw = TractorControls.LookX;
            pitch = TractorControls.LookY;
            slide = TractorControls.Slide;
            at = TractorControls.BlockAt;
            when = TractorControls.At;
            TractorControls.LookX = TractorControls.LookY = 0f;
        }

        float dt = Math.Clamp((now - _controlsTickAt) / 1000f, 0f, 0.1f);
        _controlsTickAt = now;
        if (now - when > 200 || (at - wt.Position).LengthSquared() > 2.25 || dt <= 0f)
            return;

        Vector3 blockUp = Vector3.Transform(Vector3.Up, wt.Orientation);
        Vector3 right = Vector3.Cross(forward, blockUp);
        if (right.LengthSquared() < 1e-6f)
            right = Vector3.Transform(Vector3.Right, wt.Orientation);
        right = Vector3.Normalize(right);
        Vector3 up = Vector3.Cross(right, forward);
        if (yaw != 0f || pitch != 0f)
        {
            hold.AssistTurn = (-up * yaw + right * pitch) * (ControlsTurnGain / dt);
            hold.AssistAt = now;
            GravityLog.Once("turret-turn", "tractor turret: right click held: the mouse turns what it holds");
        }

        if (slide != 0f)
            Slide(hold, slide, dt);
    }

    private static void Slide(Hold hold, float ahead, float dt)
    {
        if (hold.Kept)
        {
            Vector3D d = hold.KeptAt - hold.KeptFrom;
            double length = d.Length();
            if (length < 1e-3)
                return;

            double to = Math.Clamp(length + ahead * Math.Max(2.0, length * 0.8) * dt, hold.Nearest, Math.Max(hold.Nearest, hold.Range));
            hold.KeptAt = hold.KeptFrom + d / length * to;
            return;
        }

        hold.Distance = Math.Clamp(hold.Distance + ahead * MathF.Max(2f, hold.Distance * 0.8f) * dt, hold.Nearest, MathF.Max(hold.Nearest, hold.Range));
    }

    /// <summary>Each frame, each grid in a turret's hold (server's scene): the hold's velocity, most of the way (it is
    /// steered, not placed: it flies on the game's physics), its spin damped. A hold whose turret no longer runs (gone)
    /// lets go.</summary>
    [TractorLate]
    [MustHave(typeof(CubeGridComponent))]
    private static void HoldGrid(Entity entity, Writable<RigidBodyData> body)
    {
        try
        {
            if (HeldBy.IsEmpty || !HeldBy.TryGetValue(entity, out Hold hold))
                return;

            if (hold.Grid == null)
            {
                Unheld(entity, hold);
                return;
            }

            if (entity == hold.Grid && Interlocked.Increment(ref hold.Missed) > MissedLetGo)   // (frames, not the clock)
            {
                LetGo(hold, $"the {hold.Label} is gone (its frame hasn't run for {MissedLetGo} frames)");
                return;
            }

            Vector3 v = hold.Want;
            Vector3 turn = hold.Turn;
            if (turn != Vector3.Zero && entity != hold.Grid)   // (a grid jointed to it swings round with it, as the gun's)
            {
                WorldTransform pt = entity.Data.GetWorldTransform();
                v += Vector3.Cross(turn, (Vector3)(GravityGun.Centre(entity, in pt) - hold.Centre));
            }

            ref RigidBodyData rb = ref body.WritableValue;
            rb.LinearVelocity = Vector3.Lerp(rb.LinearVelocity, v, 0.3f);
            rb.AngularVelocity = turn != Vector3.Zero ? Vector3.Lerp(rb.AngularVelocity, turn, 0.3f) : rb.AngularVelocity * 0.9f;
        }
        catch (Exception e)
        {
            GravityLog.Failed("TractorTurret.HoldGrid", e);
        }
    }

    /// <summary>Every second while holding: the assembly looked at again (a joint broken, a limb shot off, a part added);
    /// jointed to a station, or a player sitting down in it, makes it let go. False when it let go.</summary>
    private static bool Regroup(Hold hold, long now)
    {
        hold.GroupAt = now;
        List<Entity> joined = GravityGrids.AssemblyOf(hold.Grid);
        Entity anchor = GravityGun.StationIn(joined);
        if (anchor != null)
        {
            LetGo(hold, $"it is jointed to a station now ('{GravityGun.GridName(anchor)}')");
            return false;
        }

        Entity pilot = GravityGrids.PilotOf(hold.Block.GetSession(), joined);
        if (pilot != null)
        {
            LetGo(hold, $"a player is at its controls ({pilot})");
            return false;
        }

        List<Entity> group = joined.Where(x => x == hold.Grid || (GravityGun.Loose(x) && x != hold.Own && !GravityGun.HoldsGrid(x)
                                                                  && (!HeldBy.TryGetValue(x, out Hold other) || other == hold))).ToList();
        foreach (Entity g in group)
            HeldBy[g] = hold;
        foreach (Entity g in hold.Group)
        {
            if (!group.Contains(g))
                Unheld(g, hold);
        }

        if (group.Count != hold.Group.Count)
            GravityLog.Say($"{hold.Label}: holds '{hold.Name}': {group.Count} grids jointed together now (were {hold.Group.Count})");
        hold.Group = group;
        return true;
    }

    /// <summary>How far along the line the first thing is that isn't the held assembly, a character or the turret itself,
    /// within length; null when nothing.</summary>
    private static double? Clear(Hold hold, Vector3D from, Vector3 way, float length, Vector3D lens)
    {
        IPhysics physics = hold.Block.GetSession().TryGet<IPhysics>();
        if (physics == null)
            return null;

        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        RayCastArgs args = new() { Position = from, Direction = way * length };
        physics.CastRay(hits, in args, default(CollisionPreset));
        double? best = null;
        for (int i = 0; i < buffer.Count; i++)
        {
            SweepQueryHit h = buffer[i];
            if ((h.Position - lens).Length() < hold.Skip)
                continue;

            Entity e = Entity.TryGetFromDataEntity(new DEntityContext(hold.Block.Scene, h.Body));
            Entity top = e?.GetTopLevelParent() ?? e;
            if (top != null && (hold.Group.Contains(top) || FreightPassesThrough(hold, top) || top.TryGet<CharacterHitReceiverComponent>() != null))
                continue;

            double d = (h.Position - from).Length();
            if (best == null || d < best)
                best = d;
        }

        return best;
    }

    /// <summary>What is in the beam's way (the turret's and the gun's: from where it leaves to where it holds), or null:
    /// the first thing on that line that isn't the held assembly or a character, past skipFrom from its start (its own
    /// head) and short of skipTo before its end (what touches the grip isn't in the way).</summary>
    internal static string InTheBeam(Entity of, List<Entity> group, Vector3D from, Vector3D to, float skipFrom, float skipTo)
    {
        IPhysics physics = of.GetSession().TryGet<IPhysics>();
        if (physics == null)
            return null;

        Vector3 line = (Vector3)(to - from);
        float length = line.Length();
        if (length <= skipFrom + skipTo)
            return null;

        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        RayCastArgs args = new() { Position = from, Direction = line };
        physics.CastRay(hits, in args, default(CollisionPreset));
        for (int i = 0; i < buffer.Count; i++)
        {
            SweepQueryHit h = buffer[i];
            double along = (h.Position - from).Length();
            if (along < skipFrom || along > length - skipTo)
                continue;

            Entity e = Entity.TryGetFromDataEntity(new DEntityContext(of.Scene, h.Body));
            Entity top = e?.GetTopLevelParent() ?? e;
            if (top != null && (group.Contains(top) || top.TryGet<CharacterHitReceiverComponent>() != null))
                continue;

            return top == null ? "something" : top.TryGet<CubeGridComponent>() != null ? $"'{GravityGun.GridName(top)}', {along:0.0} m along" : $"terrain or an object, {along:0.0} m along";
        }

        return null;
    }

    /// <summary>A beam's watch on its way (each BeamCheckEvery): false when it must let go, something having been in the
    /// way BlockedLetGo (BlockedChecks looks in a row: a freeze of the game counts as one); says in the log when it is
    /// blocked and when it clears.</summary>
    internal static bool BeamWatch(string beam, string name, string what, ref int blocked, out string why)
    {
        why = null;
        if (what == null)
        {
            if (blocked != 0)
                GravityLog.Say($"{beam}: the beam to '{name}' is clear again");
            blocked = 0;
            return true;
        }

        if (blocked++ == 0)
        {
            GravityLog.Say($"{beam}: something is in the beam's way to '{name}' ({what}): it lets go in {BlockedLetGo / 1000.0:0} s unless the way clears");
            return true;
        }

        if (blocked <= BlockedChecks)
            return true;

        why = $"something was in the beam's way for {BlockedLetGo / 1000.0:0} s ({what})";
        return false;
    }

    /// <summary>How fast the turret's own grid moves (still: nothing): what the beam holds is carried along with it.</summary>
    private static Vector3 Carried(Entity own) =>
        own != null && own.Scene != null && own.Data.TryGet<RigidBodyData>(out RigidBodyData rb) ? rb.LinearVelocity : Vector3.Zero;

    /// <summary>A world point in the turret block's own space.</summary>
    private static Vector3D ToBlock(Vector3D p, in WorldTransform wt) =>
        (Vector3D)Vector3.Transform((Vector3)(p - wt.Position), Quaternion.Inverse(wt.Orientation));

    /// <summary>A point in the turret block's own space, in the world.</summary>
    private static Vector3D FromBlock(Vector3D p, in WorldTransform wt) =>
        wt.Position + (Vector3D)Vector3.Transform((Vector3)p, wt.Orientation);

    /// <summary>Now and then (one turret's frame at a time): turrets gone (broken, ground down, out of the world)
    /// forgotten, letting go of what they held. Gone: out of the scene, or its frame hasn't run since the last look (since):
    /// its frames counted, not the clock (a freeze of the game isn't a turret going).</summary>
    private static void Clean(long since)
    {
        foreach (KeyValuePair<Entity, Hold> kv in Turrets)
        {
            if (kv.Key.Scene != null && kv.Value.UpdatedAt >= since)
                continue;

            LetGo(kv.Value, $"the {kv.Value.Label} is gone");
            Turrets.TryRemove(kv.Key, out _);
            WasShooting.TryRemove(kv.Key, out _);
            ShotAt.TryRemove(kv.Key, out _);
            Listening.TryRemove(kv.Key, out _);
        }

        foreach (Entity block in Broken.Keys)
        {
            if (block.Scene == null)
                Broken.TryRemove(block, out _);
        }
    }
}
