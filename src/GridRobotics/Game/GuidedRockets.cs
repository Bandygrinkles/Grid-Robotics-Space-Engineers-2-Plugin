using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Guided Rocket Launcher. Its rockets are a round of its own (tools/guidedrocket: the game's rocket, copied). While
/// the player holds Ctrl, each of their guided rockets in flight turns (2.5 rad/s at most) toward their line of sight: the
/// point on it as far out as the rocket is, and 60 m on, so it rides along the crosshair; let go, it flies straight on. It
/// flies until its range runs out, as the game's rocket does. The shot camera (Ctrl + fire) leaves its rockets alone.
/// </summary>
public static class GuidedRockets
{
    // its round (stable_id("guided-rocket:Round")) and its hand tool's item (stable_id("guided-rocket:Item"))
    public static readonly Guid Round = new("5e630b5a-8c49-dba1-0a49-ecdedf10f4a0");
    public static readonly HashSet<Guid> Items = new() { new("52574ca4-d16e-7998-1dad-fe432f7abf5d") };
    const float TurnRate = 2.5f, Lead = 60f;

    // client -> server: Ctrl held and the player's line of sight
    static readonly object Gate = new();
    static bool _ctrl; static Vector3D _eye; static Vector3 _look = Vector3.Forward; static long _at;
    static volatile Entity _player;
    static volatile bool _holding;   // (the server's word: the player's tool now is the launcher)
    static int _ticks;
    static bool _told, _toldSteer;

    /// <summary>Client frame: Ctrl (not in a terminal or the editor's picking) and where the player looks.</summary>
    public static void ClientTick()
    {
        bool ctrl = GridNpc.RigKeyDown(0x11) && !RigUi.TerminalOpen && !RigUi.WorldPosing && !RigUi.PickOn && World.HasCamera;
        lock (Gate) { _ctrl = ctrl; _eye = World.CameraPos; _look = World.CameraForward; _at = Environment.TickCount64; }
    }

    /// <summary>Is the local player holding the Guided Rocket Launcher (client)?</summary>
    public static bool Holding()
    {
        if (_holding) return true;
        try
        {
            var item = World.PlayerEntity?.TryGet<ToolsComponent>()?.CurrentToolItem;
            return item != null && Items.Contains(item.Guid);
        }
        catch { return false; }
    }

    /// <summary>Server frame: who the player is (twice a second), and whether they hold the launcher (ten times a second).</summary>
    public static void ServerUpdate(Session s)
    {
        int t = _ticks++;
        if (t % 30 == 0) { try { _player = GridNpc.PlayerCharacter(s); } catch { _player = null; } }
        if (t % 6 != 0) return;
        try
        {
            var item = _player?.TryGet<ToolsComponent>()?.CurrentToolItem;
            _holding = item != null && Items.Contains(item.Guid);
        }
        catch { _holding = false; }
    }

    public static void Clear() { _player = null; _holding = false; lock (Gate) _ctrl = false; }

    // ---------------------------------------------------------------- its rockets in flight (the server's rounds, each tick)
    static AccessTools.FieldRef<ProjectileSystemSessionComponent, HashSet<DEntityContext>> _active;

    internal static Action<ProjectileSystemSessionComponent> Make()
    {
        _active = AccessTools.FieldRefAccess<ProjectileSystemSessionComponent, HashSet<DEntityContext>>("_activeSimulatedProjectiles");
        var data = AccessTools.Inner(typeof(ProjectileSystemSessionComponent), "SimulatedProjectileData")
                   ?? throw new MissingMemberException("ProjectileSystemSessionComponent", "SimulatedProjectileData");
        var step = typeof(GuidedRockets).GetMethod(nameof(Step), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(data);
        if (!_told) { _told = true; ModLog.Write("guided rockets: the Guided Rocket Launcher's rockets are steered onto the crosshair while Ctrl is held"); }
        return step.CreateDelegate<Action<ProjectileSystemSessionComponent>>();
    }

    static class Fields<T> where T : struct
    {
        public static readonly AccessTools.StructFieldRef<T, Vector3> Velocity = AccessTools.StructFieldRefAccess<T, Vector3>("Velocity");
        public static readonly AccessTools.StructFieldRef<T, Vector3> Inherited = AccessTools.StructFieldRefAccess<T, Vector3>("InheritedVelocity");
        public static readonly AccessTools.StructFieldRef<T, ReferenceHandle<SimulatedProjectileDefinition>> Definition =
            AccessTools.StructFieldRefAccess<T, ReferenceHandle<SimulatedProjectileDefinition>>("ProjectileDefinition");
        public static readonly PropertyInfo Source = typeof(T).GetProperty("SourceEntity");
    }

    static void Step<T>(ProjectileSystemSessionComponent sys) where T : unmanaged
    {
        bool ctrl; Vector3D eye; Vector3 look; long at;
        lock (Gate) { ctrl = _ctrl; eye = _eye; look = _look; at = _at; }
        if (!ctrl || Environment.TickCount64 - at > 500) return;   // (no word from the client for half a second: not held)
        var active = _active(sys);
        if (active == null || active.Count == 0) return;
        var player = _player;
        foreach (var round in active)
        {
            if (!round.Has<T>()) continue;
            // (read first: only its own rounds are written)
            var handle = Fields<T>.Definition(ref Unsafe.AsRef(in round.GetReadPtr<T>()));
            if (handle.IsEmpty || handle.Value?.Guid != Round) continue;
            ref T data = ref round.GetWritePtr<T>();
            // (another character's: not this player's to steer)
            if (player != null && Fields<T>.Source != null)
            {
                try
                {
                    var src = Fields<T>.Source.GetValue(data) as Entity;
                    var top = src?.GetTopLevelParent() ?? src;
                    if (top != null && top != player && top.TryGet<CharacterLifeComponent>() != null) continue;
                }
                catch { }
            }
            var wt = round.Get<WorldTransform>();
            ref Vector3 vel = ref Fields<T>.Velocity(ref data);
            ref Vector3 inh = ref Fields<T>.Inherited(ref data);
            // (the shooter's speed it kept goes into its own: steered as one)
            if (inh != Vector3.Zero) { vel += inh; inh = Vector3.Zero; }
            float speed = vel.Length();
            if (speed < 1f || !float.IsFinite(speed)) continue;
            double along = Math.Max(0.0, Vector3D.Dot(wt.Position - eye, (Vector3D)look));
            var aim = eye + (Vector3D)(look * (float)(along + Lead));
            var to = (Vector3)(aim - wt.Position);
            if (to.LengthSquared() < 1e-4f) continue;
            var want = Vector3.Normalize(to);
            var dir = vel / speed;
            float ang = MathF.Acos(Math.Clamp(Vector3.Dot(dir, want), -1f, 1f));
            if (ang < 1e-4f) continue;
            var axis = Vector3.Cross(dir, want);
            if (axis.LengthSquared() < 1e-10f) continue;
            var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Min(ang, TurnRate / 60f));
            dir = Vector3.Normalize(Vector3.Transform(dir, turn));
            vel = dir * speed;
            round.Set(new WorldTransform(wt.Position, Quaternion.Normalize(turn * wt.Orientation)));
            if (!_toldSteer) { _toldSteer = true; ModLog.Write("guided rockets: a guided rocket is steered (Ctrl held)"); }
        }
    }
}

[Feature(Features.GuidedRockets)]
[HarmonyPatch(typeof(ProjectileSystemSessionComponent), "SimulateProjectiles")]
static class GuidedRocketsPatch
{
    static Action<ProjectileSystemSessionComponent> _step;
    static bool _off;

    static void Prefix(ProjectileSystemSessionComponent __instance)
    {
        if (_off) return;
        try { (_step ??= GuidedRockets.Make())(__instance); }
        catch (Exception e) { _off = true; ModLog.Error("guided rockets: rockets in flight (stopped for this run)", e); }
    }
}
