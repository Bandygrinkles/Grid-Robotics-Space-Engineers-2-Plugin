using System;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.UI.InGame;
using GridRobotics.Core;
using GridRobotics.Game;

namespace GridRobotics.FutureTech;

/// <summary>
/// The hotbar in camera views (client): the game hides the hotbar at every turret's controls
/// (AutomatedWeaponInputHandlerComponent.Activate), and a hidden hotbar ignores its number keys. A camera turret, one whose
/// controls pass the hotbar on to the cockpit (Future Tech's Camera Turret and Pilot Camera; the game's turrets keep it),
/// gets it shown again. Without the plugin those cameras work as they are, without a hotbar.
/// </summary>
public static class CameraViews
{
    static bool _told;

    static AccessTools.FieldRef<AutomatedWeaponInputHandlerComponent, InGameUI> _uiRef;
    static InGameUI Ui(AutomatedWeaponInputHandlerComponent h) =>
        (_uiRef ??= AccessTools.FieldRefAccess<AutomatedWeaponInputHandlerComponent, InGameUI>("_inGameUi"))(h);

    internal static void On(AutomatedWeaponInputHandlerComponent h)
    {
        var c = TractorInput.Controllable(h);
        if (c == null || !c.PassedInputKindsAllowed.Contains(InputKinds.Toolbar)) return;
        Ui(h)?.SetToolbarsVisible(visible: true);
        if (!_told) { _told = true; ModLog.Write("camera view: the hotbar is shown at a camera turret's controls"); }
    }
}

/// <summary>A camera turret's controls taken: its hotbar shown (the game hid it).</summary>
[Feature(Features.CameraHotbar)]
[HarmonyPatch(typeof(AutomatedWeaponInputHandlerComponent), nameof(AutomatedWeaponInputHandlerComponent.Activate))]
static class CameraHotbarPatch
{
    static void Postfix(AutomatedWeaponInputHandlerComponent __instance)
    {
        try { CameraViews.On(__instance); } catch (Exception e) { ModLog.Error("camera view", e); }
    }
}
