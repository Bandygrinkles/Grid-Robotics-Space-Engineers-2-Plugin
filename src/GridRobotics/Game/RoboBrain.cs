using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.FutureTech;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// A server tick that takes long (a quarter of a second or more: tuning perf_tick_log_ms) is logged with how long the
/// mod's own work before the game's update took, the game's own update, and the mod's own after it, and what the mod did
/// in that tick (spawned, removed, what of GK's copy was on the physics). Freezes of 5 to 21 s with a big ship in the
/// rig editor, the mod's client frame work under a millisecond: this says which part of the tick it was. Server thread
/// only.
/// </summary>
internal static class TickWatch
{
    static readonly System.Diagnostics.Stopwatch _clock = new();
    static readonly List<string> _notes = new();
    static double _gameStart, _gameEnd;
    static bool _on;

    internal static void Begin() { _clock.Restart(); _notes.Clear(); _gameStart = _gameEnd = 0; _on = true; }
    internal static void GameStart() { if (_on) _gameStart = _clock.Elapsed.TotalMilliseconds; }
    internal static void GameEnd() { if (_on) _gameEnd = _clock.Elapsed.TotalMilliseconds; }

    /// <summary>What the mod did in this tick, told if the tick turns out long (at most a dozen).</summary>
    internal static void Note(string what) { if (_on && _notes.Count < 12 && what != null) _notes.Add(what); }

    internal static void End()
    {
        if (!_on) return;
        _on = false;
        double total = _clock.Elapsed.TotalMilliseconds;
        if (total < Tuning.F("perf_tick_log_ms", 250f)) return;
        string gk = null;
        try { gk = GridNpc.GkState(); } catch { }
        if (gk != null) _notes.Add(gk);
        ModLog.Write($"perf: a server tick took {total:0} ms (the mod's own work before the game's update {_gameStart:0} ms, the game's own update {Math.Max(0, _gameEnd - _gameStart):0} ms, the mod's own after it {Math.Max(0, total - _gameEnd):0} ms){(_notes.Count > 0 ? "; in it: " + string.Join("; ", _notes) : "")}");
    }
}

/// <summary>
/// RoboBrain, the mod's brain: its game loop, which the plugin (Plugin) runs every frame on the client and every tick on
/// the server, and which drives the rest: the grid NPCs (GridNpc), the orbitals (Orbitals) through the Orbital Relay
/// (OrbitalRelay) and the orbital guns on its grid (OrbitalGuns); with the server's job queue and the
/// notices both sides show (on the game's own HUD: Hud). It throws an orbital's beacon when the engineer uses its beacon
/// item from the hotbar (OrbitalItems). NPCs come from NPC Spawner blocks (NpcSpawner). The mod decides what arrives and
/// when; the game does everything else.
/// </summary>
public static class RoboBrain
{
    // ---------- shared state ----------
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static double _last;
    public static double Now;
    public static readonly ConcurrentQueue<Action<Session>> ServerQueue = new();
    static double _worldSince = -1;

    // ---------- client tick (called while 3D UI drawing is allowed) ----------
    public static void ClientTick()
    {
        Now = Clock.Elapsed.TotalSeconds;
        double gap = Now - _last;
        double dt = Math.Clamp(gap, 0, 0.1);
        _last = Now;
        long tickStart = Stopwatch.GetTimestamp();
        double hooks = ShotTint.TakeHookCost(out int hookCalls);
        lock (FrameCost) FrameCost["effect hooks"] = FrameCost.GetValueOrDefault("effect hooks") + hooks;
        bool hitch = _worldSince >= 0 && gap > HitchGap;
        string probe = StutterProbe.Frame(hitch);
        if (hitch) Hitch(gap, hooks, hookCalls, probe);
        try { Tick(dt); }
        finally { _lastTickMs = (Stopwatch.GetTimestamp() - tickStart) * 1000.0 / Stopwatch.Frequency; }
    }

