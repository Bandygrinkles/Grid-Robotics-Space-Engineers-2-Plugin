using System;
using System.Reflection;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.CameraSystems.Modes;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Library;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The on-foot crosshair is never left hidden by a body's cockpit. The game has one switch for the reticle
/// (SharedUIComponent.ShowReticleScreen): a cockpit's gyro reticle turns it on as it comes up and off as it goes
/// (CockpitInputHandlerComponent.DestroyGyroScreen), the character's own reticle screen turns it on as it opens. A body's
/// cockpit has its gyro reticle by the mod's say (BodyReticleVisiblePatch); in a crash (the body breaking up, its cockpit's
/// grid let go, then cleared away) the cockpit's "off" can come after the character's "on", and the crosshair stayed hidden
/// for good: hiding and showing the UI only applies the switch as it is (SharedUIComponent.OnUIVisibilityChange). Now: for
/// 30 s after the player leaves a body's cockpit, a crosshair left hidden while the character's reticle screen is up is
/// shown again; and hiding or showing the UI shows it again whenever the character's reticle screen is up.
/// </summary>
static class ReticleKeeper
{
    static long _inBodyCockpitAt = -1, _watchUntil, _checkAt;
    static bool _restoredLogged, _errLogged;
    static AccessTools.FieldRef<SessionInGameUISessionComponent, IDisposable> _screenRef;
    static AccessTools.FieldRef<SessionInGameUISessionComponent, SharedUIComponent> _sharedRef;
    static MethodInfo _shownGet;

    /// <summary>Client frame, while a body's cockpit moves its reticle (the player sits in it: BodyReticleMovePatch).</summary>
    internal static void InBodyCockpit() => _inBodyCockpitAt = Environment.TickCount64;

    /// <summary>Client frame: 30 s after the player left a body's cockpit, the crosshair is looked at twice a second.</summary>
    internal static void Tick()
    {
        long now = Environment.TickCount64;
        if (_inBodyCockpitAt > 0 && now - _inBodyCockpitAt > 400) { _inBodyCockpitAt = -1; _watchUntil = now + 30000; }
        if (now > _watchUntil || now < _checkAt) return;
        _checkAt = now + 500;
        Restore("after the player left a mech's cockpit", lookAbout: true);
    }

    /// <summary>The crosshair shown again if the character's own reticle screen is up and the switch was left off.</summary>
    internal static void Restore(string why, bool lookAbout)
    {
        try
        {
            var ui = World.Client?.TryGet<SessionInGameUISessionComponent>();
            if (ui == null) return;
            _screenRef ??= AccessTools.FieldRefAccess<SessionInGameUISessionComponent, IDisposable>("_reticleScreen");
            if (_screenRef(ui) == null) return;   // (the character's reticle screen isn't up: in a cockpit, at a turret, in a menu)
            // (third person, looking about: the game hides it itself, as it should; client frame only, where the entity is read)
            if (lookAbout && World.PlayerEntity != null && World.PlayerEntity.Data.Has<FreeLookActiveTag>()) return;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    _sharedRef ??= AccessTools.FieldRefAccess<SessionInGameUISessionComponent, SharedUIComponent>("_sharedUI");
                    _shownGet ??= AccessTools.PropertyGetter(typeof(SharedUIComponent), "ShowReticleScreen");
                    var shared = _sharedRef(ui);
                    if (shared != null && _shownGet != null && (bool)_shownGet.Invoke(shared, null)) return;   // (it shows: nothing to do)
                    ui.SetReticleVisible(true);
                    if (!_restoredLogged) { _restoredLogged = true; ModLog.Write($"reticle: the crosshair had been left hidden ({why}): shown again"); }
                }
                catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("reticle: showing the crosshair again", e); } }
            });
        }
        catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("reticle: looking at the crosshair", e); } }
    }
}

/// <summary>The UI hidden or shown: a crosshair left hidden is shown again (the character's own reticle screen up).</summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch(typeof(SharedUIComponent), "OnUIVisibilityChange")]
static class ReticleOnUiTogglePatch
{
    static void Postfix()
    {
        try { ReticleKeeper.Restore("the UI was hidden or shown", lookAbout: false); } catch { }
    }
}
