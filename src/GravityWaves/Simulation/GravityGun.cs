// Gravity Waves: the Gravity Wave Gun, the server's side (what moves grids acts in the server's scene only; in single
// player that is the same game).
// - Left click (the gun fires its harmless round): the beam takes the loose grid in its sights (the nearest dynamic grid
//   along the view, within 40 m), held at the distance it was taken, following the view (the camera's in first person,
//   the barrel's in third: GravityLink). Click again: it lets go, keeping its speed; putting the gun away lets go too.
//   One round a magazine: a round really fired takes (the game's ShotFiredSignal: with ammo, or in creative mode, which
//   supplies it); a press lets go (no round needed); with no ammo it takes nothing.
// - Each frame the grid's velocity is steered most of the way to its point (at most 20 m/s), its spin damped; while the
//   engineer flies (the jetpack) it is carried along at their speed too, so they can't outfly it (Carried).
// - It takes a grid's whole jointed assembly (hinges, rotors, pistons) and moves it as one. Not a station or anything
//   jointed to one, not an assembly a player pilots (it lets go if one sits down in it), at most 70 t divided by the
//   gravity there and 2200 t in none (GravityGrids). A refused shot flashes the beam red to the grid, a shot at nothing
//   flashes it into the air (the reason goes to the game's log).
// - Right click held (aiming down sights) while it holds a grid: the movement keys steer it, not the engineer: W/S push
//   it away or pull it in, A/D turn it, Q/E roll it, Shift + W/S tip it. The engineer's own movement and roll are held
//   back before the game applies them and put back late in the frame (Hush, Unhush); the jetpack's boost is held off.
//   Aimed at what a Tractor Beam Turret holds, the same keys steer that (TractorTurret.Assist).
// - Where the beam meets the grid (GravityGrip: its face, never its open middle) is its grip: the client draws the beam
//   to it, and a harmless spark round is fired into it every 0.12 s, so the game plays the hand welder's sparks there.
// - Something in the beam's way for 2 s makes it let go (TractorTurret.BeamWatch).
// Single player and a host's own gun: the client and server sides share GravityLink (one game process).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Damage;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;

namespace GridRobotics.Gravity;

/// <summary>The Gravity Wave Gun's server side (and the client's share in holding the engineer still).</summary>
public static partial class GravityGun
{
    private const float Range = 40f;   // m: how far the beam takes a grid
    private const float PullSpeed = 20f;   // m/s: at most
    private const float PullResponse = 5f;   // 1/s: how fast it is steered to its point
    private const float NearestHold = 3f;   // m: never nearer (nor nearer than its own half size + 1.5 m)
    private const float TurnRate = 30f * MathF.PI / 180f;   // rad/s: steering turns (30 degrees a second)
    private const long SparkEvery = 120;   // ms between spark rounds into the grip
    private const float TouchGap = 1.2f;   // m: its grip this near the muzzle, it may be touching its holder (not carried)
    private const float MaxCarry = 110f;   // m/s: what it is carried along at, at most (faster than an engineer flies)

    /// <summary>What the gun holds (one at a time: stage 1).</summary>
    private sealed class Held
    {
        public Entity Grid, Gun, Wielder;
        public string Name;
        public float Distance = -1f, Nearest = NearestHold;
        public long TickAt, SparkAt, StartedAt;
        public int Frames, Sparks;   // (Sparks: spark rounds fired into its grip: the first counts as the player's hit)
        public bool Steering;
        public bool CarrySaid;   // (the log's line, once a hold, when its holder's flight first carries it)
        public List<Entity> Group = new();   // the assembly it moves (the grid first, then the loose grids jointed to it)
        public float Mass;   // kg: the assembly's
        public long GroupAt;   // when the assembly was last looked at again
        public Vector3 Want, Turn;   // this frame's motion (the main grid's job sets it; the others follow)
        public Vector3D Centre;   // the main grid's centre this frame
        public GravityGrip Grip = new();   // where the beam holds it (stage 3: snapping to the nearest face)
        public long BeamCheckedAt;   // (its beam's watch for something in the way: TractorTurret.InTheBeam)
        public int Blocked;   // (looks in a row that found something in the beam's way: TractorTurret.BeamWatch)
    }

