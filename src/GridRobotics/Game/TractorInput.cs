using System;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;
using GridRobotics.Gravity;

namespace GridRobotics.Game;

/// <summary>
/// The Tractor Beam Turret's extra controls (the plugin's copy of Gravity Waves): at a tractor turret's controls, right
/// click held turns what it holds with the mouse (the turret's own aim stays still meanwhile), and Shift + W/S slide it
/// nearer or farther. A mod's scripts get only a turret's aim, fire, reload and release, so these are read here and handed
/// to the scripts' TractorTurret through TractorControls. Client side; right click doesn't reload a tractor turret.
/// </summary>
public static class TractorInput
{
    static readonly object Gate = new();
    static Entity _block;          // the tractor turret whose controls the player is at (client's copy of its block)
    static volatile bool _right;   // right click held there
    static bool _toldTurn, _toldSlide;

    /// <summary>Is this block a Tractor Beam Turret (the plugin's copy's: by its composition)?</summary>
    internal static bool IsTractor(Entity block)
    {
        try { return block != null && block.GetComposition()?.Guid == TractorIds.ClientComposition; }
        catch { return false; }
    }

    internal static void Controls(Entity block)
    {
        lock (Gate) { _block = block; _right = false; }
        if (block != null) ModLog.Write("tractor turret: at its controls (right click + mouse turns what it holds, Shift + W/S slides it)");
    }

    internal static void Left(Entity block) { lock (Gate) if (_block == block) { _block = null; _right = false; } }

    internal static void Right(bool down) => _right = down;

    /// <summary>The turret's mouse look: with right click held and a grid held, it turns the grid instead (true: the
    /// turret's own turning is skipped).</summary>
    internal static bool TakeLook(Vector2 look)
    {
        Entity block;
        lock (Gate) block = _block;
        if (block == null || !_right) return false;
        var at = block.Data.GetWorldTransform().Position;
        if (!TractorControls.Holds(at)) return false;
        lock (TractorControls.Gate)
        {
            TractorControls.LookX += look.X;
            TractorControls.LookY += look.Y;
            TractorControls.BlockAt = at;
            TractorControls.At = GravityLink.Now;
        }
        if (!_toldTurn) { _toldTurn = true; ModLog.Write("tractor turret: right click held: the mouse turns what it holds"); }
        return true;
    }

    /// <summary>Client frame: while at a tractor turret's controls, Shift + W/S (the game's keyboard) handed over.</summary>
    public static void Tick()
    {
        Entity block;
        lock (Gate) block = _block;
        if (block == null) return;
        try
        {
            if (block.Scene == null) { Left(block); return; }
            var kb = World.Client?.TryGet<IInputManager>()?.Keyboard;
            float slide = 0f;
            if (kb != null && Keen.VRage.Core.Input.KeyboardInputs.Shift.IsActive(kb))
                slide = (Keen.VRage.Core.Input.KeyboardInputs.W.IsActive(kb) ? 1f : 0f) - (Keen.VRage.Core.Input.KeyboardInputs.S.IsActive(kb) ? 1f : 0f);
            var at = block.Data.GetWorldTransform().Position;
            lock (TractorControls.Gate)
            {
                TractorControls.Slide = slide;
                TractorControls.BlockAt = at;
                TractorControls.At = GravityLink.Now;
            }
            if (slide != 0f && !_toldSlide) { _toldSlide = true; ModLog.Write("tractor turret: Shift + W/S slides what it holds"); }
        }
        catch (Exception e) { ModLog.Error("tractor turret: its controls", e); }
    }

    public static void Clear() { lock (Gate) { _block = null; _right = false; } }

    static AccessTools.FieldRef<AutomatedWeaponInputHandlerComponent, AutomatedWeaponBlockToolControllableComponent> _controllableRef;
    internal static AutomatedWeaponBlockToolControllableComponent Controllable(AutomatedWeaponInputHandlerComponent h) =>
        (_controllableRef ??= AccessTools.FieldRefAccess<AutomatedWeaponInputHandlerComponent, AutomatedWeaponBlockToolControllableComponent>("_controllable"))(h);
}

/// <summary>The player takes a turret's controls (a public method): noted when it is a Tractor Beam Turret.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GravityWaves)]
[HarmonyPatch(typeof(AutomatedWeaponInputHandlerComponent), nameof(AutomatedWeaponInputHandlerComponent.Activate))]
static class TractorControlsOnPatch
{
    static void Postfix(AutomatedWeaponInputHandlerComponent __instance)
    {
        try
        {
            var block = TractorInput.Controllable(__instance)?.BlockEntity;
            if (TractorInput.IsTractor(block)) TractorInput.Controls(block);
        }
        catch (Exception e) { ModLog.Error("tractor turret: taking its controls", e); }
    }
}

/// <summary>The player leaves a turret's controls.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GravityWaves)]
[HarmonyPatch(typeof(AutomatedWeaponInputHandlerComponent), nameof(AutomatedWeaponInputHandlerComponent.Deactivate))]
static class TractorControlsOffPatch
{
    static void Prefix(AutomatedWeaponInputHandlerComponent __instance)
    {
        try { TractorInput.Left(TractorInput.Controllable(__instance)?.BlockEntity); } catch { }
    }
}

/// <summary>The turret's mouse look: skipped only for a Tractor Beam Turret holding a grid with right click held (the
/// mouse turns the grid then); every other turret, and every other moment, as the game does.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GravityWaves)]
[HarmonyPatch(typeof(AutomatedWeaponInputHandlerComponent), "HandleMouseLookAnalog")]
static class TractorLookPatch
{
    static bool Prefix(Vector2 control)
    {
        try { return !TractorInput.TakeLook(control); }
        catch { return true; }
    }
}

/// <summary>The turret's reload key (right click): on a Tractor Beam Turret it is held to turn what it holds (its
/// one-round clip reloads by itself); every other turret reloads as the game does.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GravityWaves)]
[HarmonyPatch(typeof(AutomatedWeaponInputHandlerComponent), "Reload")]
static class TractorRightClickPatch
{
    static bool Prefix(AutomatedWeaponInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!TractorInput.IsTractor(TractorInput.Controllable(__instance)?.BlockEntity)) return true;
            TractorInput.Right(value && activation != ControlActivation.End && activation != ControlActivation.Cancel);
            return false;
        }
        catch { return true; }
    }
}
