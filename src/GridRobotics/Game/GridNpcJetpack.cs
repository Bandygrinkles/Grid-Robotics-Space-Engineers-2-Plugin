using System;
using HarmonyLib;
using Keen.Game2.Client.WorldObjects.Character.Effects;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A grid NPC's puppet (the invisible NPC its body is drawn on) never shows its jetpack's flames: in zero-g the NPC floats
/// on its jetpack whether or not the body flies, and the flames showed under the body. Client only: the game's own flame
/// job is skipped for the body NPCs' characters, and their flames already burning are put out.
/// </summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch(typeof(CharacterMovementEffectsComponent), "ThrustFlames")]
static class PuppetJetpackFlames
{
    static Action<CharacterMovementEffectsComponent> _release;
    static bool _logged;

    static bool Prefix(CharacterMovementEffectsComponent __instance)
    {
        try
        {
            var set = GridNpc.ClientNpcSet;
            var e = __instance.Entity;
            if (set.Count == 0 || e == null || !set.Contains(e)) return true;
            _release ??= AccessTools.MethodDelegate<Action<CharacterMovementEffectsComponent>>(AccessTools.Method(typeof(CharacterMovementEffectsComponent), "ReleaseActiveJetpackEffects"));
            _release(__instance);   // (its flames gone; the list is rebuilt only when it comes into a scene again)
            if (!_logged) { _logged = true; ModLog.Write("grid npcs: a body NPC's jetpack flames aren't drawn"); }
            return false;
        }
        catch { return true; }
    }
}