    private static volatile Held _held;
    private static long _toggledAt;
    private static ProjectileDefinition _sparkRound;
    private static int _sparks;
    private static readonly ConcurrentDictionary<Entity, long> ShotAt = new();   // each gun's last round really fired
    private static readonly ConcurrentDictionary<Entity, bool> PressLetGo = new();   // a press that let go: its round takes nothing
    private static readonly ConcurrentDictionary<Entity, bool> WasShooting = new();   // each gun's firing last frame
    private static readonly ConcurrentDictionary<Entity, bool> Listening = new();   // the guns listened to (their shots)
    private static long _listenCleanedAt;
    private static readonly ConcurrentDictionary<Entity, Vector3> Hushed = new();   // characters' held-back movement
    private static readonly ConcurrentDictionary<Entity, float> HushedRoll = new();   // and roll

    /// <summary>After the game has placed everything for the frame.</summary>
    [After(typeof(TransformsFinalized))]
    private class Late : JobGroup
    {
    }

    /// <summary>After the game has seen which characters' controls changed, before it applies them (walk input, then the
    /// jetpack's thrust and turn, all from ControlData).</summary>
    [After(typeof(CharacterMovementComponent.OnControlDataChanged))]
    [Before(typeof(CharacterMovementComponent.OnApplyControlData))]
    private class HushGroup : JobGroup
    {
    }

    /// <summary>Is this the Gravity Wave Gun (in the server's scene)? Known by its composition (GravityIds).</summary>
    public static bool IsGun(Entity entity) => entity?.GetComposition()?.Guid == GravityIds.GunServerComposition;

    /// <summary>A grid's centre of mass in the world (its origin if it has no mass properties).</summary>
    public static Vector3D Centre(Entity grid, in WorldTransform wt)
    {
        Vector3 com = grid.Data.TryGet<RigidBodyMassProperties>(out RigidBodyMassProperties mp) ? mp.CenterOfMass : Vector3.Zero;
        return wt.Position + (Vector3D)Vector3.Transform(com, wt.Orientation);
    }

    /// <summary>A grid's half size (its bounding box's half diagonal; 1 m if it has none).</summary>
    public static float SizeOf(Entity grid) =>
        grid.Data.TryGet<BoundingBoxData>(out BoundingBoxData bb) ? bb.BoundingBox.Size.Length() * 0.5f : 1f;

    /// <summary>A grid the gun may move: a grid, dynamic (not a station). (The Tractor Beam Turret's too.)</summary>
    internal static bool Loose(Entity grid)
    {
        if (grid?.TryGet<CubeGridComponent>() == null || grid.Scene == null || !grid.Data.Has<DynamicTag>())
            return false;

        GridPhysicsComponent physics = grid.TryGet<GridPhysicsComponent>();
        return physics == null || physics.GridMotionType == BodyArgs.Motion.Dynamic;
    }

    internal static float MassOf(Entity grid) =>
        grid.Data.TryGet<RigidBodyMassProperties>(out RigidBodyMassProperties mp) && mp.InvMass > 0f ? 1f / mp.InvMass : float.PositiveInfinity;

    internal static string GridName(Entity grid) => grid.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "the grid";

    // ---------------- left click: take, let go ----------------

    /// <summary>Each frame, each weapon: the Gravity Wave Gun (in the server's scene). A press (it starting to fire) lets
    /// go of what it holds, no round needed; a round really fired (OnShot) takes the grid in its sights, unless its press
    /// let go. One round a magazine: a grab takes a shot, then a reload; with no ammo it takes nothing.</summary>
    [Late]
    [MustHave(typeof(ProjectileWeaponBaseComponent))]
    private static void GunFrame(Entity entity)
    {
        try
        {
            bool shooting = entity.Get<ProjectileWeaponBaseComponent>().IsShooting;
            bool was = WasShooting.TryGetValue(entity, out bool w) && w;
            if (shooting != was)
                WasShooting[entity] = shooting;
            if (GravityLink.ClientSession == null || GravityLink.IsClient(entity) || !IsGun(entity))
                return;

            long now = GravityLink.Now;
            if (shooting && !was)
            {
                bool letGo = _held != null && now - _toggledAt >= 250;
                PressLetGo[entity] = letGo;
                if (letGo)
                {
                    _toggledAt = now;
                    LetGo("clicked again");
                }
            }
            else if (!shooting && was)
            {
                PressLetGo[entity] = false;
            }

            if (!ShotAt.TryRemove(entity, out long shot) || now - shot > 1000)
                return;

            if (_held != null || (PressLetGo.TryGetValue(entity, out bool pressLetGo) && pressLetGo) || now - _toggledAt < 250)
                return;   // (holding already, or its press let go: its round takes nothing)

            _toggledAt = now;
            Take(entity, now);
        }
        catch (Exception e)
        {
            GravityLog.Failed("GunFrame", e);
        }
    }

