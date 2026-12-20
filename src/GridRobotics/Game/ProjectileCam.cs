using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The shot camera. Fire with Ctrl held (any weapon: a hand gun, a turret or fixed gun at a seat) and the next round
/// the player fires (the game's own flying round: the first new one whose shooter is the player's character, or the
/// grid they sit in, within 1.5 s) is followed: the view rides a few metres behind it and turns with the mouse as the
/// player's own view does, so they look round it in flight. It ends when the round hits or runs out (the view stays on
/// the spot for most of a second), after 90 s, or when Ctrl is pressed again. The round is found in the server's flying
/// rounds (ProjectileSystemSessionComponent.SimulateProjectiles, as the artillery arcs read them: a private struct
/// reached through a method made for its type), its place told to the client each tick.
/// </summary>
public static class ProjectileCam
{
    const double ArmWindow = 3.0, HoldAfter = 0.8, Longest = 90;   // (arming 3 s: guns that charge or spin up before the round leaves)

    sealed class Snap { public Vector3D Pos; public Vector3 Vel; public bool Alive = true; public double Since, At, EndedAt = -1; public float Size = 0.2f; }

    static double Clock => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    // client -> server
    static volatile bool _armed, _stop, _missed;
    static double _armedAt = -100;
    static bool _ctrlWas, _fireWas;
    // server -> client
    static volatile Snap _snap;
    static bool _camWas, _toldStart;
    // server (the player's character, its top grid and the grid whose seat they sit in: read once a tick, never in the rounds' job)
    static Session _server;
    static volatile Entity _player, _playerTop, _playerGrid;
    // (the grid of a turret the player controls directly, from its seat or a control panel: its rounds are the player's.
    // And a thrown thing a weapon of theirs fires (the Grenade Launcher's frag grenades), followed as a round is)
    static volatile Entity _controlledGrid;
    static Entity _followEntity;
    static int _serverTicks;
    static readonly Dictionary<object, HashSet<DEntityContext>> Known = new();   // each projectile system's rounds seen last tick
    static DEntityContext? _following; static object _followingSys;
    static Snap _live;
    static volatile int _stepTick;                   // the server tick the followed round was last seen stepped at
    static readonly object Gate = new();             // the rounds' state (_following, _live, _snap): the rounds' job and the server's tick both touch it
    static int _followed;
    static bool _tell;   // (its notices shown: armed with a gun, a seat or a turret)
    static int _armLogged;

    /// <summary>What the player fires from, for the log: the seat, the turret, or the hand's tool and its gun parts.</summary>
    static string HeldName()
    {
        try
        {
            if (World.PlayerSeated) return "seated";
            if (_controlledGrid != null) return "at a turret";
            var tool = World.PlayerEntity?.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.ToolsComponent>()?.CurrentTool;
            if (tool == null || tool.Components.IsDefault) return "nothing in the hand";
            return "in the hand: " + string.Join(", ", tool.Components.Where(c => c != null && c.GetType().Name.Contains("Gun")).Select(c => c.GetType().Name).DefaultIfEmpty("no gun parts"));
        }
        catch (Exception e) { return "unknown (" + e.GetType().Name + ")"; }
    }

    /// <summary>Client frame: Ctrl with the fire button pressed arms the camera for the next round; Ctrl while following ends it.</summary>
    public static void ClientTick(double now)
    {
        bool ctrl = GridNpc.RigKeyDown(0x11), fire = GridNpc.RigKeyDown(0x01);
        var s = _snap;
        // (not the editor's own Ctrl + clicks: a terminal up, posing or picking in the world. Ctrl + clicking a part in the
        // editor armed it and told so on the HUD)
        bool ui = RigUi.TerminalOpen || RigUi.WorldPosing || RigUi.PickOn;
        // (the Guided Rocket Launcher's Ctrl steers its rockets: never the shot camera's) (it arms whatever is in the hand,
        // as before; only its notices wait for a gun, a seat or a turret)
        if (fire && !_fireWas && ctrl && !ui && (s == null || !s.Alive) && !(Features.On(Features.GuidedRockets) && GuidedRockets.Holding()))
        {
            _armedAt = Clock; _armed = true; _toldStart = false;
            _tell = CanShoot();
            if (_tell) RoboBrain.Notify("Shot camera: the next round you fire is followed (Ctrl again ends it)");
            if (_armLogged < 3) { _armLogged++; ModLog.Write($"shot camera: armed ({HeldName()}; its notice {(_tell ? "shown" : "not shown: no gun, seat or turret")})"); }
        }
        if (ctrl && !_ctrlWas && s != null && s.Alive) _stop = true;
        _fireWas = fire; _ctrlWas = ctrl;
        if (s != null && s.Alive && !_toldStart) { _toldStart = true; RoboBrain.Notify("Shot camera: following your round"); }
        if (_missed) { _missed = false; if (_tell) RoboBrain.Notify("Shot camera: no round of yours was seen (a beam, or nothing fired)", Hud.Kind.Warning); }
    }

