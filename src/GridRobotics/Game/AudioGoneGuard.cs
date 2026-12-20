using System;
using System.Reflection;
using HarmonyLib;
using Keen.VRage.Audio;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A sound attached to something that is gone crashed the game (ten seconds after a mech that was switched off in
/// flight was put back together: its old body's grids had just been removed, and a piece had broken off it):
/// AudioEventInstance3D.UpdateTransform reads its entity's place without checking it is still there
/// (EntityTransformFunctions.GetWorldTransform: NullReferenceException on the main thread, out of the audio manager's
/// tick). Such a sound is let go of its entity instead (it plays out where it last was), and logged.
/// </summary>
[HarmonyPatch(typeof(AudioEventInstance3D), nameof(AudioEventInstance3D.UpdateTransform))]
static class AudioGoneGuard
{
    static readonly FieldInfo EntityField = AccessTools.Field(typeof(AudioEventInstance3D), "_entity");
    static int _logged;

    static Exception Finalizer(Exception __exception, AudioEventInstance3D __instance)
    {
        if (__exception is not NullReferenceException) return __exception;
        try
        {
            if (EntityField != null) EntityField.SetValue(__instance, Activator.CreateInstance(EntityField.FieldType));
            __instance.SetInvalidForUpdate();
        }
        catch { }
        if (_logged++ < 5) ModLog.Write("audio guard: a sound was attached to something already gone: let go of it (the game would crash)");
        return null;
    }
}