    // ---------- a long client frame (a stutter): how much of it was the mod's ----------
    const double HitchGap = 0.15;   // s
    static double _lastTickMs, _hitchLoggedAt = -100;
    static int _hitches;

    static void Hitch(double gap, double hooks, int hookCalls, string probe)
    {
        if (_hitches >= 40 || Now - _hitchLoggedAt < 1) return;
        _hitches++;
        _hitchLoggedAt = Now;
        ModLog.Write($"hitch: a client frame of {gap * 1000:0} ms; the mod's own part of it {_lastTickMs + hooks:0.0} ms " +
                     $"(its frame work {_lastTickMs:0.0} ms, its effect hooks {hooks:0.0} ms over {hookCalls} effect(s) spawned)" +
                     (probe != null ? "; " + probe : "") +
                     (_hitches == 40 ? " (no more hitches written this session)" : ""));
    }

    static void Tick(double dt)
    {
        World.UpdateView();

        if (!World.HasCamera) return;
        if (_worldSince < 0) { _worldSince = Now; Orbitals.Start(Environment.TickCount); ModLog.Write("world session running"); }

        Time("hud", Hud.Tick);
        Time("jobs", () => { while (LaterActions.TryDequeue(out var act)) { try { act(); } catch (Exception e) { ModLog.Error("client job", e); } } });
        if (Features.On(Features.OrbitalApi))
        {
            Time("orbitals", () => Orbitals.Tick(dt));
            Time("teleporter", Teleporter.Tick);
            Time("turret warp", () => TurretWarp.ClientTick(Now));
        }
        if (Features.On(Features.GridNpcs)) Time("grid npcs", () => { try { GridNpc.ClientTick(Now); } catch (Exception e) { ModLog.Error("grid npcs", e); } });
        if (Features.On(Features.GravityWaves)) Time("tractor controls", TractorInput.Tick);
        if (Features.On(Features.GravityWaves)) Time("gun dock", GunDock.ClientTick);   // (Ctrl: a held grid connected by a connector)
        if (Features.On(Features.LightMenus)) Time("turret glow", () => TurretGlow.ClientTick(Now));
        if (Features.On(Features.LightMenus)) Time("shot tint", ShotTint.ClientTick);
        if (Features.On(Features.ProjectileCamera)) Time("shot camera", () => ProjectileCam.ClientTick(Now));
        if (Features.On(Features.GuidedRockets)) Time("guided rockets", GuidedRockets.ClientTick);
        if (Features.On(Features.GrenadeWeapons)) Time("grenade set-off", GrenadeWeapons.ClientTick);   // (Ctrl + right click)
        if (Features.On(Features.EnergyBlade)) Time("energy blades", () => EnergyBlade.ClientTick(Now));
        if (Features.On(Features.EnergyBlade)) Time("blade swing", BladeSwing.ClientTick);   // (a cockpit's Swing slot: a left click swings, BladeSwing.cs)
        if (Features.On(Features.EnergyShield)) Time("energy shields", () => EnergyShield.ClientTick(Now));
        if (Features.On(Features.RemoteControl)) Time("grid remote", () => GridRemote.ClientTick(Now));
        if (Features.On(Features.OrbitalApi) || Features.On(Features.GridNpcs) || Features.On(Features.RemoteControl))
            Time("remote screens", () => RemoteScreen.ClientTick(Now));   // (the hand remotes' screens, Alt, their marks)
        Report(false);
    }

    // ---------- what the mod's own frame costs (logged when heavy: a stutter traced to its part) ----------
    static readonly Dictionary<string, double> FrameCost = new(), ServerCost = new();
    static int _frames, _ticks;
    static double _reportAt;

    internal static void Time(string part, Action work, bool server = false)
    {
        long t0 = Stopwatch.GetTimestamp();
        try { work(); }
        catch (Exception e) { ModLog.Error(part, e); }   // (one part failing leaves the others, and the report, running)
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        var costs = server ? ServerCost : FrameCost;
        lock (costs) costs[part] = costs.GetValueOrDefault(part) + ms;
    }