    /// <summary>Client: the player can fire something to follow: a gun in the hand (not the remotes), a seat (its guns) or
    /// a turret they control. </summary>
    static bool CanShoot()
    {
        try
        {
            if (World.PlayerSeated || _controlledGrid != null) return true;
            if (RemoteScreen.Held != RemoteScreen.Tool.None) return false;
            var tool = World.PlayerEntity?.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.ToolsComponent>()?.CurrentTool;
            if (tool == null || tool.Components.IsDefault) return false;
            // (any of a gun's components: the client's copy of a hand gun has its input and aiming ones, not always the
            // server's GunToolComponent)
            foreach (var c in tool.Components) if (c != null && c.GetType().Name.StartsWith("GunTool", StringComparison.Ordinal)) return true;
            return false;
        }
        catch { return false; }
    }

    public static void ServerTick(Session server)
    {
        _server = server;
        _serverTicks++;
        // (the game steps its rounds only while some fly: the followed one gone with no step after, the camera stayed on
        // the spot it hit, ended here instead, once no step has seen it for 18 ticks. Ticks, not seconds: a pause stops
        // this tick too, so it doesn't end the follow)
        if (_following.HasValue && _serverTicks - _stepTick > 18)
            lock (Gate) { if (_following.HasValue && _serverTicks - _stepTick > 18) End(Clock, "it hit, or ran out (no step since)"); }
        FollowEntityTick();
        try { var pl = _player; _playerAt = pl == null ? null : new At { P = pl.Data.GetWorldTransform().Position }; } catch { _playerAt = null; }
        if (_serverTicks % 10 == 1) ControlledTurret(server);
        if (_serverTicks % 30 != 1) return;
        try
        {
            var p = GridNpc.PlayerCharacter(server);
            _player = p;
            _playerTop = p?.GetTopLevelParent();
            Entity grid = null;
            if (p != null)
                foreach (var seat in server.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable.SeatComponent>())
                {
                    var sc = seat.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable.SeatComponent>();
                    if (sc?.Pilot == p) { grid = seat.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockComponent>()?.Grid?.Entity; break; }
                }
            _playerGrid = grid;
        }
        catch (Exception e) { if (!_whoErrLogged) { _whoErrLogged = true; ModLog.Error("shot camera: who the player is", e); } }
    }
    static bool _whoErrLogged, _turretErrLogged, _thrownLogged;
    sealed class At { public Vector3D P; }
    static volatile At _playerAt;            // (the player's place, each server tick: read in the rounds' job)
    const double NearRound = 250;            // m: a new round starting this near the player, when none is marked theirs

    /// <summary>The grid of a turret the player controls directly (a turret's IsControlling: one at a time in a game of one), or null.</summary>
    static void ControlledTurret(Session server)
    {
        try
        {
            Entity ctl = null;
            foreach (var t in server.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons.AutoTargetingComponent>())
            {
                if (t == null || t.Components.IsDefault) continue;
                foreach (var c in t.Components)
                    if (c is Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons.AutoTargetingComponent at && at.IsControlling) { ctl = t.GetTopLevelParent() ?? t; break; }
                if (ctl != null) break;
            }
            _controlledGrid = ctl;
        }
        catch (Exception e) { if (!_turretErrLogged) { _turretErrLogged = true; ModLog.Error("shot camera: the turret the player controls", e); } }
    }