    /// <summary>Takes the loose grid in the gun's sights (the nearest along the view within Range that counts).</summary>
    private static void Take(Entity gun, long now)
    {
        Vector3D from;
        Vector3 dir;
        long viewAt;
        lock (GravityLink.Gate)
        {
            from = GravityLink.ViewFrom;
            dir = GravityLink.ViewForward;
            viewAt = GravityLink.ViewAt;
        }

        if (now - viewAt > 500)
        {
            GravityLog.Say("took nothing: no view from the client yet");
            return;
        }

        if (!Aim(gun, from, dir, out Vector3D at, out Entity grid, out Entity station))
        {
            if (station != null)
            {
                Refuse(at, now, $"won't take '{GridName(station)}': a station (a static grid)");
                return;
            }

            GravityLog.Say("took nothing: no loose grid in its sights within 40 m");
            GravityLink.FlashKind = 1;   // (a short flash of the beam into the air)
            GravityLink.FlashAt = now;
            return;
        }

        string name = GridName(grid);
        List<Entity> joined = GravityGrids.AssemblyOf(grid);
        Entity tractored = joined.FirstOrDefault(TractorTurret.HoldsGrid);   // (a Tractor Beam Turret's: not both beams on one)
        if (tractored != null)
        {
            Refuse(at, now, $"won't take '{name}': a tractor beam holds {(tractored == grid ? "it" : $"'{GridName(tractored)}', jointed to it")}");
            return;
        }

        Entity anchor = StationIn(joined);
        if (anchor != null)
        {
            Refuse(at, now, $"won't take '{name}': it is jointed to a station ('{GridName(anchor)}')");
            return;
        }

        Entity pilot = GravityGrids.PilotOf(gun.GetSession(), joined);
        if (pilot != null)
        {
            Refuse(at, now, $"won't take '{name}': a player is piloting it ({pilot})");
            return;
        }

        foreach (Entity x in joined)
        {
            string no = GravityLink.Refuses?.Invoke(x);
            if (no != null)
            {
                Refuse(at, now, $"won't take '{name}': {no}");
                return;
            }
        }

        List<Entity> group = joined.Where(x => x == grid || Loose(x)).ToList();   // (its assembly's loose grids: moved as one)
        float mass = group.Sum(MassOf);
        float g = GravityGrids.GravityAt(grid);
        float limit = GravityGrids.MaxMassAt(g);
        if (mass > limit)
        {
            Refuse(at, now, $"won't take '{name}': too heavy here ({mass / 1000f:0.#} t{(group.Count > 1 ? $", {group.Count} grids jointed together" : "")}; "
                            + $"up to {limit / 1000f:0.#} t in {g:0.##} g)");
            return;
        }

        Held held = new() { Grid = grid, Gun = gun, Name = name, StartedAt = now, TickAt = now, Group = group, Mass = mass, GroupAt = now };
        WorldTransform gridAt = grid.Data.GetWorldTransform();
        held.Nearest = MathF.Max(NearestHold, GravityGrids.ReachRound(group, Centre(grid, in gridAt)) + 1.5f);
        held.Distance = Math.Clamp((float)(at - from).Length(), held.Nearest, Range);
        GravityLink.HeldName = GravityLink.NameOf(grid);
        GravityLink.HoldId++;
        GravityLink.GripFound = false;
        _held = held;
        GravityLink.Holding = true;
        GravityLog.Say($"holds '{name}' ({mass / 1000f:0.#} t{(group.Count > 1 ? $", {group.Count} grids jointed together, moved as one" : "")}; "
                       + $"up to {limit / 1000f:0.#} t in {g:0.##} g) at {held.Distance:0.0} m (no nearer than {held.Nearest:0.0} m)");
    }

    /// <summary>A shot that may not take what it hit: the log says why, the beam flashes red to it.</summary>
    private static void Refuse(Vector3D at, long now, string why)
    {
        GravityLog.Say(why);
        GravityLink.FlashTo = at;
        GravityLink.FlashKind = 2;
        GravityLink.FlashAt = now;
    }

    /// <summary>A station (a static grid) in an assembly, if it has one: what's jointed to it can't be moved.</summary>
    internal static Entity StationIn(List<Entity> joined) =>
        joined.FirstOrDefault(x => x.TryGet<CubeGridComponent>() != null && x.Scene != null && !Loose(x));

