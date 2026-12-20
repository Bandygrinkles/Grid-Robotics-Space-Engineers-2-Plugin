using System;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A landing gear or magnetic plate placed with a lock on something already gone crashed the game (placing a block):
/// MagneticBlockDetectionComponent.OnUpdateLockedEntity reads the locked entity without checking it still exists
/// (Entity.TryGet on a removed entity: NullReferenceException on the main thread). A dead lock target is treated as
/// none, and logged.
/// </summary>
[HarmonyPatch(typeof(MagneticBlockDetectionComponent), "OnUpdateLockedEntity")]
static class MagnetLockGuard
{
    static int _logged;

    static void Prefix(ref Entity newValue)
    {
        if (newValue == null) return;
        try { newValue.TryGet<CubeGridComponent>(); }
        catch (NullReferenceException)
        {
            newValue = null;
            if (_logged++ < 5) ModLog.Write("magnet lock guard: a landing gear/magnetic plate came with a lock on something already gone: unlocked instead (the game would crash)");
        }
        catch { }
    }
}