    /// <summary>Is a weapon block the player's to follow the shot of (on the grid of their seat, or of the turret they control)?</summary>
    internal static bool PlayersWeapon(Entity block)
    {
        var top = block?.GetTopLevelParent() ?? block;
        if (top == null) return false;
        return top == _playerGrid || top == _controlledGrid || (_playerTop != null && _playerTop != _player && top == _playerTop);
    }

    /// <summary>A thing a weapon of the player's has just thrown (a frag grenade): taken as the round followed if the camera is
    /// armed (Ctrl + fire). Server frame.</summary>
    internal static void Thrown(Entity e, Entity weaponBlock)
    {
        if (e == null || !_armed || Clock - _armedAt >= ArmWindow || !PlayersWeapon(weaponBlock)) return;
        lock (Gate)
        {
            if (_following.HasValue || _followEntity != null) return;
            _armed = false;
            _followEntity = e;
            var wt = e.Data.GetWorldTransform();
            double now = Clock;
            _live = new Snap { Pos = wt.Position, Alive = true, Since = now, At = now, Size = 0.15f };
            _snap = _live; _stepTick = _serverTicks;
        }
        if (!_thrownLogged) { _thrownLogged = true; ModLog.Write($"shot camera: a thrown grenade of the player's is followed from {e.Data.GetWorldTransform().Position}"); }
    }

    /// <summary>Each server tick: the thrown thing followed, where it is (gone: it went off).</summary>
    static void FollowEntityTick()
    {
        if (_followEntity == null) return;
        lock (Gate)
        {
            var e = _followEntity;
            if (e == null) return;
            double now = Clock;
            if (_stop) { _stop = false; _followEntity = null; End(now - HoldAfter, "Ctrl"); return; }
            if (e.Scene == null || _live == null || now - _live.Since > Longest) { _followEntity = null; End(now, e.Scene == null ? "it went off" : "its time is up"); return; }
            try
            {
                var wt = e.Data.GetWorldTransform();
                var vel = e.Data.TryGet<Keen.VRage.Physics.Data.RigidBodyData>(out var rb) ? rb.LinearVelocity : Vector3.Zero;
                _snap = new Snap { Pos = wt.Position, Vel = vel, Alive = true, Since = _live.Since, At = now, Size = _live.Size };
            }
            catch { _followEntity = null; End(now, "it is gone"); }
        }
    }

    /// <summary>The renderer's camera each frame: behind the round while it flies, turned as the player's view is.</summary>
    internal static void Camera(ref WorldTransform at, ref bool smooth)
    {
        var s = _snap;
        if (s == null) { if (_camWas) { _camWas = false; smooth = false; } return; }
        double now = Clock;
        if (!s.Alive && now - s.EndedAt > HoldAfter) { _snap = null; if (_camWas) { _camWas = false; smooth = false; } return; }
        if (s.Alive && now - s.At > 1.5) { _snap = null; if (_camWas) { _camWas = false; smooth = false; } return; }   // (no word of it for a while, a pause included: the view is the player's again; the next word of it takes it back)
        if (RigStage.CamOn) { if (_camWas) { _camWas = false; smooth = false; } return; }   // (the rig editor's stage has the view)
        var fwd = Vector3.Transform(Vector3.Forward, at.Orientation);
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        float dist = 3.5f + s.Size * 6f;
        // (between the server's ticks the round is where its speed takes it: the view keeps up instead of hopping a tick at a time)
        var pos = s.Pos;
        if (s.Alive) pos += (Vector3D)(s.Vel * (float)Math.Clamp(now - s.At, 0, 1.0 / 60 + 0.004));
        at = new WorldTransform(pos - (Vector3D)(fwd * dist) + (Vector3D)(up * 0.6f), at.Orientation);
        if (!_camWas) { _camWas = true; smooth = false; }
    }

    public static void Clear()
    {
        lock (Gate) { _armed = false; _stop = false; _missed = false; _snap = null; _live = null; _following = null; _followingSys = null; _camWas = false; _followEntity = null; }
        _controlledGrid = null;
        _server = null; _player = _playerTop = _playerGrid = null;
        lock (Known) Known.Clear();
    }

    // ================= the server's flying rounds =================
    static AccessTools.FieldRef<ProjectileSystemSessionComponent, HashSet<DEntityContext>> _active;
    static Action<ProjectileSystemSessionComponent> _step;
    static bool _off;