    /// <summary>The loose grid the view is on, within Range: its hit point: the nearest hit that counts;
    /// terrain or a station in front of it hides it, characters (the player) are seen through. The nearest hit a station:
    /// false, with the station (refused: the red flash).</summary>
    private static bool Aim(Entity anyServerEntity, Vector3D from, Vector3 dir, out Vector3D at, out Entity grid, out Entity station)
    {
        at = default;
        grid = null;
        station = null;
        IPhysics physics = anyServerEntity.GetSession().TryGet<IPhysics>();
        if (physics == null)
            return false;

        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        RayCastArgs args = new() { Position = from + (Vector3D)(dir * 0.6f), Direction = dir * Range };
        physics.CastRay(hits, in args, default(CollisionPreset));
        double best = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            SweepQueryHit hit = buffer[i];
            double d = (hit.Position - from).LengthSquared();
            if (d >= best)
                continue;

            Entity e = Entity.TryGetFromDataEntity(new DEntityContext(anyServerEntity.Scene, hit.Body));
            Entity top = e?.GetTopLevelParent() ?? e;
            if (top == null)
            {
                best = d;   // (terrain in front: nothing behind it)
                grid = null;
                station = null;
                continue;
            }

            if (top.TryGet<CharacterHitReceiverComponent>() != null)
                continue;   // (a character: the player)

            best = d;
            bool isGrid = top.TryGet<CubeGridComponent>() != null;
            grid = isGrid && Loose(top) ? top : null;
            station = isGrid && grid == null ? top : null;
            at = hit.Position;
        }

