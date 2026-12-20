using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Movement;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Parked and flying bodies.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        // parked: it stands where it is (its NPC's AI rests); it still turns its torso, head and guns and fires
        public bool Parked, WasParked;
        // asked to stay (P, or the Mech Command Pad's Stay): parked once it is on the ground (in the air it comes down first);
        // boarding: a player within BoardReach of its seat, so it holds still for them whatever its orders
        public bool StayWanted, Boarding;
        public bool Held => Parked || Boarding || Anchored || Mindless || RigHold || Static;   // (Anchored: a hand landing gear holding on, GridNpcGears.cs; Mindless: no Mecha Brain, GridNpcBrain.cs)
        public double BoardSeenAt = -100;   // when a player was last near its seat
        // flying: its NPC carried through the air by its thrusters (the mod's flight, not the NPC's walking)
        public bool Flying, AiStoppedForFlight; public double FlyT, TookOffAt, LandedAt = -100, NoLiftToldAt = -100, ParkToldAt = -100;
        public Vector3D FlyPos; public Vector3 FlyVel, FlyAcc, FlyG, FlyUp = Vector3.Up, FlyHeading;   // its place (its feet), velocity, acceleration, the gravity there
        public List<BodyThruster> Thrusters = new(); public double ThrustersAt = -100; public float Mass, LiftRatio;
        public Vector3 PilotMove; public double PilotMoveT = -100;      // the pilot's keys (world): WASD and Space/C
        public Vector3D? FlyGoal; public bool FlyGoalLand; public double FlyGoalT = -100;   // where its own AI flies it, and whether to land there
        public FlightPose Pose = new();
        public bool FlightLogged, ThrustersLogged;
        // in the air on the game's physics: its grids simulated, sent each step to their place in its pose
        public bool OnPhysics; public int CollisionGroup; public bool AirLogged, PhysicsHeld;
        public Vector3D Sent0, Sent1; public int SentN;              // where its torso grid was sent the last two steps
        // its turn in the air (about its centre of mass); turned by its gyroscopes toward its pilot's aim, as a ship
        public Quaternion FlyRot = Quaternion.Identity; public Vector3 FlyTurn; public bool GyroSteer;
        public Vector3 ComLocal; public float GyroTorque, Inertia = 1f;   // its centre of mass (its own frame), gyroscopes, inertia
        public bool GyroLogged, PhysicsLogged, FlightLoggedGyro, MetLogged, LagLogged; public int MetTicks;
        // on the physics its joints' own motors are off (MotorsOff: the joints switched off, to switch back on); in flight
        // its pose is one its joints can take (PoseOnJoints: eased in and out off the physics, each jointed part's turn
        // about its axis as last posed)
        public readonly HashSet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockComponent> MotorsOff = new();
        // ... and its hinges' limits lifted (the physics' own, as they were, to put back): its pose bends them
        public readonly Dictionary<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockComponent, (float Min, float Max)> LimitsOff = new();
        public bool LimitsLogged;
        public float JointBlend; public float[] FlyJoint; public bool FlyJointSet, MotorsLogged, JointPoseLogged, ArmClearLogged;
        public double LandDiagFor = -1; public int LandDiagStage, LandDiagN;   // what leans after a landing (logged)
        public bool FeltLogged, UprightLogged; public double UprightAt = -100;   // the game's gravity on its NPC; kept upright to it
    }

    /// <summary>A thruster on a body: its part, how hard it may push (its own max, as its power and the air let it), which
    /// way (its push in the body's upright frame), how hard it is set to push now (its override: its flames).</summary>
    sealed class BodyThruster
    {
        public int Part; public Entity Block; public ThrusterComponent Comp; public Base6Directions.Direction Dir; public StringId Class;
        public float Max; public Vector3 Local; public float Set = -1f;
    }

    /// <summary>
    /// How the legs, arms and torso move in flight: each a spring toward where it would hang, swung by the body's
    /// acceleration (they lag it: legs trail back as it pushes forward, swing out as it turns) and by its legs' own
    /// thrusters (pushed, held back by their joints); the whole body leaning into its flight about its torso.
    /// </summary>
    sealed class FlightPose
    {
        public float Blend;                                       // 0 walking .. 1 flying (eased in on lift-off, out on landing)
        public readonly float[] HipP = new float[2], HipPV = new float[2], HipR = new float[2], HipRV = new float[2];   // each leg (0 left, 1 right): pitch (+ forward), roll (+ out)
        public float Knee, KneeV, ArmP, ArmPV;                    // knees bent (+), free arms swung (+ forward)
        public float LeanP, LeanPV, LeanR, LeanRV;                // the body's lean: pitch (+ forward), roll (+ to its right)
        public bool JointOnly;                                    // in flight: a limb swings only about its own joint (on the physics it can't do more)
        public Vector3 AccF, VelF;                                // its acceleration and velocity, smoothed (world): the springs follow these
        public readonly Vector3[] PushF = new Vector3[2];         // each leg's own thrusters' push, smoothed (its frame)
        public Vector3 TurnF;                                     // its turning, smoothed (world, rad/s): the legs lag a pitch
        public float SwayT;                                       // time in the air: the slow idle sway
        public float LowTwist, LowTwistV;                         // its hips and legs turned about its waist (+ left), trailing its turning
        public Vector3 TurnLocal;                                 // its turning in its own frame (rad/s, smoothed): the limp arms lag it
    }

    // ---------- tuning ----------
    static bool FlightOn => Tuning.B("grid_npc_flight", true);
    static float FlySpeed => Tuning.F("grid_npc_fly_speed", 30f);             // m/s level
    static float ClimbSpeed => Tuning.F("grid_npc_climb_speed", 12f);         // m/s up or down
    static float MaxFlySpeed => Math.Clamp(Tuning.F("grid_npc_max_speed", 295f), 50f, 300f);   // m/s: a flying body's top speed, falling too
    static bool _maxFlyLogged;
    static float FlyBoost => Math.Clamp(Tuning.F("grid_npc_fly_boost", 300f), 30f, 300f);   // m/s at most with Shift held (its thrusters at full; a piloted ship's cap)
    static float FlyLean => Tuning.F("grid_npc_fly_lean_deg", 20f) * MathF.PI / 180f;
    static bool FlyPhysicsOn => Tuning.B("grid_npc_fly_physics", true);         // in the air on the game's physics
    static bool GyroSteerOn => Tuning.B("grid_npc_gyro_steer", true);           // a pilot turns it with its gyroscopes
    // its fastest turn (rad/s): as fast as its gyroscopes get it turning (their torque: TurnBody), within the physics'
    // ceiling (its grids are placed at up to 10 rad/s); tuning grid_npc_gyro_turn_deg > 0 caps it lower
    static float GyroTurnCap { get { float deg = Tuning.F("grid_npc_gyro_turn_deg", 0f); return deg > 0f ? MathF.Min(deg * MathF.PI / 180f, 7f) : 7f; } }
    static float PilotSink => Tuning.F("grid_npc_pilot_sink", 3f);             // m/s: a piloted body in gravity comes down this fast with Space let go
    const float LiftOff = 1.08f;   // its thrusters' lift over its weight to take off (a little over: it climbs, not hangs)
    const int BodySubsystem = 2;   // its grids' collision subsystem: they never hit each other

    // ================================================================= parked
    static readonly ConcurrentDictionary<Entity, Entity> SeatGridNpcs = new();   // (server) a body's cockpit grid -> its NPC
    static readonly ConcurrentDictionary<Entity, int> ParkPresses = new();      // NPC -> park switch presses not yet applied
    static readonly ConcurrentDictionary<Entity, byte> ParkedNpcs = new();
    static readonly ConcurrentQueue<(Vector3D From, Vector3 Dir)> ParkLooks = new();   // (client -> server) P pressed on foot, looking along this
    static bool _parkKeyWasDown;

    /// <summary>Is this body NPC holding still (any thread): parked, or waiting for a player boarding it?</summary>
    internal static bool IsParked(Entity npc) => npc != null && ParkedNpcs.ContainsKey(npc);

    /// <summary>Is this body NPC in the air (simulation thread)?</summary>
    internal static bool IsFlying(Entity npc) => Bodies.FirstOrDefault(x => x.Npc == npc)?.Flying ?? false;

    /// <summary>How near a player must be to a body's seat for it to wait for them (m: the Mech Command Pad's boarding hold).</summary>
    static float BoardReach => Tuning.F("grid_npc_board_reach", 5f);

    /// <summary>Server: the Mech Command Pad's Stay (true) or Follow/roam (false) for this NPC's body, if it has one. In the
    /// air it comes down first, then parks.</summary>
    internal static void SetStay(Entity npc, bool stay)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc);
        if (b != null && b.Ally) b.StayWanted = stay;
    }

    /// <summary>Server: the Mech Command Pad's Park (true: parked, one of its feet locks, as its pilot's P does) or any
    /// other move order (false: its feet free; Stay keeps it standing).</summary>
    internal static void SetFeetPark(Entity npc, bool park)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc);
        if (b == null || !b.Ally) return;
        if (park) { b.StayWanted = true; b.FeetPark = true; }
        else b.FeetPark = false;
    }

    /// <summary>Server: the ally NPC whose body this grid (a top-level grid) is part of, or null.</summary>
    internal static Entity AllyNpcOfGrid(Entity grid)
    {
        if (grid == null) return null;
        foreach (var b in Bodies)
            if (b.Ready && b.Ally && b.Grids != null && b.Grids.Contains(grid)) return b.Npc;
        return null;
    }

    /// <summary>Server: the top-level entities on a ray (from, along dir: its length the reach), nearest first.</summary>
    internal static List<Entity> AlongRay(Session server, Vector3D from, Vector3 dir)
    {
        var found = new List<(double D, Entity E)>();
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return new List<Entity>();
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = dir };
        physics.CastRay(hits, in args, default(CollisionPreset));
        for (int i = 0; i < buffer.Count; i++)
        {
            Entity e = null;
            try { e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, buffer[i].Body)); } catch { }
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null) found.Add(((buffer[i].Position - from).LengthSquared(), top));
        }
        return found.OrderBy(x => x.D).Select(x => x.E).Distinct().ToList();
    }

    static List<Vector3D> _playerSpots = new();
    static long _playerSpotsFrame = -1000;

    /// <summary>Server: where the players' characters are (alive, not one of the mod's NPCs), read every 10 frames.</summary>
    static List<Vector3D> PlayerSpots(Session server)
    {
        if (_frame - _playerSpotsFrame < 10) return _playerSpots;
        _playerSpotsFrame = _frame;
        var spots = new List<Vector3D>();
        try
        {
            foreach (var e in server.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>())
            {
                try
                {
                    if (Humanoids.FactionOf(e) != null || !(e.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>()?.IsAlive ?? false)) continue;
                    spots.Add(e.Data.GetWorldTransform().Position);
                }
                catch { }
            }
        }
        catch { }
        return _playerSpots = spots;
    }

    /// <summary>The NPC whose body's cockpit grid this is, or null (server).</summary>
    internal static Entity SeatGridNpcOf(Entity grid) => grid != null && SeatGridNpcs.TryGetValue(grid, out var npc) ? npc : null;

    /// <summary>A body's park switch pressed (its cockpit's parking brake key, or P looking at it).</summary> feet:
    /// pressed by its pilot at its controls (or its foot gear's own Lock): parked, one of its feet locks. Nothing else
    /// locks a foot.
    internal static void PressPark(Entity npc, bool feet = false)
    {
        if (feet) ParkFeetAsked[npc] = true;
        ParkPresses.AddOrUpdate(npc, 1, (_, n) => n + 1);
    }
    static readonly ConcurrentDictionary<Entity, bool> ParkFeetAsked = new();   // NPC -> its last park press was its pilot's

    /// <summary>Client frame: P pressed on foot (the game's window in front) asks to park or unpark the body looked at.</summary>
    static void ReadParkKey()
    {
        bool down = KeyDown(0x50);
        bool pressed = down && !_parkKeyWasDown;
        _parkKeyWasDown = down;
        // (not with a terminal up: a "p" typed in a name there parked the mech looked at)
        if (!pressed || RigUi.TerminalOpen || !World.HasCamera || World.PlayerSeated || Bodies.Count == 0) return;
        ParkLooks.Enqueue((World.CameraPos, World.CameraForward));
    }

    /// <summary>Server: P looked along a ray: the first of your bodies on it (within 40 m) is parked or unparked.</summary>
    static void ApplyParkLooks(Session server)
    {
        while (ParkLooks.TryDequeue(out var look))
        {
            var physics = server.TryGet<IPhysics>();
            if (physics == null) continue;
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = look.From, Direction = look.Dir * 40f };
            physics.CastRay(hits, in args, default(CollisionPreset));
            Body found = null;
            double best = double.MaxValue;
            for (int i = 0; i < buffer.Count; i++)
            {
                Entity e = null;
                try { e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, buffer[i].Body)); } catch { }
                var top = e?.GetTopLevelParent() ?? e;
                if (top == null) continue;
                var b = Bodies.FirstOrDefault(x => x.Ready && x.Ally && x.Grids != null && x.Grids.Contains(top));
                double d = (buffer[i].Position - look.From).LengthSquared();
                if (b != null && d < best) { best = d; found = b; }
            }
            if (found != null) PressPark(found.Npc);
        }
    }

    /// <summary>
    /// Server, each body tick (an ally's: yours to order):
    /// - its park switch (P looking at it, its cockpit's parking brake key) asks it to stay, or to move again: the Mech
    ///   Command Pad's Stay and Follow do the same (SetStay). Asked to stay in the air, it comes down first (with no goal a
    ///   flying body lands by itself), then parks; lying down, it can't;
    /// - boarding: a player within BoardReach of its seat: it holds still for them, whatever its orders;
    /// parked or boarding, it holds still: its own AI rests (its behaviour tree paused, its walking stopped), so it stands
    /// where it is and doesn't follow or turn round, and a pilot can't walk it (they still aim and fire); then its AI takes
    /// over again.
    /// </summary>
    static void UpdatePark(Session server, Body b, double now)
    {
        if (b.Ally && b.Seat != null && b.SeatPart >= 0 && !b.Detached[b.SeatPart] && Live(b.Grids[b.SeatPart])) SeatGridNpcs[b.Grids[b.SeatPart]] = b.Npc;
        bool pressed = ParkPresses.TryRemove(b.Npc, out int presses);
        bool feetAsked = ParkFeetAsked.TryRemove(b.Npc, out _);
        if (pressed && presses % 2 == 1 && b.Ally)
        {
            string name = Hud.Name(b.Design.Name);
            if (b.Legless && !b.StayWanted) Notices.Enqueue($"'{name}' is down: it can't stand to park");
            // (staying already (the pad's Stay, P on foot) and its pilot's P: its foot locks, it isn't unparked)
            else if (feetAsked && b.StayWanted && !b.FeetPark) { b.FeetPark = true; Notices.Enqueue($"'{name}' parked: its foot locks"); }
            else
            {
                b.StayWanted = !b.StayWanted;
                b.FeetPark = b.StayWanted && feetAsked;
                Humanoids.NoteStay(b.Npc, b.StayWanted);
                Notices.Enqueue(b.StayWanted ? (b.Flying ? $"'{name}' lands to park" : $"'{name}' parked: it stays here")
                                             : $"'{name}' unparked: it moves again");
            }
        }
        if (!b.StayWanted) b.FeetPark = false;
        if (b.Ally)
        {
            // (holding on to a ship that moves counts as parked: it holds still and rides, GridNpcGears.cs ShipHoldTick)
            bool stay = b.StayWanted || b.ShipHold;
            if (stay && !b.Parked && !b.Flying && !b.Legless) b.Parked = true;
            else if (!stay && b.Parked) b.Parked = false;
            // (with a margin: once waiting it lets go only when no one has been within BoardReach + 4 m for 2 s; the first
            // version let go as soon as the seat moved a little, then flew off again)
            bool near = false;
            if (!b.Piloted && Live(b.Seat?.Entity) && b.SeatPart >= 0 && !b.Detached[b.SeatPart])
            {
                var seat = b.Seat.Entity.Data.GetWorldTransform().Position;
                float reach = b.Boarding ? BoardReach + 4f : BoardReach;
                foreach (var p in PlayerSpots(server))
                    if ((p - seat).LengthSquared() < reach * reach) { near = true; break; }
                if (near) b.BoardSeenAt = now;
                else if (b.Boarding && now - b.BoardSeenAt < 2.0) near = true;
            }
            if (near != b.Boarding)
            {
                b.Boarding = near;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' {(near ? "waits for a player at its seat" : "is free to move again (no one at its seat)")}");
            }
        }
        else b.Boarding = false;
        bool held = b.Held;
        if (held) ParkedNpcs[b.Npc] = 0;
        else ParkedNpcs.TryRemove(b.Npc, out _);
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
        if (held != b.WasParked)
        {
            b.WasParked = held;
            if (held)
            {
                try { tree?.Stop(); } catch { }
                try { mv?.Stop(); } catch { }
                try { b.Npc.Data.Set(new ControlData()); } catch { }
                b.FlyGoal = null;   // (in the air: parked, it comes down; waiting for a player, it hovers where it is)
                ModLog.Write($"grid npcs: a '{b.Design.Name}' holds still ({(b.Parked ? (b.ShipHold && !b.StayWanted ? "the ship under it moves: it holds on by a foot" : "parked") : b.Anchored ? "its hand's landing gear holds on" : b.Boarding ? "a player at its seat" : b.RigHold ? "the rig editor holds it" : b.Static ? "a tower: nothing to move on" : $"no working Mecha Brain ({b.BrainWhy ?? "?"}): only a pilot moves it")}: its own AI rests{(b.Mindless ? ", it picks no targets" : ", it still aims and fires")})");
            }
            else
            {
                if (!b.Piloted) try { if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI (unparked)", e); }
                b.TargetFrame = -1000;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' moves again (its own AI takes over)");
            }
        }
        if (held && !b.Piloted && _frame % 30 == 0)
        {
            try { mv?.Stop(); } catch { }
            try { if (tree != null && !(TreePaused?.GetValue(tree) is true)) tree.Stop(); } catch { }
        }
    }

    // ================================================================= its thrusters switched (X)
    static readonly ConcurrentQueue<Entity> ThrusterSwitches = new();   // (client -> server) X pressed in this body's cockpit
    static volatile Entity _localPilotKey; static double _localPilotT = -100;   // the body whose cockpit the local player is in (client)
    static bool _thrusterKeyWasDown;

    /// <summary>Client frame: the cockpit's reticle job names the body the local player drives (BodyReticle).</summary>
    static void NoteLocalPilot(Entity key) { _localPilotKey = key; _localPilotT = PilotClock.Elapsed.TotalSeconds; }

    /// <summary>Client frame: X pressed while driving a body (the game's window in front) switches its thrusters off or on,
    /// as the engineer's own X switches their jetpack.</summary>
    static void ReadThrusterKey()
    {
        bool down = KeyDown(0x58);
        bool pressed = down && !_thrusterKeyWasDown;
        _thrusterKeyWasDown = down;
        var key = _localPilotKey;
        // (not with a terminal up: X is the editor's Play there, and a "x" typed in a name)
        if (!pressed || RigUi.TerminalOpen || key == null || !World.PlayerSeated || PilotClock.Elapsed.TotalSeconds - _localPilotT > 0.5) return;
        ThrusterSwitches.Enqueue(key);
    }

    /// <summary>Server: X from its pilot: any thruster on, all off (it can't fly; in the air it falls); else all on.</summary>
    static void ApplyThrusterSwitches()
    {
        while (ThrusterSwitches.TryDequeue(out var key))
        {
            var b = Bodies.FirstOrDefault(x => x.Npc == key && x.Piloted && x.Ready && !x.Released);
            if (b == null) continue;
            FindThrusters(b);
            var switches = b.Thrusters.Select(t => Find<PowerableBlockComponent>(t.Block)).Where(p => p != null).ToList();
            string name = Hud.Name(b.Design.Name);
            if (switches.Count == 0) { Notices.Enqueue($"'{name}' has no thrusters to switch"); continue; }
            bool on = !switches.Any(p => p.Enabled);
            foreach (var p in switches) try { p.Enabled = on; } catch { }
            Notices.Enqueue(on ? $"'{name}': thrusters on" : $"'{name}': thrusters off (X turns them on)");
            ModLog.Write($"grid npcs: its pilot switched a '{b.Design.Name}''s {switches.Count} thruster(s) {(on ? "on" : "off")}");
        }
    }

    // ================================================================= flight
    /// <summary>Its thrusters, found again (each part that's still on it).</summary>
    static void FindThrusters(Body b)
    {
        b.Thrusters.Clear();
        for (int i = 0; i < b.Grids.Length; i++)
        {
            if (b.Detached[i] || !Live(b.Grids[i])) continue;
            foreach (var blk in BlocksOf(b.Grids[i]))
            {
                var comp = Find<ThrusterComponent>(blk);
                if (comp == null || !blk.Data.TryGet<ThrustData>(out var td)) continue;
                b.Thrusters.Add(new BodyThruster { Part = i, Block = blk, Comp = comp, Dir = td.Direction, Class = td.ThrustClass });
            }
        }
        float mass = 0;
        foreach (var g in b.Grids)
            if (Live(g) && g.Data.TryGet<RigidBodyMassProperties>(out var mp) && mp.InvMass > 1e-9f) mass += 1f / mp.InvMass;
        if (mass < 1f) mass = Math.Max(500f, b.Grids.Where(Live).Sum(g => BlocksOf(g).Count) * 150f);   // (no mass to read: a guess by its blocks)
        b.Mass = mass;
        if (!b.ThrustersLogged && b.Thrusters.Count > 0)
        {
            b.ThrustersLogged = true;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' has {b.Thrusters.Count} thruster(s) ({string.Join(", ", b.Thrusters.GroupBy(t => Role(b.Parts[t.Part])).Select(g => $"{g.Count()} on its {g.Key}"))}), {b.Mass:0} kg: it can fly");
        }
    }

    /// <summary>
    /// What it turns about in the air and what turns it: its torso's centre of mass (in its own frame: the NPC's, feet at
    /// the origin), the whole body's inertia about that point, and the torque of the gyroscopes on its torso grid only
    /// (as the game sums them: none while they're off or unpowered). Gyroscopes on its limbs are left to the game.
    /// Without mass data, its torso's middle.
    /// </summary>
    static void MeasureBody(Body b, WorldTransform frame)
    {
        float torque = 0, limbTorque = 0;
        var limbGyros = b.GyroLogged ? null : new List<string>();
        Vector3D? pivot = null;
        var parts = new List<(Vector3D C, float M, float I)>();
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            try
            {
                if (g.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Shared.Movement.MaxTorqueData>(out var mt) && mt.MaxTorque > 0)
                {
                    if (i == 0) torque += mt.MaxTorque;
                    else { limbTorque += mt.MaxTorque; limbGyros?.Add($"{Role(b.Parts[i])}{(i == b.SeatPart ? " (its cockpit's)" : "")} {mt.MaxTorque:0}"); }
                }
            }
            catch { }
            if (!g.Data.TryGet<RigidBodyMassProperties>(out var mp) || mp.InvMass <= 1e-9f) continue;
            var gw = g.Data.GetWorldTransform();
            var c = gw.Position + (Vector3D)Vector3.Transform(mp.CenterOfMass, gw.Orientation);
            if (i == 0) pivot = c;
            var inv = mp.InvInertiaTensor;
            float own = (inv.X > 1e-12f ? 1f / inv.X : 0) + (inv.Y > 1e-12f ? 1f / inv.Y : 0) + (inv.Z > 1e-12f ? 1f / inv.Z : 0);
            parts.Add((c, 1f / mp.InvMass, own / 3f));
        }
        b.GyroTorque = torque;
        var inverse = Quaternion.Inverse(frame.Orientation);
        if (pivot.HasValue)
        {
            var at = pivot.Value;
            b.ComLocal = Vector3.Transform((Vector3)(at - frame.Position), inverse);
            double inertia = 0;
            foreach (var (c, mi, own) in parts) inertia += mi * (c - at).LengthSquared() + own;
            b.Inertia = (float)Math.Max(1, inertia);
        }
        else
        {
            b.ComLocal = Vector3.Transform(b.TorsoLocal, b.RestM[0]);
            float r = MathF.Max(0.5f, b.Design.Height * 0.3f);
            b.Inertia = MathF.Max(1f, b.Mass * r * r);
        }
        if (!b.GyroLogged && (b.GyroTorque > 0 || limbTorque > 0))
        {
            b.GyroLogged = true;
            ModLog.Write(b.GyroTorque > 0
                ? $"grid npcs: a '{b.Design.Name}' has gyroscopes on its torso ({b.GyroTorque:0} N m; it turns up to {GyroRate(b) * 180 / MathF.PI:0} deg/s^2 about its torso's centre of mass, " +
                  $"{b.ComLocal.Y:0.0} m up): its pilot turns it in the air as a ship{(limbTorque > 0 ? $" (its limbs' gyroscopes, {limbTorque:0} N m: {string.Join(", ", limbGyros)}, are left to the game)" : "")}"
                : $"grid npcs: a '{b.Design.Name}' has gyroscopes only on its limbs ({limbTorque:0} N m: {string.Join(", ", limbGyros)}, left to the game): none on its torso, so its pilot can't turn it in the air");
        }
    }

    /// <summary>How fast its gyroscopes can speed up its turn (rad/s^2): their torque over its inertia.</summary>
    static float GyroRate(Body b) => Math.Clamp(b.GyroTorque / MathF.Max(1f, b.Inertia), 0f, 500f);   // (their own)

    /// <summary>How hard a thruster can push here: its max (0 off, unpowered, out of fuel) times its class's efficiency in this air.</summary>
    /// <summary>The most its thrusters push it along a world direction (N): each axis of its frame up to what pushes that way.</summary>
    static float PushAlong(float[] cap, Quaternion inv, Vector3 dir)
    {
        if (dir.LengthSquared() < 1e-6f) return 0f;
        var d = Vector3.Transform(Vector3.Normalize(dir), inv);
        float most = float.MaxValue;
        void Axis(float c, float pos, float neg) { if (MathF.Abs(c) > 1e-3f) most = MathF.Min(most, (c > 0 ? pos : neg) / MathF.Abs(c)); }
        Axis(d.X, cap[0], cap[1]); Axis(d.Y, cap[2], cap[3]); Axis(d.Z, cap[4], cap[5]);
        return most == float.MaxValue ? 0f : most;
    }

    static float ThrustNow(BodyThruster t, float airDensity)
    {
        if (!Live(t.Block) || !t.Block.Data.TryGet<ThrustData>(out var td) || td.MaxThrustPower <= 0f) return 0f;
        // switched off (or not working): nothing, as the game counts it. Its ThrustData keeps its full thrust while it is
        // off unless it was firing as it was switched
        try { if (t.Block.Data.Has<Keen.Game2.Simulation.WorldObjects.CubeBlocks.DisabledTag>()) return 0f; } catch { }
        float eff = 1f;
        try
        {
            var classes = Singleton<DefinitionManager>.Instance.GetConfiguration<ThrustClassesConfiguration>().ThrustClasses;
            if (classes.TryGetValue(td.ThrustClass, out var cls)) eff = GridMovementCollectorComponent.GetThrustEfficiency(in cls, airDensity, 0f);
        }
        catch { }
        return td.MaxThrustPower * eff;
    }

    /// <summary>
    /// The air where a body is, as the game sees it. The game updates a thing's air (AirData) only while it is simulated:
    /// a walking body's grids are moved by the mod, so theirs stayed as it was (none): its ion thrusters pushed in a
    /// planet's air and its atmospheric ones not at all. Its NPC (a character the game simulates, standing in it) has the
    /// air there; on the physics its grids have their own.
    /// </summary>
    static bool AirHere(Body b, out AirData air)
    {
        air = default;
        try { if (Live(b.Npc) && b.Npc.Data.TryGet<AirData>(out air)) return true; } catch { }
        try { if (Live(b.Main) && b.Main.Data.Has<IsSimulated>() && b.Main.Data.TryGet<AirData>(out air)) return true; } catch { }
        return false;
    }

    /// <summary>The air's density where a body is (AirHere; else as on a planet's surface when gravity is strong).</summary>
    static float AirDensity(Body b, float gravity)
    {
        if (AirHere(b, out var air)) return air.Density;
        return gravity > 3f ? 1f : 0f;
    }

    /// <summary>
    /// Server, every second: the body's grids get the air where it is (AirHere), as the game gives a simulated grid its
    /// own, so the game's thrusters work there as they would on a ship (ion in space, atmospheric in air): their power,
    /// what the control panel shows. On the physics the game keeps their air itself.
    /// </summary>
    static void ShareAir(Body b)
    {
        if (b.Grids == null || !AirHere(b, out var air)) return;
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            try
            {
                if (g.Data.Has<IsSimulated>()) continue;
                if (!g.Data.TryGet<AirData>(out var had) || had.Density != air.Density || !had.Resource.Equals(air.Resource)) g.Data.Set(air);
            }
            catch { }
        }
        if (!b.AirLogged)
        {
            b.AirLogged = true;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' body's grids get the air where it stands (density {air.Density:0.00}), as the game gives a ship's: its thrusters push as a ship's would here");
        }
    }

    /// <summary>Can this body NPC fly here (its thrusters lift more than its weight)? (server)</summary>
    internal static bool CanFly(Entity npc)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc);
        return b != null && b.Thrusters.Count > 0 && b.LiftRatio > LiftOff && !b.Legless && !b.Held;
    }

    /// <summary>
    /// Server (an ally led to its place behind the player, every half second): flies there instead of walking when it can and
    /// it's far up or far away, hovering when the player is in the air and landing when they're on the ground. True: it
    /// flies (don't walk it).
    /// </summary>
    internal static bool FlyToPlace(Entity npc, Vector3D place, bool leaderOnGround, double off, double rise)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc);
        if (b == null || b.Piloted || b.Held || b.Legless || !FlightOn) return false;
        bool can = b.Thrusters.Count > 0 && b.LiftRatio > LiftOff;
        double now = ServerClock.Elapsed.TotalSeconds;
        // (no headway toward its place for a while on foot: it flies there, round what's in its way: GridNpcAvoid.cs)
        bool stuck = !b.Flying && AvoidOn && FollowStuck(b, (float)off, now) && can;   // (its headway kept track of either way)
        if (stuck && now - b.WalkStuckLoggedAt > 20) { b.WalkStuckLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' gets no nearer its place behind the player on foot ({off:0} m off): it flies there"); }
        if (!b.Flying && !(can && (rise > 6 || off > 60 || stuck))) { b.FlyGoal = null; return false; }
        b.FlyGoal = place;
        b.FlyGoalLand = leaderOnGround && off < 10;
        b.FlyGoalT = ServerClock.Elapsed.TotalSeconds;
        return true;
    }

    /// <summary>Is a character standing on something (a ray 2.5 m down from its middle meets more than characters)? (server)</summary>
    internal static bool OnGround(Session server, Entity character)
    {
        try
        {
            var physics = server.TryGet<IPhysics>();
            if (physics == null || character?.Scene == null) return true;
            var wt = character.Data.GetWorldTransform();
            var up = Vector3.Transform(Vector3.Up, wt.Orientation);
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = wt.Position + (Vector3D)(up * 0.6f), Direction = -up * 3f };
            physics.CastRay(hits, in args, default(CollisionPreset));
            for (int i = 0; i < buffer.Count; i++)
            {
                Entity e = null;
                try { e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, buffer[i].Body)); } catch { }
                var top = e?.GetTopLevelParent() ?? e;
                if (top != null && (top == character || top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null)) continue;
                return true;
            }
            return false;
        }
        catch { return true; }
    }

    /// <summary>
    /// A hostile body flies up to a target out of its legs' reach (well above it), or one it gets no nearer on foot (out
    /// of its guns' reach or sight: WalkStuck), and comes down when it is back.
    /// </summary>
    static void HostileFlight(Body b, WorldTransform at, Vector3D? target, double now)
    {
        if (b.Ally || b.Piloted || b.CustomDriving || !FlightOn || b.Thrusters.Count == 0) return;
        if (!target.HasValue) { if (b.Flying) { b.FlyGoalLand = true; b.FlyGoalT = now; } return; }
        var up = b.Flying ? b.FlyUp : Vector3.Transform(Vector3.Up, at.Orientation);
        var to = (Vector3)(target.Value - at.Position);
        float rise = Vector3.Dot(to, up);
        var flat = to - up * rise;
        float reach = MathF.Max(15f, GunReach(b) * 0.6f);
        bool stuck = !b.Flying && AvoidOn && WalkStuck(b, at, target.Value, now) && b.LiftRatio > LiftOff;   // (its headway kept track of either way)
        if (stuck && now - b.WalkStuckLoggedAt > 20) { b.WalkStuckLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' gets no nearer its target on foot ({to.Length():0} m off, {(b.TargetSeen ? "out of its guns' reach" : "out of sight")}): it flies there"); }
        if (!b.Flying && !((rise > 8 || stuck) && b.LiftRatio > LiftOff)) return;
        // a spot within its guns' reach, level with the target and a little over it
        var back = flat.LengthSquared() > 1f ? -Vector3.Normalize(flat) : Vector3.Zero;
        b.FlyGoal = target.Value + (Vector3D)(back * MathF.Min(reach, flat.Length()) + up * 3f);
        b.FlyGoalLand = rise < 3;
        b.FlyGoalT = now;
    }

    /// <summary>
    /// Server, each body tick, before its NPC's place is read: takes off (the pilot holding Space, or its AI flying to a
    /// goal: its thrusters lifting more than its weight), flies (its thrusters push it as far as each can: the pilot's keys,
    /// or toward its AI's goal; with nothing asked it hovers, as a ship with dampeners), carries its NPC with it, sets its
    /// thrusters' flames, and lands (coming down onto the ground gently, or with no lift left).
    /// </summary>
    static void UpdateFlight(Session server, Body b, double now)
    {
        float dt = (float)(b.FlyT > 0 ? Math.Clamp(now - b.FlyT, 1.0 / 240, 0.1) : 1.0 / 60);
        b.FlyT = now;
        var npcWT = b.Npc.Data.GetWorldTransform();
        if (now - b.ThrustersAt > 1.0)
        {
            b.ThrustersAt = now; FindThrusters(b);
            try { ShareAir(b); } catch (Exception e) { if (!_airErrLogged) { _airErrLogged = true; ModLog.Error("grid npc: its grids' air", e); } }
            try { MeasureBody(b, b.Flying ? new WorldTransform(b.FlyPos, b.FlyRot) : npcWT); } catch (Exception e) { if (!_measureErrLogged) { _measureErrLogged = true; ModLog.Error("grid npc: measuring its body", e); } }
        }
        if (!FlightOn || b.Legless) { if (b.Flying) Land(server, b, b.FlyPos, now, "it can't fly"); return; }
        if (b.Flying)
        {
            HideJetpack(b);
            if (b.OnPhysics) { FollowPhysics(b); MotorsOff(b); }
        }
        var where = b.Flying ? b.FlyPos : npcWT.Position;
        var g = FeltGravity(server, b, where);
        if (!b.Flying && !b.Riding) KeepUpright(b, npcWT, g, now);   // (riding: its NPC is carried in its torso's frame)
        if (!b.Flying && !b.Riding) try { LandDiag(b, npcWT, g, now); } catch (Exception e) { if (!_landDiagErr) { _landDiagErr = true; ModLog.Error("grid npc: after landing", e); } }
        float gl = g.Length();
        // a pilot turns it with its gyroscopes (toward their aim, as a ship); else it stays upright
        bool gyro = b.Flying && GyroSteerOn && b.Piloted && b.GyroTorque > 0f && b.PilotAim.HasValue;
        b.GyroSteer = gyro;
        var up = gl > 0.05f ? -g / gl : (b.Flying ? (gyro ? Vector3.Transform(Vector3.Up, b.FlyRot) : b.FlyUp) : Vector3.Transform(Vector3.Up, npcWT.Orientation));
        b.FlyUp = up; b.FlyG = g;
        // its frame: upright (against gravity), facing as its NPC does; in the air its thrusters push as its body is turned
        var fwd = Vector3.Transform(Vector3.Forward, npcWT.Orientation);
        fwd -= up * Vector3.Dot(fwd, up);
        if (fwd.LengthSquared() < 1e-6f) fwd = Vector3.Cross(up, Vector3.Transform(Vector3.Right, npcWT.Orientation));
        fwd = Vector3.Normalize(fwd);
        if (b.FlyHeading == Vector3.Zero) b.FlyHeading = fwd;
        var frame = b.Flying ? b.FlyRot : Quaternion.CreateFromForwardUp(fwd, up);
        var inv = Quaternion.Inverse(frame);
        // what its thrusters can push each way (+X, -X, +Y, -Y, +Z, -Z of its frame)
        float air = AirDensity(b, gl);
        var cap = new float[6];
        foreach (var t in b.Thrusters)
        {
            t.Max = 0;
            if (t.Part >= b.Grids.Length || b.Detached[t.Part] || !Live(b.Grids[t.Part])) continue;
            t.Max = ThrustNow(t, air);
            if (t.Max <= 0) continue;
            var push = Vector3.Transform(Base6Directions.GetVector(t.Dir), b.Grids[t.Part].Data.GetWorldTransform().Orientation);
            t.Local = Vector3.Normalize(Vector3.Transform(push, inv));
            cap[0] += t.Max * MathF.Max(0, t.Local.X); cap[1] += t.Max * MathF.Max(0, -t.Local.X);
            cap[2] += t.Max * MathF.Max(0, t.Local.Y); cap[3] += t.Max * MathF.Max(0, -t.Local.Y);
            cap[4] += t.Max * MathF.Max(0, t.Local.Z); cap[5] += t.Max * MathF.Max(0, -t.Local.Z);
        }
        float weight = b.Mass * gl;
        b.LiftRatio = weight > 1f ? cap[2] / weight : cap[2] > 0 ? 99f : 0f;
        // how hard it can brake what it is doing now (its thrusters against its velocity; on the physics no more than its
        // grids may change speed): how far ahead its AI must look to stop in time (GridNpcAvoid.cs)
        b.BrakeAccel = b.FlyVel.LengthSquared() > 0.01f ? PushAlong(cap, inv, -b.FlyVel) / MathF.Max(1f, b.Mass) : MathF.Max(cap.Max(), 0f) / MathF.Max(1f, b.Mass);
        if (b.OnPhysics && FlyPush > 0f) b.BrakeAccel = MathF.Min(b.BrakeAccel, FlyPush * 0.9f);

        // what it is asked: the pilot's keys (fresh), else its own AI's goal (fresh)
        Vector3 want = Vector3.Zero;
        bool askUp = false, askLand = false, asked = false;
        if (b.Piloted && now - b.PilotMoveT < 0.5)
        {
            asked = true;
            float climb = Vector3.Dot(b.PilotMove, up);
            var flat = b.PilotMove - up * climb;
            // Shift held: its thrusters' overrides at full, past its cruise (as a ship's do)
            bool boost = b.Flying && LocalSprint && PilotClock.Elapsed.TotalSeconds - LocalFireT < 0.5 && b.PilotMove.LengthSquared() > 0.01f;
            if (boost && !b.BoostLogged)
            {
                b.BoostLogged = true;
                float a = PushAlong(cap, inv, b.PilotMove) / MathF.Max(1f, b.Mass), aMax = b.OnPhysics && FlyPush > 0f ? MathF.Min(a, FlyPush * 0.9f) : a;
                ModLog.Write($"grid npcs: the pilot boosts a flying '{b.Design.Name}' with Shift (its thrusters at full, past {FlySpeed:0} m/s, up to {FlyBoost:0}): " +
                             $"its thrusters push its {b.Mass:0} kg {a:0} m/s^2 that way ({a / 9.81f:0.0} g{(aMax < a ? $", held to {aMax:0}" : "")}): 0 to {FlyBoost:0} m/s in about {FlyBoost / MathF.Max(0.1f, aMax):0.0} s with no gravity");
            }
            if (flat.LengthSquared() > 0.01f) want = Vector3.Normalize(flat) * (boost ? FlyBoost : FlySpeed) * MathF.Min(1f, flat.Length());
            float vz = Math.Clamp(climb, -1f, 1f) * (boost ? FlyBoost : ClimbSpeed);
            // in gravity it stays up only while Space is held: let go, it comes down gently and lands
            if (gl > 0.05f && climb < 0.3f) vz = MathF.Min(vz, -PilotSink);
            want += up * vz;
            askUp = climb > 0.3f;
        }
        else if (b.Piloted && b.Flying && gl > 0.05f) { asked = true; want = -up * PilotSink; }   // (no keys from its pilot: down)
        else if (!b.Piloted && b.Flying && b.Boarding) { asked = true; want = Vector3.Zero; }      // (a player boarding it: it hovers where it is)
        else if (!b.Piloted && b.FlyGoal.HasValue && now - b.FlyGoalT < 2.0 && (b.Act.Flight || b.CustomFly))   // (its program lets it fly itself, or a custom state acting as fly has it hover; else, up, it comes down: below)
        {
            asked = true;
            var to = (Vector3)(b.FlyGoal.Value - where);
            float rise = Vector3.Dot(to, up);
            var flat = to - up * rise;
            float fd = flat.Length();
            if (b.FlyGoalLand && fd < 6f) { askLand = true; want = flat * 0.5f - up * MathF.Min(ClimbSpeed * 0.6f, 2f + MathF.Max(0, -rise)); }
            else
            {
                float hover = rise + 2.5f;   // (a little over its goal)
                want = (fd > 0.1f ? flat / fd * MathF.Min(FlySpeed, fd * 0.6f) : Vector3.Zero) + up * Math.Clamp(hover * 0.8f, -ClimbSpeed, ClimbSpeed);
                askUp = hover > 2f;
                // round what's in its way to it (GridNpcAvoid.cs)
                try { want = AvoidInFlight(server, b, where, up, want, b.FlyGoal.Value, now); }
                catch (Exception e) { if (!_avoidErrLogged) { _avoidErrLogged = true; ModLog.Error("grid npc: flying round what's in its way", e); } }
            }
        }
        else if (!b.Piloted && b.Flying && !b.Parked) { asked = true; askLand = true; want = -up * MathF.Min(4f, ClimbSpeed); }   // (nowhere to go: down again)

        if (!b.Flying)
        {
            if (!(askUp && asked)) return;
            if (b.Riding || b.RideStopWanted) return;   // (still letting go of the ship it rode: GridNpcTies.cs)
            if (b.Parked)
            {
                if (now - b.ParkToldAt > 5) { b.ParkToldAt = now; Notices.Enqueue($"'{Hud.Name(b.Design.Name)}' is parked: unpark it to fly"); }
                return;
            }
            if (b.LiftRatio <= LiftOff)
            {
                if (b.Piloted && now - b.NoLiftToldAt > 5)
                {
                    b.NoLiftToldAt = now;
                    Notices.Enqueue(b.Thrusters.Count == 0 ? $"'{Hud.Name(b.Design.Name)}' has no thrusters to fly with"
                                                           : $"'{Hud.Name(b.Design.Name)}': its thrusters lift {b.LiftRatio:P0} of its weight here, not enough to fly");
                }
                return;
            }
            TakeOff(server, b, npcWT, fwd, up, now);
            frame = b.FlyRot;
            inv = Quaternion.Inverse(frame);
        }

        // its relative dampeners: what it is asked is on the ship it took off from (it keeps up with it, hovers by it, comes
        // down onto it or away from it as the keys say), not on the world (GridNpcDeck.cs FlyRefVel)
        var refVel = FlyRefVel(b, where, now);
        bool boosting = want.LengthSquared() > FlySpeed * FlySpeed * 1.21f;
        want += refVel;

        // ---- in the air: the pull it wants (a firm, damped one toward the velocity it is asked for: about half a second),
        // as much of it as its thrusters each way can push, gravity holding it down
        var aWant = (want - b.FlyVel) * 1.8f;
        if (boosting) aWant *= 4f;   // (boosting: all its thrusters have that way)
        var force = Vector3.Transform(b.Mass * (aWant - g), inv);
        var used = new Vector3(Math.Clamp(force.X, -cap[1], cap[0]), Math.Clamp(force.Y, -cap[3], cap[2]), Math.Clamp(force.Z, -cap[5], cap[4]));
        var acc = Vector3.Transform(used, frame) / MathF.Max(1f, b.Mass) + g;
        // on the physics its grids change speed at most FlyPush (PlaceGrid): its flight speeds up no faster, so its torso
        // keeps up (boosting, its thrusters pushed it up to ~100 g and the torso fell behind: read as a wall, it stopped)
        if (b.OnPhysics && FlyPush > 0f && acc.Length() > FlyPush * 0.9f) acc *= FlyPush * 0.9f / acc.Length();
        b.FlyVel += acc * dt;
        // never faster than the game lets a grid go: past it the game holds its grids back while the body is placed on,
        // and its parts trail behind
        if (b.FlyVel.LengthSquared() > MaxFlySpeed * MaxFlySpeed)
        {
            b.FlyVel *= MaxFlySpeed / b.FlyVel.Length();
            if (!_maxFlyLogged) { _maxFlyLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' is held to {MaxFlySpeed:0} m/s (falling or boosting, never past the game's speed limit; tuning grid_npc_max_speed)"); }
        }
        // (FlyVel: nothing but its thrusters and gravity; a little air took 3 % a second off it before)
        var next = b.FlyPos + (Vector3D)(b.FlyVel * dt);
        // the ground under it: never into it; down onto it gently (asked to land, or nothing asked of a pilot's), it lands
        float below = GroundBelow(server, b, next, up);
        float vUp = Vector3.Dot(b.FlyVel, up);
        if (below >= 0 && below < 0.15f)
        {
            bool gentle = vUp < 1.5f && !askUp && (askLand || b.Piloted || b.LiftRatio <= 1f);
            if (gentle && now - b.TookOffAt > 0.8) { Land(server, b, next - (Vector3D)(up * below), now, "it came down onto the ground"); return; }
            next += (Vector3D)(up * (0.15f - below));
            if (vUp < 0) b.FlyVel -= up * vUp;
        }
        // in gravity it goes onto the physics only with its feet clear of the ground, and comes off it again just over the
        // ground on the way down (moved by the mod, it lands): put on the physics with a foot on or in the ground (whose
        // physics lies a little off the drawn ground), it was slammed into it and its joints broke (1g)
        if (gl > 0.05f)
        {
            if (!b.OnPhysics && (below < 0f || below > 1.0f) && now - b.PhysToggleAt > 0.5)
            {
                b.PhysToggleAt = now;
                try { EnterPhysics(server, b); } catch (Exception e) { ModLog.Error("grid npc: its body onto the physics (clear of the ground)", e); }
            }
            else if (b.OnPhysics && below >= 0f && below < 0.6f && vUp < 0.5f && now - b.PhysToggleAt > 0.5)
            {
                b.PhysToggleAt = now;
                try { ExitPhysics(b, kinematic: true); } catch (Exception e) { ModLog.Error("grid npc: its body off the physics (near the ground)", e); }
                if (!b.PhysicsHeld) { b.PhysicsHeld = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' is near the ground: off the physics for the last of the way down (moved by the mod, so it can't be slammed into it)"); }
            }
        }
        // (with no gravity it went onto the physics as it lifted off; kept off it then by a lock still letting go: now)
        else if (!b.OnPhysics) try { EnterPhysics(server, b); } catch (Exception e) { ModLog.Error("grid npc: its body onto the physics (no gravity)", e); }
        b.FlyAcc = acc;
        b.FlyPos = next;
        // it turns as it flies: with gyroscopes, as its pilot aims (pitch and yaw, about its centre of mass; levelled again
        // close over the ground, to land); else upright, toward the pilot's aim, else toward where it goes (or its target)
        bool nearGround = below >= 0 && below < 1.5f && gl > 0.05f;
        Quaternion goal;
        if (gyro && !nearGround) goal = AimTurn(b, up, gl > 0.05f);
        else
        {
            Vector3? face = null;
            if (b.Piloted && b.PilotAim.HasValue) face = (Vector3)((b.PilotReticle ?? b.PilotAim.Value) - b.FlyPos);
            else if (Vector3.Dot(b.FlyVel - up * vUp, b.FlyVel - up * vUp) > 4f) face = b.FlyVel - up * vUp;
            else if (b.Target != null && Live(b.Target)) try { face = (Vector3)(TargetPoint(b) - b.FlyPos); } catch { }
            if (face.HasValue)
            {
                var f = face.Value - up * Vector3.Dot(face.Value, up);
                if (f.LengthSquared() > 1f)
                {
                    float size = Math.Max(1f, b.Design.Height / 1.8f);
                    b.FlyHeading = TurnToward(b.FlyHeading, Vector3.Normalize(f), 1f, MathF.Max(0.6f, 1.6f / MathF.Sqrt(size)) * dt);
                    b.FlyHeading = Vector3.Normalize(b.FlyHeading - up * Vector3.Dot(b.FlyHeading, up));
                }
            }
            goal = Quaternion.CreateFromForwardUp(b.FlyHeading, up);
        }
        TurnBody(b, goal, dt);
        if (gyro)
        {
            var hf = Vector3.Transform(Vector3.Forward, b.FlyRot);
            hf -= up * Vector3.Dot(hf, up);
            if (hf.LengthSquared() > 1e-4f) b.FlyHeading = Vector3.Normalize(hf);
        }
        if (gyro && !b.FlightLoggedGyro) { b.FlightLoggedGyro = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s pilot turns it with its gyroscopes"); }
        b.Pose.JointOnly = true;   // (in flight its limbs swing only about their own joints: on the physics they can't do more)
        CarryNpc(b, new WorldTransform(b.FlyPos, b.FlyRot));
        SetFlames(b, used, cap);
        if (!b.FlightLogged) { b.FlightLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' flies (its thrusters lift {b.LiftRatio:P0} of its {b.Mass:0} kg here)"); }
    }

    static void TakeOff(Session server, Body b, WorldTransform npcWT, Vector3 fwd, Vector3 up, double now)
    {
        b.Flying = true; b.TookOffAt = now;
        b.FlyPos = npcWT.Position + (Vector3D)(up * 0.05f);
        b.FlyVel = up * 0.5f;
        try { if (b.Npc.Data.TryGet<RigidBodyData>(out var rb)) b.FlyVel += rb.LinearVelocity - up * Vector3.Dot(rb.LinearVelocity, up); } catch { }
        b.FlyHeading = fwd;
        b.FlyRot = Quaternion.CreateFromForwardUp(fwd, up); b.FlyTurn = Vector3.Zero;
        try { MeasureBody(b, new WorldTransform(b.FlyPos, b.FlyRot)); } catch { }
        // (in gravity it climbs clear of the ground first, moved by the mod: UpdateFlight puts it on the physics then)
        if (FeltGravity(server, b, b.FlyPos).LengthSquared() < 0.0025f)
            try { EnterPhysics(server, b); } catch (Exception e) { ModLog.Error("grid npc: its body onto the physics (taking off)", e); }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.Stop(); } catch { }
        if (!b.Piloted)
        {
            var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
            try { tree?.Stop(); b.AiStoppedForFlight = tree != null; } catch { }
        }
        try { b.Npc.Data.Set(new ControlData()); } catch { }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' lifts off ({(b.Piloted ? "its pilot" : "its own AI")}; lift {b.LiftRatio:P0} of its weight)");
    }

    static void Land(Session server, Body b, Vector3D at, double now, string why)
    {
        b.Flying = false; b.LandedAt = now;
        b.FlyVel = Vector3.Zero; b.FlyGoal = null; b.FlyTurn = Vector3.Zero; b.GyroSteer = false;
        try { ExitPhysics(b, kinematic: true); } catch (Exception e) { ModLog.Error("grid npc: its body off the physics (landing)", e); }
        // upright to the gravity it lands in (its own up only where there is none)
        var fg = FeltGravity(server, b, at);
        var up = fg.LengthSquared() > 0.0025f ? -Vector3.Normalize(fg) : b.FlyUp;
        var head = b.FlyHeading != Vector3.Zero ? b.FlyHeading : Vector3.Forward;
        head -= up * Vector3.Dot(head, up);
        if (head.LengthSquared() < 1e-4f) head = Vector3.Cross(up, Vector3.Transform(Vector3.Right, b.FlyRot));
        b.FlyUp = up; b.FlyHeading = Vector3.Normalize(head);
        CarryNpc(b, new WorldTransform(at, Quaternion.CreateFromForwardUp(b.FlyHeading, up)));
        // (landing on the ship it flew by: its NPC let go moving as the deck does, never at rest under a moving deck)
        if (b.FlyRef != null && Live(b.FlyRef)) GoWithDeck(b, b.FlyRef);
        b.FlyRef = null;
        SetFlames(b, Vector3.Zero, null);
        if (b.AiStoppedForFlight && !b.Piloted && !b.Held)
        {
            var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
            try { if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI (landed)", e); }
        }
        b.AiStoppedForFlight = false;
        b.TargetFrame = -1000;
        ModLog.Write($"grid npcs: a '{b.Design.Name}' lands ({why})");
    }

    /// <summary>Its flight stopped at once (the body ends, goes down or powers down): its thrusters' flames out first.</summary>
    static void StopFlying(Body b)
    {
        try { SetFlames(b, Vector3.Zero, null); } catch { }
        try { ExitPhysics(b, kinematic: false); } catch { }   // (what becomes of its grids is the caller's: a wreck, a player's grid)
        b.Flying = false; b.GyroSteer = false;
        ParkedNpcs.TryRemove(b.Npc, out _); BrainlessNpcs.TryRemove(b.Npc, out _);
        foreach (var kv in SeatGridNpcs) if (kv.Value == b.Npc) SeatGridNpcs.TryRemove(kv.Key, out _);
    }

    /// <summary>
    /// The gravity a body feels where it is: the game's own on its NPC (GravityEffectData: the fields it is inside, as the
    /// game applies them, the HUD's figure), else the mod's estimate (GravityField). The estimate guesses each generator's
    /// reach, and missed a station's artificial gravity at times: the body flew as in zero-g and landed with its own
    /// tilted up.
    /// </summary>
    static Vector3 FeltGravity(Session server, Body b, Vector3D where)
    {
        try
        {
            if (Live(b.Npc) && b.Npc.Data.TryGet<Keen.VRage.Core.Game.GameSystems.Gravity.GravityEffectData>(out var ge))
            {
                if (!b.FeltLogged) { b.FeltLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' feels the game's own gravity on its NPC ({ge.GravitySum.Length() / 9.81f:0.00} g here)"); }
                return ge.GravitySum;
            }
        }
        catch { }
        return GravityField.At(server, where);
    }

    static bool _landDiagErr;
    /// <summary>
    /// What leans once it has landed: 1.5 s and 6 s after each of its first three landings, its NPC's movement state and
    /// tilt, its torso grid's tilt (off its gravity), its NPC's pelvis and thighs as animated, and the flight's blends.
    /// </summary>
    static void LandDiag(Body b, WorldTransform npcWT, Vector3 g, double now)
    {
        if (b.LandedAt <= 0 || b.LandDiagN >= 3) return;
        if (b.LandDiagFor != b.LandedAt) { b.LandDiagFor = b.LandedAt; b.LandDiagStage = 0; }
        double since = now - b.LandedAt;
        if (b.LandDiagStage >= 2 || since < (b.LandDiagStage == 0 ? 1.5 : 6.0)) return;
        b.LandDiagStage++;
        if (b.LandDiagStage == 2) b.LandDiagN++;
        static float Deg(Vector3 x, Vector3 y) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(x), Vector3.Normalize(y)), -1f, 1f)) * 180f / MathF.PI;
        var up = g.LengthSquared() > 0.0025f ? -Vector3.Normalize(g) : Vector3.Transform(Vector3.Up, npcWT.Orientation);
        string state = "?";
        try { state = b.Npc.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterMovementComponent>()?.CurrentMovementState.ToString() ?? "none"; } catch { }
        float npcTilt = Deg(Vector3.Transform(Vector3.Up, npcWT.Orientation), up);
        string torso = "?";
        if (b.Grids.Length > 0 && Live(b.Grids[0]))
        {
            var r0 = b.RestM[0]; r0.Translation = Vector3.Zero;
            var gw = b.Grids[0].Data.GetWorldTransform();
            var bodyUp = Vector3.Transform(Vector3.TransformNormal(Vector3.Up, Matrix.Invert(r0)), gw.Orientation);
            var bodyFwd = Vector3.Transform(Vector3.TransformNormal(Vector3.Forward, Matrix.Invert(r0)), gw.Orientation);
            float pitchF = MathF.Asin(Math.Clamp(Vector3.Dot(Vector3.Normalize(bodyFwd), up), -1f, 1f)) * 180f / MathF.PI;
            torso = $"{Deg(bodyUp, up):0} deg off its gravity (front {(pitchF >= 0 ? "up" : "down")} {MathF.Abs(pitchF):0})";
        }
        string anim = "no animation";
        if (Anims.TryGetValue(b.Npc, out var af))
        {
            float pelvis = Deg(Vector3.TransformNormal(Vector3.Up, af.D[BRoot]), Vector3.Up);
            anim = $"pelvis turned {pelvis:0} deg, thighs {LegSwing(af, false) * 180f / MathF.PI:0}/{LegSwing(af, true) * 180f / MathF.PI:0} deg forward, hips {af.RootDy:+0.00;-0.00} m, {now - af.T:0.0} s old";
        }
        string lean = "";
        try { lean = LeanDiag(b, up); } catch (Exception e) { lean = $"; lean ({e.GetType().Name})"; }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' {since:0.0} s after landing: its NPC {state}, {npcTilt:0} deg off its gravity; its torso {torso}; its NPC's {anim}; flight pose {b.Pose.Blend:0.00}, joints {b.JointBlend:0.00}, turned {b.Yaw * 180f / MathF.PI:0} deg{lean}");
    }

    /// <summary>
    /// Where it leans, as drawn (its torso and NPC were 0 deg off its gravity): the whole body (its feet's middle to its
    /// torso), each leg (hip to its lowest block) and arm (shoulder to its lowest block), each as degrees to its own left
    /// (+) or right and forward (+) or back off its gravity; its head's roll; the camera's roll (the view a seated pilot
    /// sees it in).
    /// </summary>
    static string LeanDiag(Body b, Vector3 up)
    {
        if (b.Grids.Length == 0 || !Live(b.Grids[0])) return "";
        var r0 = b.RestM[0]; r0.Translation = Vector3.Zero;
        var g0 = b.Grids[0].Data.GetWorldTransform();
        var right = Vector3.Transform(Vector3.TransformNormal(Vector3.Right, Matrix.Invert(r0)), g0.Orientation);
        right -= up * Vector3.Dot(right, up); right = Vector3.Normalize(right);
        var fwd = Vector3.Cross(up, right);   // (-Z forward, +X right, Y up)
        Vector3D W(int i, Vector3 local) { var gw = b.Grids[i].Data.GetWorldTransform(); return gw.Position + (Vector3D)Vector3.Transform(local, gw.Orientation); }
        Vector3D PivotW(int i) => W(i, Vector3.Transform(Vec(b.Parts[i].Pivot), Matrix.Invert(b.RestM[i])));
        Vector3D? Lowest(int top)
        {
            Vector3D? best = null; double bh = double.MaxValue;
            for (int k = top; k < b.Parts.Length; k++)
            {
                bool below = false;
                for (int j = k; j >= 0; j = b.Parts[j].Parent) if (j == top) { below = true; break; }
                if (!below || b.Detached[k] || !Live(b.Grids[k])) continue;
                foreach (var pt in Points(b.Parts[k])) { var w = W(k, pt); double h = Vector3D.Dot(w, (Vector3D)up); if (h < bh) { bh = h; best = w; } }
            }
            return best;
        }
        string Ang(Vector3 v, bool hanging)
        {
            if (v.LengthSquared() < 1e-6f) return "?";
            v = Vector3.Normalize(v); if (hanging) v = -v;   // (a limb: as it hangs from its top)
            float side = MathF.Atan2(-Vector3.Dot(v, right), Vector3.Dot(v, up)) * 180f / MathF.PI;
            float ahead = MathF.Atan2(Vector3.Dot(v, fwd), Vector3.Dot(v, up)) * 180f / MathF.PI;
            return $"{Sd(side)} left/{Sd(ahead)} fwd";
        }
        // (whole degrees, signed; a small negative printed "-+0")
        static string Sd(float v) => (MathF.Round(v) + 0f).ToString("+0;-0");
        var parts = new List<string>();
        Vector3D feet = Vector3D.Zero; int nf = 0;
        for (int i = 1; i < b.Parts.Length; i++)
        {
            var p = b.Parts[i];
            if ((p.Limb != "leg" && p.Limb != "arm") || p.Depth != 1 || p.Pivot == null || b.Detached[i] || !Live(b.Grids[i])) continue;
            var top = PivotW(i); var low = Lowest(i);
            if (!low.HasValue) continue;
            parts.Add($"{p.Side} {p.Limb} {Ang((Vector3)(low.Value - top), true)}");
            if (p.Limb == "leg") { feet += low.Value; nf++; }
        }
        string whole = "";
        if (nf > 0)
        {
            var pts = Points(b.Parts[0]).Select(v => W(0, v)).ToList();
            if (pts.Count > 0)
            {
                var c = pts.Aggregate(Vector3D.Zero, (s, v) => s + v) / pts.Count;
                whole = $"body {Ang((Vector3)(c - feet / nf), false)} (feet to torso); ";
            }
        }
        string head = "";
        int hi = Array.FindIndex(b.Parts, p => p.Limb == "head" && p.Depth == 1);
        if (hi > 0 && !b.Detached[hi] && Live(b.Grids[hi]))
        {
            var rh = b.RestM[hi]; rh.Translation = Vector3.Zero;
            var hr = Vector3.Transform(Vector3.TransformNormal(Vector3.Right, Matrix.Invert(rh)), b.Grids[hi].Data.GetWorldTransform().Orientation);
            head = $"; head roll {Sd(MathF.Asin(Math.Clamp(Vector3.Dot(Vector3.Normalize(hr), up), -1f, 1f)) * 180f / MathF.PI)} (+ its right side up)";
        }
        string cam = "";
        if (World.PlayerSeated)
        {
            var cf = World.CameraForward; cf -= up * Vector3.Dot(cf, up);
            float camYaw = cf.LengthSquared() > 1e-6f ? MathF.Atan2(-Vector3.Dot(cf, right), Vector3.Dot(cf, fwd)) * 180f / MathF.PI : 0f;
            cam = $"; camera roll {Sd(MathF.Asin(Math.Clamp(Vector3.Dot(World.CameraRight, up), -1f, 1f)) * 180f / MathF.PI)}, " +
                  $"looking {Sd(camYaw)} deg left of the torso's front (first person {World.FirstPerson})";
        }
        return $"; lean: {whole}{string.Join(", ", parts)}{head}{cam}";
    }

    /// <summary>On its feet in gravity its NPC stands upright to it: more than 3 deg off (landed tilted), set upright again,
    /// facing as it did (checked twice a second).</summary>
    static void KeepUpright(Body b, WorldTransform npcWT, Vector3 g, double now)
    {
        if (now - b.UprightAt < 0.5 || b.Legless || g.LengthSquared() < 0.0025f) return;
        b.UprightAt = now;
        var up = -Vector3.Normalize(g);
        var own = Vector3.Transform(Vector3.Up, npcWT.Orientation);
        float cos = Vector3.Dot(own, up);
        if (cos > MathF.Cos(3f * MathF.PI / 180f)) return;
        var fwd = Vector3.Transform(Vector3.Forward, npcWT.Orientation);
        fwd -= up * Vector3.Dot(fwd, up);
        if (fwd.LengthSquared() < 1e-4f) fwd = Vector3.Cross(up, Vector3.Transform(Vector3.Right, npcWT.Orientation));
        try { b.Npc.Data.Teleport(new WorldTransform(npcWT.Position, Quaternion.CreateFromForwardUp(Vector3.Normalize(fwd), up))); }
        catch { return; }
        if (!b.UprightLogged) { b.UprightLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' stood {MathF.Acos(Math.Clamp(cos, -1f, 1f)) * 180f / MathF.PI:0} deg off its gravity: set upright"); }
    }

    /// <summary>Its NPC put where it flies (at rest: the mod moves it, not its own physics) and given no steering. Riding
    /// on a ship, going as the ship goes there (vel).</summary>
    static void CarryNpc(Body b, WorldTransform wt, Vector3 vel = default)
    {
        try
        {
            b.Npc.Data.Teleport(in wt);
            if (b.Npc.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = float.IsFinite(vel.LengthSquared()) ? vel : Vector3.Zero; b.Npc.Data.Set(rb); }
            b.Npc.Data.Set(new ControlData());
        }
        catch (Exception e) { if (!_carryErrLogged) { _carryErrLogged = true; ModLog.Error("grid npc: carrying its NPC in flight", e); } }
    }
    static bool _carryErrLogged, _measureErrLogged, _placeErrLogged, _airErrLogged;

    /// <summary>Where its pilot's aim turns it (gyroscopes): its front toward the aim from its centre of mass, its top where
    /// the reticle has it (Q/E roll it, as a ship's); with no reticle, in gravity its top kept toward the sky (it pitches
    /// and yaws, never rolls over), else the short way round (as a ship).</summary>
    static Quaternion AimTurn(Body b, Vector3 up, bool level)
    {
        var com = b.FlyPos + (Vector3D)Vector3.Transform(b.ComLocal, b.FlyRot);
        var point = b.PilotReticle ?? b.PilotAim.Value;
        // along the pilot's look (from their eye to the reticle's point), not from the body's middle to that point: near a
        // ship the point lies a few metres off, and the two lines differ by the body's height; turned toward it the camera
        // moved, the point with it, and the body chased it back and forth
        var to = b.PilotEye.HasValue && (point - b.PilotEye.Value).LengthSquared() > 1.0 ? (Vector3)(point - b.PilotEye.Value) : (Vector3)(point - com);
        if (to.LengthSquared() < 1f) return b.FlyRot;
        var f = Vector3.Normalize(to);
        if (b.PilotUp is Vector3 pu)
        {
            var u = pu - f * Vector3.Dot(pu, f);
            if (u.LengthSquared() > 0.01f) return Quaternion.CreateFromForwardUp(f, Vector3.Normalize(u));
        }
        if (level)
        {
            if (MathF.Abs(Vector3.Dot(f, up)) > 0.97f) return b.FlyRot;   // (straight up or down: as it is)
            var right = Vector3.Normalize(Vector3.Cross(f, up));
            return Quaternion.CreateFromForwardUp(f, Vector3.Cross(right, f));
        }
        var cur = Vector3.Transform(Vector3.Forward, b.FlyRot);
        var axis = Vector3.Cross(cur, f);
        float s = axis.Length();
        if (s < 1e-5f) return b.FlyRot;
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, Vector3.Dot(cur, f))) * b.FlyRot);
    }

    /// <summary>Its turn moved toward a goal about its centre of mass (its feet go round it): its spin speeds up no faster
    /// than its gyroscopes turn its weight (upright flight: as before) and eases off as it gets there.</summary>
    static void TurnBody(Body b, Quaternion goal, float dt)
    {
        // every turn in the air is its torso's gyroscopes' (their torque over its inertia); none working there: it
        // can't turn
        float acc = GyroRate(b);
        float cap = GyroTurnCap;
        if (acc <= 1e-4f)
        {
            if (!b.NoGyroLogged) { b.NoGyroLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' has no working gyroscopes on its torso: it can't turn in the air"); }
            if (b.Piloted && b.Flying && b.NoGyroToldAt < ServerClock.Elapsed.TotalSeconds - 10) { b.NoGyroToldAt = ServerClock.Elapsed.TotalSeconds; Notices.Enqueue($"'{Hud.Name(b.Design.Name)}' has no gyroscopes on its torso: it can't turn in the air"); }
            acc = 0f;
        }
        var d = goal * Quaternion.Conjugate(b.FlyRot);
        if (d.W < 0) d = new Quaternion(-d.X, -d.Y, -d.Z, -d.W);
        var axis = new Vector3(d.X, d.Y, d.Z);
        float s = axis.Length();
        var want = Vector3.Zero;
        if (s > 1e-6f) want = axis / s * MathF.Min(cap, MathF.Sqrt(2f * acc * 2f * MathF.Atan2(s, d.W)) * 0.85f);
        var change = want - b.FlyTurn;
        float most = acc * dt, cl = change.Length();
        if (cl > most) change *= most / cl;
        b.FlyTurn += change;
        float w = b.FlyTurn.Length();
        if (w * dt < 1e-6f) return;
        var com = b.FlyPos + (Vector3D)Vector3.Transform(b.ComLocal, b.FlyRot);
        b.FlyRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(b.FlyTurn / w, w * dt) * b.FlyRot);
        b.FlyPos = com - (Vector3D)Vector3.Transform(b.ComLocal, b.FlyRot);
    }

    /// <summary>Its NPC's own jetpack stays off while the body flies: the NPC is carried, and its jetpack's flames showed
    /// through the body.</summary>
    static void HideJetpack(Body b)
    {
        try
        {
            var mv = b.Npc.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterMovementComponent>();
            if (mv != null && mv.CurrentMovementState == Keen.Game2.Simulation.WorldObjects.Characters.CharacterMovementState.Jetpack) mv.TurnOffJetpack();
        }
        catch { }
    }

    // ---------- in the air on the game's physics ----------
    /// <summary>
    /// Taking off: its grids are handed to the game's physics (simulated, on their own collision layer: they hit the
    /// ground, ships, stations and characters), all in one collision group of their own (they never hit each other, nor its
    /// NPC). Each step every grid is sent to its place in the pose (the hostile ships' job, ShipMotion.Track: velocities
    /// to get there by the next step), so the physics stops it at whatever it meets. Walking stays as it was: moved by the
    /// mod on the ragdoll layer (stepping, a big body's legs broke on the ground).
    /// </summary>
    static void EnterPhysics(Session server, Body b)
    {
        if (b.OnPhysics || !FlyPhysicsOn) return;
        if (!ScriptMods.Has("GridRobotics.Ships")) { if (!b.PhysicsLogged) { b.PhysicsLogged = true; ModLog.Write("grid npcs: flying bodies stay off the physics: the ships' scripts (GridRobotics.Ships) aren't loaded"); } return; }
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return;
        // never while one of its grids is in a shared motion (a foot's lock or a connector still letting go, a hand's
        // landing gear holding something: GridNpcTies.cs): its feet and connectors let go, and it goes on once none is
        // (a hand that holds on: it flies moved by the mod until it lets go)
        double tNow = ServerClock.Elapsed.TotalSeconds;
        if (!MayChangeMotion(b, tNow))
        {
            LetGoDown(b, tNow);
            if (!b.GroupWaitLogged) { b.GroupWaitLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' stays off the physics in the air for now: one of its grids is in a shared motion (a landing gear locked, a connector connected)"); }
            return;
        }
        if (b.CollisionGroup == 0) b.CollisionGroup = physics.AllocateCollisionSystemGroupId();
        var filter = new GroupCollisionFilterData { SystemGroupId = b.CollisionGroup, SubsystemId = BodySubsystem, SubsystemNotToCollideWith = BodySubsystem };
        int n = 0, kept = 0;
        // its grids start as fast as it flies (Track changes a grid's velocity only so much a step: from rest they lagged
        // behind where they were sent, and that read as something met)
        var com = b.FlyPos + (Vector3D)Vector3.Transform(b.ComLocal, b.FlyRot);
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            ToOwnLayer(g);
            if (g.Data.TryGet<GroupCollisionFilterData>(out var own) && own.SystemGroupId != b.CollisionGroup) kept++;   // (wheels on it: the game's own group kept)
            else g.Data.Set(filter);
            if (g.Data.Has<RigidBodyData>())
            {
                var lin = b.Flying ? b.FlyVel + Vector3.Cross(b.FlyTurn, (Vector3)(g.Data.GetWorldTransform().Position - com)) : Vector3.Zero;
                g.Data.Set(new RigidBodyData(lin, b.Flying ? b.FlyTurn : Vector3.Zero));
            }
            g.Data.Set(default(IsSimulated));
            n++;
        }
        try { if (!b.Npc.Data.TryGet<GroupCollisionFilterData>(out _)) b.Npc.Data.Set(filter); } catch { }
        b.OnPhysics = true; b.SentN = 0;
        try { SafeFromOwnMotion(b); } catch { }   // (in the air: other grids do damage again)
        ModLog.Write($"grid npcs: a '{b.Design.Name}' flies on the game's physics ({n} grid(s), collision group {b.CollisionGroup}{(kept > 0 ? $"; {kept} keep the game's own group" : "")})");
        MotorsOff(b);
    }

    /// <summary>Off the physics again: landed, its grids are the mod's to move again (kinematic, on the ragdoll layer); else
    /// (gone down, powered down, removed) left as the caller has them. Its collision group goes either way.</summary>
    static void ExitPhysics(Body b, bool kinematic)
    {
        if (!b.OnPhysics) return;
        // moved by the mod again: never while one of its grids is in a shared motion (a hand's landing gear locked onto
        // something in the air): they let go, and it leaves the physics from its tick once none is (GridNpcTies.cs);
        // until then its grids are still sent to their places there
        if (kinematic)
        {
            double tNow = ServerClock.Elapsed.TotalSeconds;
            if (!MayChangeMotion(b, tNow)) { b.ExitWanted = true; BodyLetGo(b, tNow); return; }
        }
        b.ExitWanted = false;
        b.OnPhysics = false; b.Pose.JointOnly = false;
        MotorsBack(b);
        for (int i = 0; i < (b.Grids?.Length ?? 0); i++)
        {
            var g = b.Grids[i];
            try { ForgetPlace(g); } catch { }
            if (!Live(g)) continue;
            try
            {
                if (g.Data.TryGet<GroupCollisionFilterData>(out var f) && f.SystemGroupId == b.CollisionGroup) g.Data.TryRemove<GroupCollisionFilterData>();
                if (!kinematic || b.Detached[i]) continue;
                g.Data.TryRemove<IsSimulated>();
                if (g.Data.Has<RigidBodyData>()) g.Data.Set(new RigidBodyData(Vector3.Zero, Vector3.Zero));
            }
            catch (Exception e) { if (!_placeErrLogged) { _placeErrLogged = true; ModLog.Error("grid npc: a grid off the physics", e); } }
        }
        try { if (Live(b.Npc) && b.Npc.Data.TryGet<GroupCollisionFilterData>(out var nf) && nf.SystemGroupId == b.CollisionGroup) b.Npc.Data.TryRemove<GroupCollisionFilterData>(); } catch { }
        if (kinematic) WalkLayer(b);   // (walking again: colliding, in its group; or the ragdoll layer)
    }

    // ---------- walking: colliding ----------
    /// <summary>
    /// Walking (moved by the mod, off the physics), a body collides again. Once it is ready, as it lands and as it stops
    /// riding, its grids leave the ragdoll layer for their own, in the body's collision group (its grids never hit each
    /// other, nor its NPC), as in flight: they push characters and loose things and meet the ground and other grids. Tuning
    /// grid_npc_walk_collision (off: the ragdoll layer as before). Spawning and flying together stay on the ragdoll layer.
    /// Not grids, though: moved by the mod its mass is endless, so a grid it touched was shoved as hard as it took, and a
    /// ship carrying its NPC ran away (pushed out of its feet every step, it took the NPC along, the feet followed: 60 m/s
    /// in 1.5 s). Walking it is on the game's piston subpart layer: it meets characters, loose items, debris and the
    /// ground, never a grid (tuning grid_npc_walk_hits_grids: the grid layer, as before). In the air, on the physics, it
    /// meets grids by its own weight (ShipMotion.Track's push limit).
    /// </summary>
    static bool WalkCollides => Tuning.B("grid_npc_walk_collision", true);
    static bool WalkHitsGrids => Tuning.B("grid_npc_walk_hits_grids", false);
    static readonly Keen.VRage.Library.Utils.StringId WalkGridLayer = Keen.VRage.Library.Utils.StringId.Get("PistonSubpart");
    static bool _walkLayerLogged;

    static void WalkLayer(Body b)
    {
        var server = World.Server;
        if (b.Grids == null || server == null) return;
        if (!WalkCollides)
        {
            if (GhostBodies)
                for (int i = 0; i < b.Grids.Length; i++)
                    if (!(b.Detached != null && b.Detached[i]) && Live(b.Grids[i])) ToGhostLayer(server, b.Grids[i]);
            return;
        }
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return;
        if (b.CollisionGroup == 0) b.CollisionGroup = physics.AllocateCollisionSystemGroupId();
        var filter = new GroupCollisionFilterData { SystemGroupId = b.CollisionGroup, SubsystemId = BodySubsystem, SubsystemNotToCollideWith = BodySubsystem };
        int n = 0, kept = 0;
        // (on a deck, a loose grid: never meeting a grid. Moved by the mod, it would shove the ship it stands on, and
        // anything else it touched, as if it weighed nothing: GridNpcDeck.cs)
        bool hitsGrids = WalkHitsGrids && b.Deck == null;
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if ((b.Detached != null && b.Detached[i]) || !Live(g)) continue;
            if (hitsGrids) ToOwnLayer(g); else ToLayer(server, g, WalkGridLayer);
            if (g.Data.TryGet<GroupCollisionFilterData>(out var own) && own.SystemGroupId != b.CollisionGroup) kept++;   // (wheels on it: the game's own group kept)
            else g.Data.Set(filter);
            n++;
        }
        try { if (Live(b.Npc) && !b.Npc.Data.TryGet<GroupCollisionFilterData>(out _)) b.Npc.Data.Set(filter); } catch { }
        try { SafeFromOwnMotion(b); } catch { }
        if (!_walkLayerLogged)
        {
            _walkLayerLogged = true;
            ModLog.Write(hitsGrids
                ? $"grid npcs: a walking '{b.Design.Name}' collides ({n} grid(s) on their own layer, collision group {b.CollisionGroup}{(kept > 0 ? $"; {kept} keep the game's own group" : "")}): it pushes characters and loose things, meets the ground and grids; its own grids and its NPC pass through each other"
                : $"grid npcs: a walking '{b.Design.Name}' collides ({n} grid(s) on the '{WalkGridLayer}' layer, collision group {b.CollisionGroup}{(kept > 0 ? $"; {kept} keep the game's own group" : "")}): it pushes characters, loose items and debris and meets the ground, never a grid (moved by the mod it would shove any ship it touched as if it weighed nothing); its own grids and its NPC pass through each other");
        }
    }

    /// <summary>The body ends or goes down: its grids leave its collision group (ordinary grids, they hit each other again).</summary>
    static void DropWalkGroup(Body b)
    {
        if (b.CollisionGroup == 0) return;
        foreach (var g in b.Grids ?? Array.Empty<Entity>())
            try { if (Live(g) && g.Data.TryGet<GroupCollisionFilterData>(out var f) && f.SystemGroupId == b.CollisionGroup) g.Data.TryRemove<GroupCollisionFilterData>(); } catch { }
        try { if (Live(b.Npc) && b.Npc.Data.TryGet<GroupCollisionFilterData>(out var nf) && nf.SystemGroupId == b.CollisionGroup) b.Npc.Data.TryRemove<GroupCollisionFilterData>(); } catch { }
    }

    /// <summary>A grid sent to its place in the pose by the next physics step (ShipMotion.Track). One physics step is 1/60 s
    /// whatever the frame took (the game's own gyroscopes count on it).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void PlaceGrid(Body b, int i, WorldTransform w, bool soft = false)
    {
        var g = b.Grids[i];
        var placed = GridRobotics.Ships.ShipMotion.Placed;
        if (!placed.TryGetValue(g, out var p)) placed[g] = p = new GridRobotics.Ships.ShipMotion.Place();
        p.Pos = w.Position; p.Rot = w.Orientation; p.Dt = 1f / 60f;
        p.MaxLinear = MathF.Max(MathF.Max(40f, FlySpeed * 2.5f), FlyBoost * 1.6f); p.MaxAngular = 10f;   // (boosting: up to 300 m/s)
        p.MaxAccel = FlyPush; p.MaxSpinAccel = FlyTwist;
        // (legless, on its torso as it lies: pushed less hard, so a limb held off by the ground doesn't lever its torso about)
        if (soft) { p.MaxAccel = FlyPush > 0f ? MathF.Min(FlyPush, FallenPush) : FallenPush; p.MaxSpinAccel = FlyTwist > 0f ? MathF.Min(FlyTwist, FallenTwist) : FallenTwist; }
        p.At = GridRobotics.Ships.ShipMotion.Now;
        if (i == 0) { b.Sent1 = b.Sent0; b.Sent0 = w.Position; b.SentN++; }
        if (!_pushLogged)
        {
            _pushLogged = true;
            ModLog.Write($"grid npcs: a flying body's grids change speed at most {FlyPush:0} m/s^2 and spin {FlyTwist:0} rad/s^2 ({FlyPush / 60f:0.0} m/s a physics step, under the game's 5 m/s for a dent): what holds one back is pressed by its own weight that hard, no harder");
        }
    }

    /// <summary>
    /// How hard a flying body's grid may be sped up or turned in one physics step: Track set each grid's velocity anew
    /// every step, so one held back by a ship was driven on into it as if it weighed nothing (a leg up to 480 m/s). In free
    /// flight nothing it does needs more (gravity, its pose); against something, its mass times this is the most it pushes.
    /// Counted from what the physics step left it with (ShipMotion.Settled), so the game's own dampeners and gyroscopes on
    /// its grids are still undone in full each step. Tunings grid_npc_fly_push (m/s^2) and grid_npc_fly_twist (rad/s^2); 0:
    /// no limit.
    /// </summary>
    static float FlyPush => Math.Clamp(Tuning.F("grid_npc_fly_push", 180f), 0f, 100000f);
    static float FlyTwist => Math.Clamp(Tuning.F("grid_npc_fly_twist", 120f), 0f, 100000f);
    static bool _pushLogged;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void ForgetPlace(Entity g) { if (g != null) GridRobotics.Ships.ShipMotion.Placed.TryRemove(g, out _); }

    /// <summary>The world closed: no grid is sent anywhere any more.</summary>
    internal static void ForgetPlaces()
    {
        if (!ScriptMods.Has("GridRobotics.Ships")) return;
        try { ClearPlaces(); } catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void ClearPlaces() => GridRobotics.Ships.ShipMotion.Placed.Clear();

    /// <summary>
    /// On the physics: where its torso grid really is against where it was sent (one or two steps ago: the physics moves
    /// it a step later). Stopped or pushed by something (a wall, the ground, a ship), its flight goes on from where it really
    /// is, its speed into what stopped it gone (else it would be sent ever deeper into it).
    /// </summary>
    static void FollowPhysics(Body b)
    {
        if (b.SentN < 3 || b.Detached[0] || !Live(b.Grids[0])) return;
        var at = b.Grids[0].Data.GetWorldTransform().Position;
        var e0 = (Vector3)(at - b.Sent0);
        var e1 = (Vector3)(at - b.Sent1);
        var err = e0.LengthSquared() < e1.LengthSquared() ? e0 : e1;
        float len = err.Length();
        // only a push that lasts (4 steps in a row) or a big one is something met: its own joints tug the torso a few cm
        // each step, and following those made its flight jump and lose its speed (at speed a step's travel is big: 0.35 m
        // at 21 m/s, so a step's lag alone was read as a wall)
        float big = MathF.Max(0.3f, b.FlyVel.Length() * (3f / 60f));
        if (len < 0.08f) { b.MetTicks = 0; return; }
        if (++b.MetTicks < 4 && len < big) return;
        var n = err / len;
        float into = -Vector3.Dot(b.FlyVel, n);
        // its speed that way cut only to what its torso really kept: a torso trailing its place but still moving keeps its
        // speed; one stopped by something stops
        float kept = into > 0 ? MathF.Max(0f, -Vector3.Dot(TorsoVelocity(b), n)) : 0f;
        float cut = MathF.Max(0f, into - kept);
        // trailing its place but still moving (its limbs' joints tugging at it, a step's lag at speed): its place eased
        // back toward it, a quarter of the way each tick, never snapped. Stopped by something (its speed that way lost, or
        // far behind): snapped to where it really is
        bool stopped = cut > 2f || len > MathF.Max(2.5f, big * 2f);
        if (!stopped)
        {
            var ease = err * 0.25f;
            b.FlyPos += (Vector3D)ease; b.Sent0 += (Vector3D)ease; b.Sent1 += (Vector3D)ease;
            if (!b.LagLogged) { b.LagLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}''s torso trailed its place by {len:0.00} m at {into:0} m/s, still moving ({kept:0} m/s): its place eases back to it (a quarter of the way each tick), its speed kept"); }
            return;
        }
        b.FlyPos += (Vector3D)err; b.Sent0 += (Vector3D)err; b.Sent1 += (Vector3D)err;
        if (into <= 0) return;
        b.FlyVel += n * cut;
        if (cut > 2f) Bumped(b, -n, b.FlyT);   // (its own AI: backs off, keeps off that way, picks another: GridNpcAvoid.cs)
        if (cut > 2f && !b.MetLogged) { b.MetLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' met something ({len:0.00} m from where it was sent, {cut:0} m/s lost): it stops against it"); }
    }

    /// <summary>Its torso grid's velocity as the last physics step left it (ShipMotion.Settled), else as it is now.</summary>
    static Vector3 TorsoVelocity(Body b)
    {
        try { var v = SettledVelocity(b.Grids[0]); if (v.HasValue) return v.Value; } catch { }
        try { if (b.Grids[0].Data.TryGet<RigidBodyData>(out var rb)) return rb.LinearVelocity; } catch { }
        return b.FlyVel;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static Vector3? SettledVelocity(Entity g)
    {
        if (!ScriptMods.Has("GridRobotics.Ships")) return null;
        return GridRobotics.Ships.ShipMotion.Placed.TryGetValue(g, out var p) && p.StepAt > 0 && GridRobotics.Ships.ShipMotion.Now - p.StepAt < 100
            ? p.StepLinear : null;
    }

    // ---------- its joints in the air ----------
    static System.Reflection.FieldInfo _constraintRef;
    static bool _motorErrLogged;

    /// <summary>A joint's physics constraint (the game keeps it on both halves), or null (not joined).</summary>
    static Keen.VRage.Physics.Constraints.IPhysicsConstraint ConstraintOf(Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockComponent j)
    {
        if (j == null) return null;
        _constraintRef ??= HarmonyLib.AccessTools.Field(typeof(Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockComponent), "_constraint");
        return _constraintRef?.GetValue(j) as Keen.VRage.Physics.Constraints.IPhysicsConstraint;
    }

    /// <summary>
    /// On the physics its joints' own motors are off (limp, as at Force 0): each grid goes where its pose sends it. A
    /// rotor's motor holds its turning speed at zero and a hinge's holds the angle it had when it was joined, both up to
    /// 1,000,000 N m, far stronger than the pose: in the air they held the head as it was turned at lift-off and the legs
    /// as built, and pulled a gun arm off its shoulder. Only the physics' own constraint is touched, never the block's
    /// settings (nothing saved or sent); each tick, as the game turns a motor back on when a joint rejoins or powers up.
    /// </summary>
    static void MotorsOff(Body b)
    {
        if (b.Joints == null) return;
        int now = 0;
        for (int i = 0; i < b.Joints.Length; i++)
        {
            var j = b.Joints[i];
            if (j == null || b.Detached[i]) continue;
            try
            {
                var c = ConstraintOf(j);
                if (c == null) continue;
                if (c.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h))
                {
                    if (h.MotorEnabled) { h.MotorEnabled = false; b.MotorsOff.Add(j); now++; }
                    // its limits lifted too: a joint stood past its hinge's limits (its standing angle, the puppet's
                    // stance) was thrown back to the nearest one on the physics, a knee bent forward, an arm swung right
                    // round behind; the pose keeps it within reason. (Not while riding: those hold its joints still.)
                    if (!b.LimitsOff.ContainsKey(j) && !b.HeldJoints.ContainsKey(j) && (h.MinAngularLimit > -1e30f || h.MaxAngularLimit < 1e30f))
                    {
                        b.LimitsOff[j] = (h.MinAngularLimit, h.MaxAngularLimit);
                        h.MinAngularLimit = float.MinValue;
                        h.MaxAngularLimit = float.MaxValue;
                    }
                }
                else if (c.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr)) { if (pr.MotorEnabled) { pr.MotorEnabled = false; b.MotorsOff.Add(j); now++; } }
            }
            catch (Exception e) { if (!_motorErrLogged) { _motorErrLogged = true; ModLog.Error("grid npc: its joints' motors off (flying)", e); } }
        }
        if (now > 0 && !b.MotorsLogged) { b.MotorsLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}''s joints go limp on the physics ({b.MotorsOff.Count} motor(s) off): its pose moves its limbs; back on when it lands"); }
        if (b.LimitsOff.Count > 0 && !b.LimitsLogged)
        {
            b.LimitsLogged = true;
            ModLog.Write($"grid npcs: a flying '{b.Design.Name}''s hinges' limits lifted on the physics ({b.LimitsOff.Count}; " +
                         string.Join(", ", b.LimitsOff.Take(6).Select(kv => { try { var hc = ConstraintOf(kv.Key)?.Get<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(); return $"{kv.Value.Min * 180 / MathF.PI:0}..{kv.Value.Max * 180 / MathF.PI:0} at {(hc != null ? hc.CurrentAngle * 180 / MathF.PI : float.NaN):0}"; } catch { return "?"; } })) +
                         " deg): its pose bends them as its walk does; back when it lands");
        }
    }

    /// <summary>Off the physics: the motors it switched off back on as the game has them (a hinge holding where it is now),
    /// unless the joint is off or has no force set.</summary>
    static void MotorsBack(Body b)
    {
        // the hinges' limits back as they were (taking in where each is now, as the game does: never thrown back to one)
        foreach (var (j, lim) in b.LimitsOff)
        {
            try
            {
                var c = j?.Entity != null && Live(j.Entity) ? ConstraintOf(j) : null;
                if (c == null || !c.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) continue;
                float cur = h.CurrentAngle;
                h.MinAngularLimit = float.MinValue;
                h.MaxAngularLimit = MathF.Max(lim.Max, cur);
                h.MinAngularLimit = MathF.Min(lim.Min, cur);
            }
            catch (Exception e) { if (!_motorErrLogged) { _motorErrLogged = true; ModLog.Error("grid npc: its hinges' limits back (landed)", e); } }
        }
        b.LimitsOff.Clear();
        foreach (var j in b.MotorsOff)
        {
            try
            {
                if (j?.Entity == null || !Live(j.Entity)) continue;
                var c = ConstraintOf(j);
                if (c == null) continue;
                var hinge = j as Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent
                            ?? (j.ConnectedEntity != null ? Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent>(j.ConnectedEntity) : null);
                var piston = j as Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.PistonComponent
                             ?? (j.ConnectedEntity != null ? Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.PistonComponent>(j.ConnectedEntity) : null);
                Entity block = (Entity)hinge?.Entity ?? piston?.Entity ?? j.Entity;
                bool on = !block.Data.Has<DisabledTag>() && (hinge != null ? hinge.Force > 1e-5f : piston == null || piston.Force > 1e-5f);
                if (!on) continue;
                if (c.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) { h.MotorTargetAngle = h.CurrentAngle; h.MotorEnabled = true; }
                else if (c.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr)) pr.MotorEnabled = true;
            }
            catch (Exception e) { if (!_motorErrLogged) { _motorErrLogged = true; ModLog.Error("grid npc: its joints' motors back on (landed)", e); } }
        }
        b.MotorsOff.Clear();
    }

    /// <summary>Is part i on a turning joint (a hinge or rotor, joined now), and has it limits (a hinge's)?</summary>
    static bool TurningJoint(Body b, int i, out bool limited)
    {
        limited = false;
        var j = b.Joints != null && i < b.Joints.Length ? b.Joints[i] : null;
        if (j == null) return false;
        try
        {
            var c = ConstraintOf(j);
            if (c == null || !c.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) return false;
            limited = h.MinAngularLimit > -1e30f || h.MaxAngularLimit < 1e30f;
            return true;
        }
        catch { return false; }
    }

    static float Wrap(float a)
    {
        while (a > MathF.PI) a -= 2f * MathF.PI;
        while (a < -MathF.PI) a += 2f * MathF.PI;
        return a;
    }

    /// <summary>The turn about unit axis `a` that a turn r makes (its share about that axis: how far it carries the
    /// directions square to the axis round it, as CreateFromAxisAngle turns them).</summary>
    static float TwistAbout(Matrix r, Vector3 a)
    {
        var pick = MathF.Abs(a.X) < 0.6f ? Vector3.UnitX : MathF.Abs(a.Y) < 0.6f ? Vector3.UnitY : Vector3.UnitZ;
        var u = Vector3.Normalize(Vector3.Cross(a, pick));
        var u2 = Vector3.Cross(a, u);
        var v = Vector3.TransformNormal(u, r); v -= a * Vector3.Dot(v, a);
        var v2 = Vector3.TransformNormal(u2, r); v2 -= a * Vector3.Dot(v2, a);
        float s = Vector3.Dot(a, Vector3.Cross(u, v)) + Vector3.Dot(a, Vector3.Cross(u2, v2));
        float c = Vector3.Dot(u, v) + Vector3.Dot(u2, v2);
        return s * s + c * c > 1e-10f ? MathF.Atan2(s, c) : 0f;
    }

    /// <summary>Each part's move from as built (design space), parents first: a jointed part turned by ang about its own
    /// axis at its own pivot, any other as `own` has it.</summary>
    static Matrix[] JointDeltas(Body b, Matrix[] own, bool[] turns, float[] ang, Vector3[] axis, Vector3[] pivot)
    {
        int n = own.Length;
        var d = new Matrix[n];
        for (int i = 0; i < n; i++)
        {
            var o = turns[i] ? Matrix.CreateTranslation(-pivot[i]) * Matrix.CreateFromAxisAngle(axis[i], ang[i]) * Matrix.CreateTranslation(pivot[i]) : own[i];
            int up = b.Parts[i].Parent;
            d[i] = up < 0 || up >= i ? o : o * d[up];
        }
        return d;
    }

    /// <summary>Two places blended (w 0: a, 1: c): turned part of the way round, moved part of the way.</summary>
    static Matrix BlendPlace(Matrix a, Matrix c, float w)
    {
        var q = Quaternion.Slerp(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(a)), Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(c)), w);
        var m = Matrix.CreateFromQuaternion(Quaternion.Normalize(q));
        m.Translation = a.Translation + (c.Translation - a.Translation) * w;
        return m;
    }

    /// <summary>
    /// In flight its pose is one its own joints can take: on the physics its grids hang on their real joints, and a hinge
    /// or rotor turns only about its own axis, so a pose that turned a part any other way pulled against its joint. Each
    /// part's turn at its joint is kept to its share about the joint's axis; an arm with a gun or tool is aimed on its own
    /// joints instead (each turned in turn, from the shoulder out, bringing its barrel round to its aim), its joints
    /// swinging no faster than 3 rad/s and never into its torso. On the physics always; off it (taking off and landing in
    /// gravity, moved by the mod) eased in and out.
    /// </summary>
    static void PoseOnJoints(Body b, Matrix[] pm, List<GunArm> posed, List<ArmAim> aims, float dt)
    {
        int n = b.Parts.Length;
        if (pm.Length != n || b.RestM == null || b.RestM.Length != n) return;
        b.JointBlend = b.OnPhysics ? 1f : Math.Clamp(b.JointBlend + (b.Flying ? dt / 0.4f : -dt / 0.5f), 0f, 1f);
        if (b.JointBlend <= 0f) { b.FlyJointSet = false; return; }
        var delta = new Matrix[n];
        var own = new Matrix[n];
        for (int i = 0; i < n; i++)
        {
            delta[i] = Matrix.Invert(b.RestM[i]) * pm[i];
            int up = b.Parts[i].Parent;
            own[i] = up < 0 || up >= i ? delta[i] : delta[i] * Matrix.Invert(delta[up]);
        }
        // each part on a turning joint: its axis and pivot (as built), and its share of the pose's turn about that axis
        var axis = new Vector3[n]; var pivot = new Vector3[n]; var turns = new bool[n]; var limited = new bool[n]; var ang = new float[n];
        int turning = 0;
        for (int i = 0; i < n; i++)
        {
            var p = b.Parts[i];
            if (p.Parent < 0 || p.Parent >= i || p.Pivot == null || (p.JointAxis ?? p.Axis) == null || b.Detached[i]) continue;
            var a = Vec(p.JointAxis ?? p.Axis);   // (its hinge's or rotor's own: the walk's swing axis may lie off it)
            if (a.LengthSquared() < 1e-6f || !TurningJoint(b, i, out limited[i])) continue;
            axis[i] = Vector3.Normalize(a); pivot[i] = Vec(p.Pivot); turns[i] = true; turning++;
            ang[i] = Wrap(TwistAbout(Matrix.CreateTranslation(pivot[i]) * own[i] * Matrix.CreateTranslation(-pivot[i]), axis[i]));
        }
        bool fresh = !b.FlyJointSet || b.FlyJoint == null || b.FlyJoint.Length != n;
        var fin = (float[])ang.Clone();
        int aimed = 0;
        if (posed != null && aims != null)
            foreach (var aim in aims)
            {
                var arm = posed.FirstOrDefault(x => x.Shoulder == aim.Part || x.Elbow == aim.Part || x.Wrist == aim.Part);
                if (arm?.Joints == null || aim.Dir.LengthSquared() < 1e-6f || arm.Barrel0.LengthSquared() < 1e-6f) continue;
                int end = arm.Weapons.Count > 0 ? arm.Weapons[0].Part : arm.Tools.Count > 0 ? arm.Tools[0].Part : BladeEnd(b, arm);   // (an Energy Blade's own arm: its blade, GridNpcMelee.cs)
                if (end < 0 || end >= n || b.Detached[end]) continue;
                var js = arm.Joints.Where(k => k >= 0 && k < n && turns[k]).ToArray();
                if (js.Length == 0) continue;
                aimed++;
                var target = Vector3.Normalize(aim.Dir);
                // its joints turned in turn, from the shoulder out, to bring its barrel round to `to`
                float[] Solve(float[] from, Vector3 to)
                {
                    var t = (float[])from.Clone();
                    for (int it = 0; it < 6; it++)
                        foreach (var k in js)
                        {
                            var d = JointDeltas(b, own, turns, t, axis, pivot);
                            var ax = Vector3.Normalize(Vector3.TransformNormal(axis[k], d[b.Parts[k].Parent]));
                            var bar = Vector3.TransformNormal(arm.Barrel0, d[end]);
                            var bp = bar - ax * Vector3.Dot(bar, ax);
                            var tp = to - ax * Vector3.Dot(to, ax);
                            if (bp.LengthSquared() < 1e-4f || tp.LengthSquared() < 1e-4f) continue;
                            t[k] = Wrap(t[k] + MathF.Atan2(Vector3.Dot(ax, Vector3.Cross(bp, tp)), Vector3.Dot(bp, tp)));
                            if (limited[k]) t[k] = Math.Clamp(t[k], -1.5f, 1.5f);
                        }
                    return t;
                }
                bool Clear(float[] t)
                {
                    if (arm.Pts == null || b.TorsoBoxes == null) return true;
                    var dj = JointDeltas(b, own, turns, t, axis, pivot);
                    var test = new Matrix[n];
                    for (int i = 0; i < n; i++) test[i] = b.RestM[i] * dj[i];
                    return !ArmInTorso(b, arm, test, Matrix.Invert(test[0]));
                }
                // where it goes: the first aim that keeps it out of its torso: from last time's turns (easing a little back
                // toward as built; taking off, from as built), from as built, then aimed a little further out to its own
                // side each try; none: as built
                var built = (float[])fin.Clone();
                foreach (var k in js) built[k] = 0f;
                var last = (float[])fin.Clone();
                foreach (var k in js) last[k] = fresh ? 0f : b.FlyJoint[k] * (1f - MathF.Min(1f, dt * 0.1f));
                float side = b.Parts[arm.Shoulder].Pivot != null && b.Parts[arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
                var outward = Vector3.Normalize(new Vector3(side, -0.2f, -0.2f));
                float[] goal = null;
                int tries = 0;
                for (; tries < 7 && goal == null; tries++)
                {
                    var to = tries < 2 ? target : TurnToward(target, outward, 1f, 0.25f * (tries - 1));
                    var cand = Solve(tries == 0 ? last : built, to);
                    if (Clear(cand)) goal = cand;
                }
                if (goal == null) goal = built;
                else if (tries > 2 && !b.ArmClearLogged) { b.ArmClearLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}''s {arm.Name} aims a little out to its side: straight at its aim it would reach into its torso"); }
                // never faster than its joints may swing (taking off: at once; the physics brings its grids round)
                float most = fresh ? 10f : MathF.Max(0.02f, 3f * dt);
                foreach (var k in js)
                {
                    float from = fresh ? goal[k] : b.FlyJoint[k];
                    fin[k] = Wrap(from + Math.Clamp(Wrap(goal[k] - from), -most, most));
                }
            }
        b.FlyJoint = fin; b.FlyJointSet = true;
        var dd = JointDeltas(b, own, turns, fin, axis, pivot);
        float w = b.JointBlend;
        for (int i = 0; i < n; i++)
        {
            var jm = b.RestM[i] * dd[i];
            pm[i] = w >= 1f ? jm : BlendPlace(pm[i], jm, w);
        }
        if (!b.JointPoseLogged) { b.JointPoseLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}' is posed on its own joints ({turning} turning joint(s){(aimed > 0 ? $"; {aimed} arm(s) aimed on theirs" : "")})"); }
    }

    /// <summary>How far under a point (the NPC's feet) the ground is (from a little over its torso, down 40 m; not its own
    /// body nor any character), or -1.</summary>
    static float GroundBelow(Session server, Body b, Vector3D feet, Vector3 up)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return -1;
        float lift = MathF.Max(2f, b.Design.Height * 0.6f);
        var from = feet + (Vector3D)(up * lift);
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = -up * (lift + 40f) };
        physics.CastRay(hits, in args, default(CollisionPreset));
        double best = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            Entity e = null;
            try { e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, buffer[i].Body)); } catch { }
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && (top == b.Npc || BodyGrids.Contains(top) || top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null)) continue;
            double d = (buffer[i].Position - from).Length();
            if (d < best) best = d;
        }
        return best == double.MaxValue ? -1f : (float)(best - lift);
    }

    /// <summary>Each thruster's flames: its share of the push asked each way, as its override (the game shows it, and it
    /// draws power as a thruster does); none, all out.</summary>
    static void SetFlames(Body b, Vector3 used, float[] cap)
    {
        foreach (var t in b.Thrusters)
        {
            float set = 0;
            if (cap != null && t.Max > 0)
            {
                float Share(float u, float pos, float neg, float l) => u > 0 ? (pos > 1 ? u / pos * MathF.Max(0, l) : 0) : (neg > 1 ? -u / neg * MathF.Max(0, -l) : 0);
                set = Share(used.X, cap[0], cap[1], t.Local.X) + Share(used.Y, cap[2], cap[3], t.Local.Y) + Share(used.Z, cap[4], cap[5], t.Local.Z);
                set = Math.Clamp(set, 0f, 1f);
            }
            if (MathF.Abs(set - t.Set) < 0.04f && !(set == 0 && t.Set > 0)) continue;
            t.Set = set;
            try { if (Live(t.Block)) t.Comp.ThrustOverride = set; } catch { }
        }
    }

    /// <summary>
    /// Server, each body tick in flight (and easing out after landing): the springs that move its legs, free arms and lean
    /// (FlightPose). The body's own acceleration (as its torso feels it, its frame) swings them: the legs trail it, the free
    /// arms too, and push a little against their own thrusters (held back by their joints); thrust up bends the knees; the
    /// body leans into where it goes, its torso the pivot.
    /// </summary>
    static void SwayFlight(Body b, float dt)
    {
        var p = b.Pose;
        p.Blend = Math.Clamp(p.Blend + (b.Flying ? dt / 0.6f : -dt / 0.4f), 0f, 1f);
        if (p.Blend <= 0f && !b.Flying)
        {
            Array.Clear(p.HipP); Array.Clear(p.HipPV); Array.Clear(p.HipR); Array.Clear(p.HipRV); Array.Clear(p.PushF);
            p.Knee = p.KneeV = p.ArmP = p.ArmPV = p.LeanP = p.LeanPV = p.LeanR = p.LeanRV = 0; p.AccF = p.VelF = p.TurnF = Vector3.Zero; p.SwayT = 0;
            p.LowTwist = p.LowTwistV = 0; p.TurnLocal = Vector3.Zero;
            return;
        }
        var frame = b.Flying ? b.FlyRot : Quaternion.CreateFromForwardUp(b.FlyHeading != Vector3.Zero ? b.FlyHeading : Vector3.Forward, b.FlyUp);
        var inv = Quaternion.Inverse(frame);   // (its frame: -Z ahead, +X to its right, +Y up)
        // what moves it, smoothed over about a third of a second: its thrust comes and goes in steps (a key pressed, a
        // thruster's share), and springs fed those steps kicked its legs about as if it were walking on nothing
        float ease = MathF.Min(1f, dt / 0.35f);
        p.AccF += ((b.Flying ? b.FlyAcc : Vector3.Zero) - p.AccF) * ease;
        p.VelF += ((b.Flying ? b.FlyVel : Vector3.Zero) - p.VelF) * ease;
        p.TurnF += ((b.Flying ? b.FlyTurn : Vector3.Zero) - p.TurnF) * ease;
        if (b.Flying) p.SwayT += dt;
        var wl = Vector3.Transform(p.TurnF, inv);                                       // its turning (+X: its front coming up)
        var a = Vector3.Transform(p.AccF, inv);                                         // how it speeds up (the limbs lag it)
        var felt = b.Flying ? Vector3.Transform(p.AccF - b.FlyG, inv) : Vector3.Zero;   // what its thrust pushes (the knees bear it)
        var v = Vector3.Transform(p.VelF, inv);
        float fwdA = -a.Z, rightA = a.X, upA = felt.Y;
        float fwdV = -v.Z, rightV = v.X;
        // each leg's own thrusters: what they push it with (the body's frame), against its weight
        var legPush = new Vector3[2];
        if (b.Flying)
            foreach (var t in b.Thrusters)
                if (t.Set > 0 && t.Part < b.Parts.Length && b.Parts[t.Part].Limb == "leg")
                    legPush[b.Parts[t.Part].Side == "right" ? 1 : 0] += t.Local * (t.Max * t.Set);
        float legWeight = MathF.Max(1f, b.Mass * 0.15f * 9.81f);
        for (int s = 0; s < 2; s++) p.PushF[s] += (legPush[s] / legWeight - p.PushF[s]) * ease;
        // a little springy (they swing past and back, as hanging legs do), and the same for both legs: they hang and trail
        // together, as legs do when the feet are off the ground; only how far each goes differs a little (a leg's own
        // thrusters, a small set-off between them, a slow sway out of step)
        static void Spring(ref float x, ref float vx, float target, float w, float zeta, float dt)
        {
            vx += (w * w * (target - x) - 2f * zeta * w * vx) * dt;
            x += vx * dt;
        }
        var both = (p.PushF[0] + p.PushF[1]) * 0.5f;
        p.TurnLocal = wl;
        // its hips and legs trail its turning about up (its torso leads into the turn), on its waist; springy, so they
        // swing a little past as it stops turning
        float trail = b.Flying ? -0.35f * Math.Clamp(wl.Y, -1.5f, 1.5f) + 0.05f * MathF.Sin(p.SwayT * 0.55f + 0.7f) : 0f;
        Spring(ref p.LowTwist, ref p.LowTwistV, Math.Clamp(trail, -0.45f, 0.45f), 2.4f, 0.35f, dt);
        // (its front coming up swings its feet forward: hanging under it, they lag, back)
        float pitch = 0.16f - 0.035f * Math.Clamp(fwdA, -12f, 12f) - 0.01f * Math.Clamp(fwdV, -30f, 30f) - 0.45f * Math.Clamp(wl.X, -2f, 2f);
        for (int s = 0; s < 2; s++)
        {
            float side = s == 1 ? 1f : -1f;
            float swayK = 1f + MathF.Min(0.6f, 0.03f * MathF.Sqrt(fwdV * fwdV + rightV * rightV));
            float sway = swayK * (0.21f * MathF.Sin(p.SwayT * 1.15f + s * 2.1f) + 0.08f * MathF.Sin(p.SwayT * 0.47f + s * 1.3f));
            // (+ out from the body: speeding up to its right, both legs trail to its left, the left one out, the right one
            // in) (its own thrusters push it only a little)
            float own = pitch + sway + (s == 0 ? 0.05f : -0.03f) - 0.08f * Math.Clamp(0.5f * (both.Z + p.PushF[s].Z), -1f, 1f);
            float roll = 0.06f + 0.07f * MathF.Sin(p.SwayT * 0.8f + s * 1.7f) - 0.025f * Math.Clamp(rightA, -12f, 12f) * side + 0.06f * Math.Clamp(p.PushF[s].X, -1f, 1f) * side;
            Spring(ref p.HipP[s], ref p.HipPV[s], Math.Clamp(own, -0.8f, 0.8f), 2.6f, 0.3f, dt);
            Spring(ref p.HipR[s], ref p.HipRV[s], Math.Clamp(roll, -0.3f, 0.4f), 2.4f, 0.3f, dt);
        }
        float g0 = MathF.Max(1f, b.FlyG.Length());
        float kneeLoad = b.FlyG.LengthSquared() > 0.01f ? Math.Clamp(upA / g0 - 1f, -0.5f, 1.5f) : Math.Clamp(a.Y / 9.81f, -0.5f, 1.5f);   // (zero-g: bent as thrust pushes it up)
        Spring(ref p.Knee, ref p.KneeV, Math.Clamp(0.42f + 0.22f * kneeLoad + 0.16f * MathF.Sin(p.SwayT * 1.15f + 0.8f), 0.12f, 0.9f), 3.0f, 0.35f, dt);
        Spring(ref p.ArmP, ref p.ArmPV, Math.Clamp(-0.03f * fwdA - 0.008f * fwdV - 0.2f * Math.Clamp(wl.X, -2f, 2f) + 0.05f * MathF.Sin(p.SwayT * 0.9f + 0.4f), -0.5f, 0.5f), 2.8f, 0.45f, dt);
        float lean = b.GyroSteer ? 0f : FlyLean;   // (turned by its gyroscopes, it doesn't lean as well)
        Spring(ref p.LeanP, ref p.LeanPV, Math.Clamp(lean * (0.55f * fwdV / MathF.Max(1f, FlySpeed)) + 0.06f * fwdA, -lean, lean), 2.6f, 0.8f, dt);
        Spring(ref p.LeanR, ref p.LeanRV, Math.Clamp(lean * (0.5f * rightV / MathF.Max(1f, FlySpeed)) + 0.05f * rightA, -lean, lean), 2.4f, 0.8f, dt);
    }

    /// <summary>The body leaning about its torso (FlightPose's lean, eased by its blend): the NPC's place turned so.</summary>
    static WorldTransform LeanAboutTorso(Body b, WorldTransform at)
    {
        var p = b.Pose;
        float k = p.Blend;
        if (k <= 0f || (MathF.Abs(p.LeanP) < 1e-4f && MathF.Abs(p.LeanR) < 1e-4f)) return at;
        var c = Vector3.Transform(b.TorsoLocal, b.RestM[0]);   // (the torso's middle, the body's frame)
        var lean = Quaternion.CreateFromAxisAngle(Vector3.Right, -p.LeanP * k) * Quaternion.CreateFromAxisAngle(Vector3.Backward, -p.LeanR * k);
        var q = Quaternion.Normalize(at.Orientation * lean);
        var shift = Vector3.Transform(c - Vector3.Transform(c, lean), at.Orientation);
        return new WorldTransform(at.Position + (Vector3D)shift, q);
    }

    /// <summary>
    /// A part's turn in flight (PoseM, for a part with no aim of its own): a leg's top joint swung at its hip (pitch, roll:
    /// FlightPose's springs, eased by the blend), the next joint down bent as a knee (its own axis, the way the walk bends
    /// it), a free arm's shoulder swung; null: the walk's own.
    /// </summary>
    static Matrix? FlightTurn(PartRec part, float sign, FlightPose fly)
    {
        if (fly == null || fly.Blend <= 0f || part.Pivot == null) return null;
        float k = fly.Blend;
        var pv = Vec(part.Pivot);
        int s = part.Side == "right" ? 1 : 0;
        if (part.Limb == "leg" && part.Depth == 1)
        {
            float roll = fly.HipR[s] * k * (s == 1 ? 1f : -1f);   // (out from the body: the right foot to +X, the left to -X)
            // on the physics its hip joint holds it to its own axis: only the share of the swing about that axis (pitch and
            // roll as one turn, laid on the joint), else the physics' joint and the pose pull against each other
            if (fly.JointOnly && (part.JointAxis ?? part.Axis) != null)
            {
                var a = Vec(part.JointAxis ?? part.Axis);
                if (a.LengthSquared() > 1e-6f)
                {
                    a = Vector3.Normalize(a);
                    return Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(a, a.X * fly.HipP[s] * k + a.Z * roll) * Matrix.CreateTranslation(pv);
                }
            }
            return Matrix.CreateTranslation(-pv) * Matrix.CreateRotationZ(roll) * Matrix.CreateRotationX(fly.HipP[s] * k) * Matrix.CreateTranslation(pv);
        }
        if (part.Limb == "leg" && part.Depth == 2 && part.Axis != null)
            return Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(Vec(part.Axis), -fly.Knee * k * sign) * Matrix.CreateTranslation(pv);
        if (part.Limb == "leg" && part.Depth == 3 && part.Axis != null)
            return Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(Vec(part.Axis), 0.35f * fly.Knee * k * sign) * Matrix.CreateTranslation(pv);   // (the foot points a little down)
        if (part.Limb == "leg") return Matrix.Identity;   // (any other leg joint holds still in the air: never the walk's step)
        if (part.Limb == "arm" && part.ArmJoint == 1)
        {
            // in flight it swings only about its own joint (on the physics its joint holds it to that): its hang (a turn
            // its joint can't make) eased out as it takes off, its swing about its own axis (forward, as near as it goes)
            float hangAngle = fly.JointOnly ? part.HangAngle * (1f - k) : part.HangAngle;
            var hang = part.HangAxis != null ? Matrix.CreateFromAxisAngle(Vec(part.HangAxis), hangAngle) : Matrix.Identity;
            var swing = Matrix.CreateRotationX(fly.ArmP * k);
            if (fly.JointOnly && (part.JointAxis ?? part.Axis) != null && Vec(part.JointAxis ?? part.Axis).LengthSquared() > 1e-6f)
            {
                var a = Vector3.Normalize(Vec(part.JointAxis ?? part.Axis));
                swing = Matrix.CreateFromAxisAngle(a, (MathF.Abs(a.X) > 0.3f ? a.X : 0.5f) * fly.ArmP * k);
            }
            return Matrix.CreateTranslation(-pv) * hang * swing * Matrix.CreateTranslation(pv);
        }
        return null;
    }
}

/// <summary>A body's cockpit's parking brake key parks or unparks the body (its landing gears, if any, left as they are).</summary>
[Feature(Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(CubeGridComponent), "ToggleParkingBrakesInternal")]
static class BodyParkingBrakePatch
{
    static bool Prefix(CubeGridComponent __instance)
    {
        try
        {
            var npc = GridNpc.SeatGridNpcOf(__instance.Entity);
            if (npc == null) return true;
            GridNpc.PressPark(npc, feet: true);
            return false;
        }
        catch { return true; }
    }
}