    static class Fields<T> where T : struct
    {
        public static readonly AccessTools.StructFieldRef<T, DEntity?> Filter = Try<DEntity?>("FilterEntity");
        public static readonly AccessTools.StructFieldRef<T, Vector3> Velocity = Try<Vector3>("Velocity");
        public static readonly AccessTools.StructFieldRef<T, Vector3> Inherited = Try<Vector3>("InheritedVelocity");
        public static readonly AccessTools.StructFieldRef<T, Keen.VRage.DCS.Internal.ReferenceHandle<SimulatedProjectileDefinition>> Def = Try<Keen.VRage.DCS.Internal.ReferenceHandle<SimulatedProjectileDefinition>>("ProjectileDefinition");
        static AccessTools.StructFieldRef<T, F> Try<F>(string name) { try { return AccessTools.StructFieldRefAccess<T, F>(name); } catch { return null; } }
    }

    static Action<ProjectileSystemSessionComponent> Make()
    {
        _active = AccessTools.FieldRefAccess<ProjectileSystemSessionComponent, HashSet<DEntityContext>>("_activeSimulatedProjectiles");
        var data = AccessTools.Inner(typeof(ProjectileSystemSessionComponent), "SimulatedProjectileData")
                   ?? throw new MissingMemberException("ProjectileSystemSessionComponent", "SimulatedProjectileData");
        var step = typeof(ProjectileCam).GetMethod(nameof(Step), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(data);
        ModLog.Write("shot camera: the flying rounds are watched (Ctrl + fire follows the next one of yours)");
        return step.CreateDelegate<Action<ProjectileSystemSessionComponent>>();
    }

    /// <summary>Before the game moves its rounds each tick: the followed one's place; a new one of the player's taken while armed.</summary>
    internal static void Prefix(ProjectileSystemSessionComponent sys)
    {
        if (_off) return;
        try { (_step ??= Make())(sys); }
        catch (Exception e) { _off = true; ModLog.Error("shot camera: the flying rounds (stopped for this run)", e); }
    }

    /// <summary>Is a round the player's: its shooter (the entity its hits leave out) the player's character (a hand gun),
    /// the grid they sit in, or a block of that grid (a turret or fixed gun: the game marks the weapon block itself)?</summary>
    static bool Mine(DEntity? filter)
    {
        try
        {
            if (!filter.HasValue || filter.Value.Equals(default(DEntity))) return true;   // (no shooter marked: the only new round of the moment is taken)
            var player = _player; var top = _playerTop; var grid = _playerGrid; var server = _server;
            if (player == null || server == null) return false;
            var f = filter.Value;
            if (f.Equals(player.DEntity)) return true;
            if (top != null && top != player && f.Equals(top.DEntity)) return true;
            if (grid != null && f.Equals(grid.DEntity)) return true;
            var e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, f));
            if (e == null) return false;
            var block = e.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockComponent>()?.Grid?.Entity;
            if (block != null && (block == grid || block == top)) return true;
            var eTop = e.GetTopLevelParent();
            var ctl = _controlledGrid;
            if (ctl != null && (f.Equals(ctl.DEntity) || block == ctl || eTop == ctl)) return true;   // (the turret the player controls)
            return eTop != null && (eTop == grid || (top != null && top != player && eTop == top));
        }
        catch { return false; }
    }

    static void Step<T>(ProjectileSystemSessionComponent sys) where T : unmanaged { lock (Gate) StepLocked<T>(sys); }

    static void StepLocked<T>(ProjectileSystemSessionComponent sys) where T : unmanaged
    {
        var active = _active(sys);
        if (active == null) return;
        double now = Clock;
        HashSet<DEntityContext> known;
        lock (Known) if (!Known.TryGetValue(sys, out known)) Known[sys] = known = new HashSet<DEntityContext>();
        if (_stop && _following.HasValue) { _stop = false; End(now - HoldAfter, "Ctrl"); }
        if (_following.HasValue && ReferenceEquals(sys, _followingSys))
        {
            var f = _following.Value;
            if (active.Contains(f) && f.Has<T>() && now - _live.Since < Longest)
            {
                var wt = f.Get<WorldTransform>();
                var vel = Vector3.Zero;
                try { ref T d = ref Unsafe.AsRef(in f.GetReadPtr<T>()); if (Fields<T>.Velocity != null) vel = Fields<T>.Velocity(ref d); if (Fields<T>.Inherited != null) vel += Fields<T>.Inherited(ref d); } catch { }
                _snap = new Snap { Pos = wt.Position, Vel = vel, Alive = true, Since = _live.Since, At = now, Size = _live.Size };
                _stepTick = _serverTicks;
            }
            else End(now, active.Contains(f) ? "its time is up" : "it hit, or ran out");
        }
        else if (!_following.HasValue && _armed && now - _armedAt < ArmWindow)
        {
            // (none marked as the player's: a new round starting near them, the nearest.)
            DEntityContext? near = null; double nearD = NearRound * NearRound;
            var at = _playerAt;
            foreach (var round in active)
            {
                if (known.Contains(round) || !round.Has<T>()) continue;
                DEntity? filter = null; bool guided = false;
                try
                {
                    ref T d = ref Unsafe.AsRef(in round.GetReadPtr<T>());
                    if (Fields<T>.Filter != null) filter = Fields<T>.Filter(ref d);
                    if (Fields<T>.Def != null) { var h = Fields<T>.Def(ref d); guided = !h.IsEmpty && h.Value?.Guid == GuidedRockets.Round; }
                }
                catch { }
                if (guided) continue;   // (a guided rocket: Ctrl steers it, GuidedRockets.cs)
                if (!Mine(filter))
                {
                    if (at != null) { double d2 = (round.Get<WorldTransform>().Position - at.P).LengthSquared(); if (d2 < nearD) { nearD = d2; near = round; } }
                    continue;
                }
                near = null;
                _armed = false;
                _following = round; _followingSys = sys;
                var wt = round.Get<WorldTransform>();
                _live = new Snap { Pos = wt.Position, Alive = true, Since = now, At = now, Size = 0.2f };
                _snap = _live; _stepTick = _serverTicks;
                if (++_followed <= 5) ModLog.Write($"shot camera: a round of the player's is followed from {wt.Position} ({(filter.HasValue ? "its shooter is the player's" : "no shooter marked on it")})");
                break;
            }
            if (!_following.HasValue && near.HasValue)
            {
                var round = near.Value;
                _armed = false;
                _following = round; _followingSys = sys;
                var wt = round.Get<WorldTransform>();
                _live = new Snap { Pos = wt.Position, Alive = true, Since = now, At = now, Size = 0.2f };
                _snap = _live; _stepTick = _serverTicks;
                if (++_followed <= 5) ModLog.Write($"shot camera: a round fired {Math.Sqrt(nearD):0} m from the player is followed (its shooter not one the player sits at)");
            }
        }
        else if (_armed && now - _armedAt >= ArmWindow) { _armed = false; _missed = true; }
        known.Clear();
        foreach (var r in active) known.Add(r);
    }

    static void End(double at, string why)
    {
        _following = null; _followingSys = null;
        var last = _snap ?? _live;
        if (last != null) _snap = new Snap { Pos = last.Pos, Vel = last.Vel, Alive = false, Since = last.Since, EndedAt = at, Size = last.Size };
        _live = null;
        if (_followed <= 5) ModLog.Write($"shot camera: the round followed is over ({why})");
    }
}

/// <summary>The server's rounds each tick: the followed one's place, a new one of the player's taken (ProjectileCam).</summary>
[Feature(Features.ProjectileCamera)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), "SimulateProjectiles")]
static class ProjectileCamRoundsPatch
{
    static void Prefix(ProjectileSystemSessionComponent __instance) => ProjectileCam.Prefix(__instance);
}

/// <summary>The camera the renderer draws from: behind the followed round while it flies.</summary>
[Feature(Features.ProjectileCamera)]
[HarmonyPatch(typeof(RenderSettings), nameof(RenderSettings.SetCameraParameters))]
static class ProjectileCamCameraPatch
{
    static bool _errLogged;

    static void Prefix(ref WorldTransform cameraTransform, ref bool smooth)
    {
        try { ProjectileCam.Camera(ref cameraTransform, ref smooth); }
        catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("shot camera: the camera", e); } }
    }
}