        return grid != null;
    }

    /// <summary>Does the gun hold this grid (it, or a grid of its assembly)? (The Tractor Beam Turret takes none of it.)</summary>
    internal static bool HoldsGrid(Entity grid)
    {
        Held held = _held;
        return held != null && grid != null && (held.Grid == grid || held.Group.Contains(grid));
    }

    /// <summary>Lets the grid go (it keeps its speed: thrown), saying why.</summary>
    private static void LetGo(string why)
    {
        Held held = _held;
        if (held == null)
            return;

        _held = null;
        GravityLink.Holding = false;
        GravityLink.GripFound = false;
        GravityLog.Say($"let go of '{held.Name}' ({why}) after {held.Frames} frames");
    }

    // ---------------- right click: steering's switch ----------------

    /// <summary>Each frame, each hand gun: the Gravity Wave Gun aimed down its sights (the server's reading: the client's
    /// copy of the gun never reads it) is steering's switch.</summary>
    [Late]
    [MustHave(typeof(GunToolComponent))]
    private static void AimFrame(Entity entity)
    {
        try
        {
            if (GravityLink.ClientSession == null || GravityLink.IsClient(entity) || !IsGun(entity))
                return;

            Listen(entity);
            if (entity.Get<GunToolComponent>().IsAimingDownSights)
            {
                GravityLink.ServerAimedAt = GravityLink.Now;
                if (_held == null)
                    TractorTurret.Assist(entity, GravityLink.Now);   // (holding nothing itself: its keys steer what a turret holds)
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("AimFrame", e);
        }
    }

    /// <summary>Listens to a server's gun's shots (once a gun; the guns gone forgotten now and then).</summary>
    private static void Listen(Entity gun)
    {
        if (!Listening.TryAdd(gun, true))
            return;

        ProjectileWeaponBaseComponent.ShotFiredSignal.Subscribe(gun, OnShot);
        long now = GravityLink.Now;
        if (now - _listenCleanedAt < 30000)
            return;

        _listenCleanedAt = now;
        foreach (Entity e in Listening.Keys)
        {
            if (e.Scene == null)
            {
                Listening.TryRemove(e, out _);
                ShotAt.TryRemove(e, out _);
                PressLetGo.TryRemove(e, out _);
            }
        }
    }

    /// <summary>A round really fired from a server's gun (the game's ShotFiredSignal, raised once the round has left its
    /// magazine: with ammo, or in creative mode): noted for GunFrame's take.</summary>
    private static void OnShot(Entity gun)
    {
        ShotAt[gun] = GravityLink.Now;
        GravityLog.Once("gun-shot", "the gun's round fired (the game's ShotFiredSignal): a grab takes a round");
    }

    // ---------------- who holds it: put away, let go ----------------

    /// <summary>Each character in the server's scene while a grid is held: the one whose hand holds the gun that took it
    /// becomes its wielder; once the wielder's hand holds no Gravity Wave Gun (swapped off on the hotbar, holstered), it
    /// lets go. (A gun put away and drawn again is a new entity: the wielder is what lasts.)</summary>
    [Late]
    [MustHave(typeof(CharacterMovementComponent))]
    private static void Wielder(Entity entity)
    {
        try
        {
            Held held = _held;
            if (held == null || GravityLink.IsClient(entity))
                return;

            Entity tool = entity.TryGet<ToolsComponent>()?.CurrentTool;
            if (held.Wielder == null)
            {
                if (tool != null && tool == held.Gun)
                    held.Wielder = entity;
                return;
            }

            if (entity == held.Wielder && !IsGun(tool))
                LetGo($"the gun was put away: the wielder's hand holds {(tool == null ? "nothing" : GravityLink.NameOf(tool))}");
        }
        catch (Exception e)
        {
            GravityLog.Failed("Wielder", e);
        }
    }

    // ---------------- the hold ----------------

    /// <summary>Each frame, the held grid (server's scene): its velocity most of the way to what takes its centre to the
    /// point along the view at the hold's distance (at most PullSpeed), its spin damped; while steering, the keys move
    /// that point along the view (W/S) or turn it about the view's axes (A/D, Q/E, Shift + W/S). Its grip and sparks.</summary>
    [Late]
    [MustHave(typeof(CubeGridComponent))]
    private static void Hold(Entity entity, Writable<RigidBodyData> body)
    {
        try
        {
            Held held = _held;
            if (held == null)
                return;

            if (entity != held.Grid)
            {
                if (held.Group.Contains(entity))
                    Follow(held, entity, body);   // (a grid jointed to it: moved with it)
                return;
            }

            if (!Loose(entity))
            {
                LetGo("it is gone or no longer loose (made a station?)");
                return;
            }

            long now = GravityLink.Now;
            if (now - held.GroupAt > 1000 && !Regroup(held, now))
                return;
            float dt = Math.Clamp((now - held.TickAt) / 1000f, 0f, 0.1f);
            held.TickAt = now;
            WorldTransform wt = entity.Data.GetWorldTransform();
            Vector3D centre = Centre(entity, wt);
            GravityLink.HeldCentre = centre;   // (the client finds its copy of the grid by where it is)
            GravityLink.HeldAt = now;
            Vector3D from;
            Vector3 forward, up, right;
            long viewAt;
            lock (GravityLink.Gate)
            {
                from = GravityLink.ViewFrom;
                forward = GravityLink.ViewForward;
                up = GravityLink.ViewUp;
                right = GravityLink.ViewRight;
                viewAt = GravityLink.ViewAt;
            }

            if (now - viewAt > 500)
                return;   // (no view: it drifts on as it was)

            Vector3 turn = Vector3.Zero;
            bool steering = now - GravityLink.ServerAimedAt < 200;
            if (steering != held.Steering)
            {
                held.Steering = steering;
                GravityLog.Once("steering", "steering: right click held, the keys steer what it holds");
            }

            if (steering)
                turn = Steer(held, now, dt, forward, up, right);
            turn += LookTurn(now, dt, up, right);   // (Grid Robotics: Shift + mouse)

            Vector3D target = from + (Vector3D)(forward * held.Distance);
            Vector3 want = (Vector3)(target - centre) * PullResponse;
            if (want.Length() > PullSpeed)
                want = Vector3.Normalize(want) * PullSpeed;
            // carried along with its holder while they fly, as a Tractor Beam Turret's hold is with its ship: the pull
            // alone (20 m/s at most) falls behind a boosting engineer, who would fly into the grid
            Vector3 carried = Carried(held, wt);
            want += carried;
            if (carried != Vector3.Zero && !held.CarrySaid)
            {
                held.CarrySaid = true;
                GravityLog.Say($"carries '{held.Name}' along with its holder in flight (their {carried.Length():0.0} m/s on top of the pull)");
            }

            held.Want = want;
            held.Turn = turn;
            held.Centre = centre;
            ref RigidBodyData rb = ref body.WritableValue;
            rb.LinearVelocity = Vector3.Lerp(rb.LinearVelocity, want, 0.35f);
            rb.AngularVelocity = turn != Vector3.Zero ? Vector3.Lerp(rb.AngularVelocity, turn, 0.35f) : rb.AngularVelocity * 0.9f;
            if (++held.Frames % 600 == 1)
                GravityLog.Say($"holds '{held.Name}': {held.Distance:0.0} m out, {(target - centre).Length():0.00} m off its point, moving {rb.LinearVelocity.Length():0.0} m/s");
            Grip(held, entity, wt, centre, now);
        }
        catch (Exception e)
        {
            GravityLog.Failed("Hold", e);
        }
    }

    /// <summary>How fast its holder flies (their body's velocity), for what the gun holds to be carried along at: only on
    /// the jetpack, and not while its grip is near enough to the muzzle for the grid to touch them. Standing on it (or on
    /// anything moving), or pushed by it, their speed is the grid's own, and carried along by that it would push itself on
    /// faster and faster; at most MaxCarry.</summary>
    private static Vector3 Carried(Held held, in WorldTransform wt)
    {
        Entity who = held.Wielder;
        if (who == null || who.Scene == null)
            return Vector3.Zero;

        if (who.TryGet<CharacterMovementComponent>()?.CurrentMovementState != CharacterMovementState.Jetpack)
            return Vector3.Zero;

        if (!who.Data.TryGet<RigidBodyData>(out RigidBodyData body))
            return Vector3.Zero;

        if (held.Grip.Has)
        {
            Vector3D muzzle;
            lock (GravityLink.Gate)
            {
                muzzle = GravityLink.Muzzle;
            }

            Vector3D grip = wt.Position + (Vector3D)Vector3.Transform(held.Grip.Local, wt.Orientation);
            if ((grip - muzzle).Length() < TouchGap)
                return Vector3.Zero;
        }

        Vector3 v = body.LinearVelocity;
        float speed = v.Length();
        return speed > MaxCarry ? v * (MaxCarry / speed) : v;
    }

    /// <summary>A grid jointed to the held one, each frame: the main grid's velocity, plus its turn's at this grid's centre
    /// (a body's velocity is its centre of mass's, its spin in the world's axes), so the assembly moves and turns as one.</summary>
    private static void Follow(Held held, Entity part, Writable<RigidBodyData> body)
    {
        WorldTransform wt = part.Data.GetWorldTransform();
        Vector3 v = held.Want;
        if (held.Turn != Vector3.Zero)
            v += Vector3.Cross(held.Turn, (Vector3)(Centre(part, in wt) - held.Centre));
        ref RigidBodyData rb = ref body.WritableValue;
        rb.LinearVelocity = Vector3.Lerp(rb.LinearVelocity, v, 0.35f);
        rb.AngularVelocity = held.Turn != Vector3.Zero ? Vector3.Lerp(rb.AngularVelocity, held.Turn, 0.35f) : rb.AngularVelocity * 0.9f;
    }

    /// <summary>Every second while holding: the assembly looked at again (a joint broken, a limb shot off, a part added),
    /// and a player sitting down in it makes the gun let go. False when it let go.</summary>
    private static bool Regroup(Held held, long now)
    {
        held.GroupAt = now;
        List<Entity> joined = GravityGrids.AssemblyOf(held.Grid);
        Entity anchor = StationIn(joined);
        if (anchor != null)
        {
            LetGo($"it is jointed to a station now ('{GridName(anchor)}')");
            return false;
        }

        Entity pilot = GravityGrids.PilotOf(held.Grid.GetSession(), joined);
        if (pilot != null)
        {
            LetGo($"a player is at its controls ({pilot})");
            return false;
        }

        foreach (Entity x in joined)
        {
            string no = GravityLink.Refuses?.Invoke(x);
            if (no != null)
            {
                LetGo(no);
                return false;
            }
        }

        List<Entity> group = joined.Where(x => x == held.Grid || Loose(x)).ToList();
        if (group.Count != held.Group.Count)
            GravityLog.Say($"holds '{held.Name}': {group.Count} grids jointed together now (were {held.Group.Count})");
        held.Group = group;
        return true;
    }

    /// <summary>The steering keys (from the client's character, while right click is held): W/S move the hold's point
    /// along the view, A/D turn it about the view's up, Q/E roll it about its forward, Shift + W/S tip it about its right.
    /// Returns the spin they ask for.</summary>
    private static Vector3 Steer(Held held, long now, float dt, Vector3 forward, Vector3 up, Vector3 right)
    {
        Vector3 move;
        float roll;
        bool shift;
        long keysAt;
        lock (GravityLink.Gate)
        {
            move = GravityLink.Move;
            roll = GravityLink.Roll;
            shift = GravityLink.Shift;
            keysAt = GravityLink.KeysAt;
        }

        Vector3 turn = Vector3.Zero;
        if (now - keysAt >= 300)
            return turn;

        float ahead = Math.Clamp(-move.Z, -1f, 1f);   // W +1, S -1 (ControlData: backward minus forward)
        float aside = Math.Clamp(move.X, -1f, 1f);   // D +1, A -1
        float spin = MathF.Abs(roll) > 0.001f ? MathF.Sign(roll) : 0f;   // E +1, Q -1 (the keys give +-0.025)
        if (ahead != 0f && !shift)
            held.Distance = Math.Clamp(held.Distance + ahead * MathF.Max(2f, held.Distance * 0.8f) * dt, held.Nearest, Range);
        if (ahead != 0f && shift)
            turn -= right * (ahead * TurnRate);   // W: its top away from you
        if (aside != 0f)
            turn -= up * (aside * TurnRate);   // A: to the left
        if (spin != 0f)
            turn += forward * (spin * TurnRate);   // E: clockwise as you see it
        return turn;
    }

    private const float LookGain = 1f;   // the grid turns as far as the view would have (radians for radians)

    /// <summary>Shift held (Grid Robotics): the mouse turns what the gun holds about the view's up (left and right) and
    /// right (up and down), as far as the view would have turned (its look, taken from the engineer by Hush).</summary>
    private static Vector3 LookTurn(long now, float dt, Vector3 up, Vector3 right)
    {
        float pitch, yaw;
        lock (GravityLink.Gate)
        {
            pitch = GravityLink.LookX;
            yaw = GravityLink.LookY;
            GravityLink.LookX = GravityLink.LookY = 0f;
            if (now - GravityLink.LookAt > 150)
                return Vector3.Zero;
        }

        if (dt <= 0f || (pitch == 0f && yaw == 0f))
            return Vector3.Zero;

        GravityLog.Once("look-turn", "Shift held: the mouse turns what the gun holds");
        return (-up * yaw - right * pitch) * (LookGain / dt);
    }

    /// <summary>Each frame while holding: where the beam holds the grid (GravityGrip: on the line from the muzzle to its
    /// centre, or snapped to its nearest face where that line misses), handed to the client in the grid's own axes; every
    /// SparkEvery a spark round fired along the beam into it, so the game's welder sparks fly there.</summary>
    private static void Grip(Held held, Entity grid, in WorldTransform wt, Vector3D centre, long now)
    {
        Vector3D muzzle;
        long muzzleAt;
        lock (GravityLink.Gate)
        {
            muzzle = GravityLink.Muzzle;
            muzzleAt = GravityLink.MuzzleAt;
        }

        if (now - muzzleAt > 500)
            return;

        held.Grip.Update(grid, held.Group, in wt, centre, muzzle, held.Name);
        GravityLink.GripLocal = held.Grip.Local;
        GravityLink.GripFound = held.Grip.Has;
        GravityLink.GripAt = now;

        // something in the beam's way (from the muzzle to its grip, as it is drawn) for 2 s: it lets go (the turret's
        // beam the same)
        if (now - held.BeamCheckedAt >= TractorTurret.BeamCheckEvery)
        {
            held.BeamCheckedAt = now;
            Vector3D end = held.Grip.Has ? wt.Position + (Vector3D)Vector3.Transform(held.Grip.Local, wt.Orientation) : centre;
            string what = TractorTurret.InTheBeam(grid, held.Group, muzzle, end, 0.3f, 0.5f);
            if (!TractorTurret.BeamWatch("gravity gun", held.Name, what, ref held.Blocked, out string why))
            {
                LetGo(why);
                return;
            }
        }

        if (!held.Grip.Has || now - held.SparkAt < SparkEvery)
            return;

        held.SparkAt = now;
        Vector3D at = wt.Position + (Vector3D)Vector3.Transform(held.Grip.Local, wt.Orientation);
        Vector3 line = (Vector3)(at - muzzle);
        float length = line.Length();
        if (length > 0.05f && held.Wielder != null)
            Spark(held.Wielder, grid, at, line / length, held.Sparks++ == 0);
    }

    /// <summary>One spark round into a point on the grid along the beam's way, from 0.75 m short of it, fired by the
    /// game's projectile system; the game plays its impact effect (the welder's sparks, sprayed out of the surface) there, in
    /// every player's view. A hold's first (hit: true) is the shooter's shot (the gun's wielder, a Tractor Beam Turret's
    /// block), so it counts as their hit: the game's hit marker, once as the beam takes hold. The others are the held
    /// grid's own (it has no weapon of its own, so they count as no one's hit: one hit marker a hold).</summary>
    internal static void Spark(Entity wielder, Entity grid, Vector3D at, Vector3 way, bool hit = false)
    {
        Entity source = hit ? wielder : grid;
        if (source == null || source.Scene == null)
            return;

        if (_sparkRound == null && !Singleton<DefinitionManager>.Instance.TryGetDefinition<ProjectileDefinition>(GravityIds.SparkRound, out _sparkRound))
        {
            GravityLog.Once("no-sparks", $"sparks: the spark round {GravityIds.SparkRound} isn't loaded (the mod's content missing?)");
            return;
        }

        IProjectileSystem system = grid.GetSession().TryGet<IProjectileSystem>();
        if (system == null)
            return;

        Vector3 side = Vector3.Normalize(Vector3.Cross(way, MathF.Abs(way.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        WorldTransform shot = new(at - (Vector3D)(way * 0.75f), Quaternion.CreateFromForwardUp(way, side));
        WorldTransform frame = source.Data.GetWorldTransform();
        Quaternion inverse = Quaternion.Inverse(frame.Orientation);
        RelativeTransform offset = new((Vector3)Vector3D.Transform(shot.Position - frame.Position, inverse), inverse * shot.Orientation);
        system.ShootProjectile(_sparkRound, offset, source);
        if (++_sparks == 1)
            GravityLog.Say("sparks: the first spark round fired into the grip");
    }

    // ---------------- the engineer held still while steering ----------------

    /// <summary>Each character, before the game applies its controls: the wielder of the Gravity Wave Gun, aimed down
    /// sights while it holds a grid (server: its own gun's reading; client: the local player, aimed as the server reads
    /// it). On the client its keys go to the hold (ControlData: Movement, Rotation's roll; sprint for Shift). In both
    /// scenes its movement and roll are zeroed (the mouse's look kept) and its jetpack boost held off, so it neither walks
    /// nor flies nor rolls while you steer; Unhush puts them back late in the frame.</summary>
    [HushGroup]
    [MustHave(typeof(CharacterMovementComponent))]
    private static void Hush(Entity entity, Writable<ControlData> control, Writable<AdvancedCharacterControlData> flags)
    {
        try
        {
            Held held = _held;
            bool client = GravityLink.IsClient(entity);
            long now = GravityLink.Now;
            bool assisting = now - GravityLink.AssistAt < 300;   // (its keys steering what a Tractor Beam Turret holds)
            if (held == null && !assisting)
                return;

            // (Grid Robotics: Shift held while the gun holds a grid: the mouse turns the grid, the view stays still)
            bool turning = held != null && entity.Data.TryGet<AdvancedCharacterControlData>(out AdvancedCharacterControlData sprint) && sprint.IsSprinting;
            if (client)
            {
                if (entity != GravityLink.ClientCharacter || !GravityLink.ClientGunInHand
                    || (now - GravityLink.ServerAimedAt >= 150 && !(turning && GravityLink.Holding)))
                    return;
            }
            else
            {
                Entity tool = entity.TryGet<ToolsComponent>()?.CurrentTool;
                if (!IsGun(tool) || (!tool.Get<GunToolComponent>().IsAimingDownSights && !turning) || (!assisting && entity != held.Wielder))
                    return;
            }

            ref ControlData data = ref control.WritableValue;
            Vector3 movement = data.Movement;
            float roll = data.Rotation.Z;
            if (client)
            {
                bool shift = entity.Data.TryGet<AdvancedCharacterControlData>(out AdvancedCharacterControlData advanced) && advanced.IsSprinting;
                lock (GravityLink.Gate)
                {
                    GravityLink.Move = movement;
                    GravityLink.Roll = roll;
                    GravityLink.Shift = shift;
                    GravityLink.KeysAt = now;
                }
            }

            Hushed[entity] = movement;
            HushedRoll[entity] = roll;
            data.Movement = Vector3.Zero;
            if (turning)
            {
                if (client)
                {
                    lock (GravityLink.Gate)
                    {
                        GravityLink.LookX += data.Rotation.X;
                        GravityLink.LookY += data.Rotation.Y;
                        GravityLink.LookAt = now;
                    }
                }

                data.Rotation = Vector3.Zero;   // (the view stays still: the mouse turns the grid)
            }
            else
            {
                data.Rotation = new Vector3(data.Rotation.X, data.Rotation.Y, 0f);
            }
            if (entity.Data.TryGet<AdvancedCharacterControlData>(out AdvancedCharacterControlData boost) && boost.IsBoosting)
                flags.WritableValue.IsBoosting = false;   // (Shift + W asks for the jetpack's boost; cleared, its charge stops)
        }
        catch (Exception e)
        {
            GravityLog.Failed("Hush", e);
        }
    }

    /// <summary>Late in the frame, each character Hush zeroed gets its movement and roll back (unless its controls were
    /// written since), so keys still held are read again next frame, and it walks on once you stop steering.</summary>
    [Late]
    [MustHave(typeof(CharacterMovementComponent))]
    private static void Unhush(Entity entity, Writable<ControlData> control)
    {
        try
        {
            if (!Hushed.TryRemove(entity, out Vector3 movement))
                return;

            HushedRoll.TryRemove(entity, out float roll);
            ref ControlData data = ref control.WritableValue;
            if (data.Movement == Vector3.Zero && data.Rotation.Z == 0f)
            {
                data.Movement = movement;
                data.Rotation = new Vector3(data.Rotation.X, data.Rotation.Y, roll);
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("Unhush", e);
        }
    }
}
