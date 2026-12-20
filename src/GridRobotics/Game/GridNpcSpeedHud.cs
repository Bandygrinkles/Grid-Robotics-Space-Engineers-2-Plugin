using System;
using System.Reflection;
using HarmonyLib;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The speed its pilot is shown. The game's cockpit HUD shows the speed kept in its cockpit grid's own RigidBodyData. A
/// body's grids aren't moved as a ship's are: on foot they are put in place (no speed is kept in them at all), in the air
/// each is sent to its place by the next physics step (its speed that step is whatever closes the gap, a limb's swing and
/// a torso catching up included). So the body's own speed is shown instead: in the air its flight's, on foot how fast it
/// really moves. Riding a ship the game's own stands (its grids are the physics' then). The server publishes it each tick
/// for the body its pilot drives; the HUD of the player in that cockpit takes it.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body { public Vector3D SpdPos; public double SpdT = -1; public float TrueSpeed; }

    static volatile Entity _spdKey;      // (server -> client) the piloted body's NPC
    static volatile float _spdValue;     // its speed, m/s
    static long _spdAt;                  // when (ms)

    /// <summary>Server, each body tick, its frame known: how fast it really moves; published for its pilot's HUD.</summary>
    static void SpeedTick(Body b, WorldTransform at, double now)
    {
        if (b.SpdT < 0 || now - b.SpdT > 0.5) { b.SpdPos = at.Position; b.SpdT = now; b.TrueSpeed = 0f; }
        else if (now - b.SpdT >= 0.05)
        {
            float v = (float)((at.Position - b.SpdPos).Length() / (now - b.SpdT));
            if (float.IsFinite(v) && v < 2000f) b.TrueSpeed += (v - b.TrueSpeed) * 0.6f;
            b.SpdPos = at.Position; b.SpdT = now;
        }
        if (!b.Piloted || b.Riding) { if (_spdKey == b.Npc) _spdKey = null; return; }
        _spdValue = b.Flying ? b.FlyVel.Length() : b.TrueSpeed;
        _spdKey = b.Npc;
        System.Threading.Volatile.Write(ref _spdAt, Environment.TickCount64);
    }

    /// <summary>Client (the HUD's update): the speed to show for the body the local player drives, if they drive one.</summary>
    internal static bool PilotSpeed(out float speed)
    {
        speed = 0f;
        var key = _localPilotKey;
        if (key == null || PilotClock.Elapsed.TotalSeconds - _localPilotT > 0.5) return false;
        if (_spdKey != key || Environment.TickCount64 - System.Threading.Volatile.Read(ref _spdAt) > 500) return false;
        speed = _spdValue;
        return true;
    }
}

/// <summary>The game's movement HUD, after it has read its target's speed: a body's pilot is shown the body's own.</summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch]
static class BodySpeedHudPatch
{
    static PropertyInfo _speed;
    static bool _failed, _logged;

    static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Keen.Game2.Client.UI.HUD.Movement.MovementHUDScreenViewModel"), "UpdateSpeedometer");

    static void Postfix(object __instance)
    {
        if (_failed || __instance == null) return;
        try
        {
            if (!GridNpc.PilotSpeed(out float v)) return;
            _speed ??= AccessTools.Property(__instance.GetType(), "Speed");
            if (_speed == null) { _failed = true; ModLog.Write("grid npcs: the movement HUD's speed wasn't found (an update?): a body's pilot is shown the game's own number"); return; }
            _speed.SetValue(__instance, v < 0.05f ? 0f : v);
            if (!_logged) { _logged = true; ModLog.Write("grid npcs: a body's pilot is shown the body's own speed on the HUD (in the air its flight's, on foot how fast it really moves)"); }
        }
        catch (Exception e) { _failed = true; ModLog.Error("grid npcs: its pilot's speed on the HUD", e); }
    }
}