    /// <summary>Every 10 s: the mod's average client frame and server tick, and their parts, logged when either takes
    /// more than 2 ms on average.</summary>
    static void Report(bool server)
    {
        if (server) { _ticks++; return; }
        _frames++;
        if (Now < _reportAt) return;
        bool first = _reportAt == 0;
        _reportAt = Now + 10;
        if (first) { lock (FrameCost) FrameCost.Clear(); lock (ServerCost) ServerCost.Clear(); _frames = _ticks = 0; return; }
        string Line(Dictionary<string, double> costs, int n)
        {
            lock (costs)
            {
                double total = costs.Values.Sum() / Math.Max(1, n);
                string parts = string.Join(", ", costs.OrderByDescending(c => c.Value).Select(c => $"{c.Key} {c.Value / Math.Max(1, n):0.00}"));
                costs.Clear();
                return total > 2 ? $"{total:0.0} ms ({parts})" : null;
            }
        }
        var client = Line(FrameCost, _frames);
        var serverLine = Line(ServerCost, _ticks);
        _frames = _ticks = 0;
        if (client != null) ModLog.Write("perf: the mod's client frame takes " + client);
        if (serverLine != null) ModLog.Write("perf: the mod's server tick takes " + serverLine);
    }

    public static void ServerTick(Session server)
    {
        if (Features.On(Features.OrbitalApi))
        {
            Time("relay", () => OrbitalRelay.ServerTick(server), true);
            OrbitalItems.ServerTick();
            Time("orbital guns", () => OrbitalGuns.ServerTick(server), true);
            Time("teleporter", () => Teleporter.ServerTick(server), true);
            Time("ship warp", () => ShipWarp.ServerTick(server), true);
            Time("relay ore", () => RelayOre.ServerTick(server), true);
        }
        if (Features.On(Features.GravityWaves)) Time("gun dock", () => GunDock.ServerTick(server), true);
        if (Features.On(Features.ProjectileCamera)) ProjectileCam.ServerTick(server);
        if (Features.On(Features.RemoteControl)) Time("grid remote", () => GridRemote.ServerTick(server), true);
        Time("remote rounds", () => RemoteRounds.ServerUpdate(server), true);
        if (Features.On(Features.SignalJammer)) Time("signal jammer", () => SignalJammer.ServerTick(server), true);
        else SignalJammer.ReleaseAll(server);   // (off: what jammers switched off is let go once)
        if (Features.On(Features.EnergyShield)) Time("energy shields", () => EnergyShield.ServerTick(server), true);
        Report(true);
        int n = 0;
        while (n++ < 32 && ServerQueue.TryDequeue(out var job))
        {
            try { job(server); } catch (Exception e) { ModLog.Error("server job", e); }
        }
    }

    public static void OnWorldClosed()
    {
        Orbitals.Clear(); Humanoids.Clear(); GridNpc.Clear(); OrbitalRelay.Clear(); OrbitalGuns.Clear();
        Hud.Clear(); OrbitalItems.Clear(); TractorInput.Clear(); HostileShips.Clear(); TurretGlow.Clear(); ShotTint.Clear();
        Teleporter.Clear(); TurretWarp.Clear(); TeleportSwirl.Clear(); ShipWarp.Clear(); WarpRemote.Clear(); RelayOre.Clear(); GunDock.Clear();
        ProjectileCam.Clear(); GridRemote.Clear(); TeleportPad.Clear(); RemoteScreen.Clear(); SignalJammer.Clear(); GrenadeWeapons.Clear(); GuidedRockets.Clear();
        EnergyBlade.Clear(); BladeSwing.Clear(); EnergyShield.Clear(); GridNpc.CondClear();
        while (LaterActions.TryDequeue(out _)) { }
        _worldSince = -1;
    }

    // ================= throwing a beacon =================
    /// <summary>Can this call be made at all: a salvo needs a turret in its Salvo Group on the Orbital Relay's ship, the
    /// Planet Buster one in any of them (unless no relay is needed: tuning orbital_relay=off).</summary>
    public static bool Available(OrbitalsRow s) => s.Effect switch
    {
        "salvo" or "planet_buster" => !OrbitalRelay.Required || OrbitalRelay.Turrets(s.Group) > 0,
        "teleport" => OrbitalRelay.Required && OrbitalRelay.Teleporters > 0,
        "warp" => OrbitalRelay.Required && OrbitalRelay.TurretPads > 0,
        "ship_warp" => ShipWarp.WhyNot(s.Group) == null,
        _ => true,
    };

    /// <summary>Client: the engineer has used one of this call's beacon items (OrbitalItems): its beacon leaves their hand
    /// towards where they look, with the call's sound.</summary>
    public static void ThrowBeacon(OrbitalsRow s)
    {
        var (from, dir) = ThrowStart();
        Audio.Play(s.SoundCall);
        Throw(s, from, dir);
    }

    /// <summary>Where a beacon leaves and which way it goes: from the engineer's hand (shoulder height, a little ahead of
    /// them), towards what the crosshair is on. In first person the camera is at their eyes, so that is where they look;
    /// in third person the camera is behind and above them, and throwing from it dropped the bulb from the air (a fall
    /// that could break it). Seated (a cockpit), from the camera as before.</summary>
    static (Vector3D From, Vector3 Dir) ThrowStart()
    {
        var fwd = World.CameraForward;
        if (!World.HasPlayer || World.PlayerSeated) return (World.CameraPos + (Vector3D)(fwd * 1.0f), fwd);
        var hand = World.PlayerPos + (Vector3D)(World.CharUp * 1.45f);
        // what the crosshair is on: the camera's ray, from just past the engineer (so not their own body), or far along it
        double past = Math.Max(0.5, Vector3D.Dot(World.PlayerPos - World.CameraPos, (Vector3D)fwd) + 0.8);
        var rayFrom = World.CameraPos + (Vector3D)(fwd * (float)past);
        var target = World.Raycast(rayFrom, fwd * 200f) ?? rayFrom + (Vector3D)(fwd * 200f);
        var dir = (Vector3)(target - hand);
        dir = dir.LengthSquared() > 1e-4f ? Vector3.Normalize(dir) : fwd;
        return (hand + (Vector3D)(dir * 0.8f), dir);
    }

    public static void Throw(OrbitalsRow s, Vector3D from, Vector3 dir)
    {
        // how fast and how high: its beacon's, from the projectiles sheet (speedMps, lob)
        var beacon = Projectiles.BeaconOf(s.Id);
        float speed = beacon != null ? (float)beacon.SpeedMps : 16f, lob = beacon != null ? (float)beacon.Lob : 0.25f;
        var up = World.UpAt(from, World.Up);
        var d = Vector3.Normalize(dir + up * lob);
        // aimed down (from a ship's deck, a ledge, at the ground at your feet): tossed, not hurled, since the fall adds its
        // own speed and the bulb broke on landing (at 16 m/s: 16 level or up, about 5 m/s straight down)
        float down = Math.Max(0f, -Vector3.Dot(d, up));
        var vel = (Vector3D)(d * (speed * (1f - 0.7f * down)));
        Orbitals.Launch(s, from, vel, up);
        ModLog.Write($"beacon thrown: {s.Name} ({vel.Length():0} m/s)");
    }

    // ================= client jobs and notices =================
    static readonly ConcurrentQueue<Action> LaterActions = new();

    /// <summary>Something from the server thread to do on the client's next frame (a sound for what it did).</summary>
    public static void ClientLater(Action action) => LaterActions.Enqueue(action);

    /// <summary>A notice on the game's HUD (Hud), from any thread: shown on the client's next frame.</summary>
    public static void NotifyLater(string text, Hud.Kind kind = Hud.Kind.Info) => Hud.Post(text, kind);

    /// <summary>Client: a notice on the game's HUD now (Hud).</summary>
    public static void Notify(string text, Hud.Kind kind = Hud.Kind.Info) => Hud.Show(text, kind);
}
