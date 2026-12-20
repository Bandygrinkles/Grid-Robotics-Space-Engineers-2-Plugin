using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Keen.Game2.Client.GameSystems;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.GameSystems.Toolbars.Actions;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools;
using Keen.Game2.Simulation.WorldObjects.Shared.Toolbar;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.UI.PropertyInspector;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Energy Blade's "Swing" hotbar action.
/// - It is one of the game's own button actions (DetailModelButtonToolbarAction: its type and method names saved as text),
///   naming Swing below; the patches give it its method. Without the plugin a saved Swing slot is just an invalid action.
/// - Picked on a cockpit's hotbar it stays picked as a tool's slot does (not run by its number key). Each left click then
///   runs it through the game's own request (BlockToolbarServerComponent.RequestActivateTile), and on the server it asks
///   the mech whose arm carries the blade for one swing (GridNpc.PilotSwingAsk, GridNpcMelee.cs).
/// </summary>
public sealed class EnergyBladeSwing
{
    // (this type's and method's names are saved in toolbars: never rename them)
    [Label("Swing"), ActionIcon("WeaponBlockToolAction")]
    public void Swing() { }

    internal static readonly MethodInfo Method = typeof(EnergyBladeSwing).GetMethod(nameof(Swing));
    static readonly string TypeName = typeof(EnergyBladeSwing).FullName;

    internal static bool Is(DetailModelButtonToolbarAction a) => a != null && a.MethodName == nameof(Swing) && a.DetailModelType == TypeName;
    internal static bool Is(IToolbarAction a) => a is DetailModelButtonToolbarAction d && Is(d);
    internal static bool Is(ToolbarTile t) => t is ToolbarActionTile at && Is(at.Action);

    static readonly HashSet<Guid> Blades = new() { EnergyBlade.Large.Block, EnergyBlade.Small.Block };
    internal static bool IsBladeComposite(EntityCompositeDefinition c)
    {
        try { var d = c?.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>(); return d != null && Blades.Contains(d.Guid); }
        catch { return false; }
    }
}

/// <summary>Client: the cockpit hotbar's Swing slot while it is picked, and each left click sent on as the game sends a slot's run.</summary>
static class BladeSwing
{
    static volatile BlockToolbarHandlerComponent _picked;   // the cockpit's hotbar handler that has a Swing slot picked
    static bool _was, _cursorTrusted, _told, _failTold;
    static readonly FieldInfo ToolbarF = AccessTools.Field(typeof(BlockToolbarHandlerComponent), "_toolbar");
    static readonly FieldInfo AdapterF = AccessTools.Field(typeof(BlockToolbarHandlerComponent), "_adapter");
    static readonly FieldInfo IndexF = AccessTools.Field(typeof(BlockToolbarHandlerComponent), "_toolbarIndex");

    internal static void Picked(BlockToolbarHandlerComponent h) { _picked = h; _was = true; }   // (a fresh press swings: not one held as it was picked)
    internal static void Unpicked(BlockToolbarHandlerComponent h) { if (_picked == h) _picked = null; }
    internal static bool IsPicked(BlockToolbarHandlerComponent h) => _picked == h;

    /// <summary>Client frame: a left click (a fresh press, no menu or terminal up) with the Swing slot still picked runs it.</summary>
    public static void ClientTick()
    {
        var h = _picked;
        if (h == null) return;
        bool down = false;
        try
        {
            var mouse = World.Client?.TryGet<Keen.VRage.Input.IInputManager>()?.Mouse;
            down = mouse != null && Keen.VRage.Core.Input.MouseInputs.Left.IsActive(mouse);
        }
        catch { }
        down |= GridNpc.RigKeyDown(0x01);
        bool cursor = CursorShown();
        if (!cursor) _cursorTrusted = true;   // (seen hidden in play: shown means a screen is up)
        bool press = down && !_was;
        _was = down;
        if (!press || RigUi.TerminalOpen || (cursor && _cursorTrusted)) return;
        try
        {
            if (ToolbarF?.GetValue(h) is not IToolbarStateHandler bar || AdapterF?.GetValue(h) is not EntityAdapterComponent adapter || IndexF?.GetValue(h) is not int index) { _picked = null; return; }
            var block = adapter.ObservedEntity;
            if (block == null || block.Scene == null) { _picked = null; return; }
            var sel = bar.Selection;
            if (sel.ToolbarIndexIndex < 0 || sel.ToolbarIndexIndex >= bar.Tiles.Count || sel.TileIndex < 0 || sel.TileIndex >= bar.Tiles[sel.ToolbarIndexIndex].Count
                || !EnergyBladeSwing.Is(bar.Tiles[sel.ToolbarIndexIndex][sel.TileIndex])) { _picked = null; return; }
            BlockToolbarServerComponent.RequestActivateTile(block, index, sel).SkipWait();
            if (!_told) { _told = true; ModLog.Write("energy blade: a left click on a cockpit's Swing slot (sent to the server: the mech carrying the blade swings)"); }
        }
        catch (Exception e) { if (!_failTold) { _failTold = true; ModLog.Error("energy blade: the Swing slot's click", e); } }
    }

    [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    static bool CursorShown()
    {
        try { var ci = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() }; return GetCursorInfo(ref ci) && (ci.Flags & 1) != 0 && ci.Cursor != IntPtr.Zero; }
        catch { return false; }
    }

    public static void Clear() { _picked = null; _was = true; }
}

/// <summary>Swing in an Energy Blade's list of actions (Edit Actions, a block's or a group of blades'), at the top.</summary>
[Feature(Features.EnergyBlade)]
[HarmonyPatch(typeof(StreamedControlPanelSessionComponent), nameof(StreamedControlPanelSessionComponent.GetAvailableActions), typeof(BlockToolsDefinition), typeof(EntityCompositeDefinition))]
static class BladeSwingListPatch
{
    static void Postfix(EntityCompositeDefinition block, List<IToolbarAction> __result)
    {
        try { if (__result != null && EnergyBladeSwing.IsBladeComposite(block)) __result.Insert(0, new DetailModelButtonToolbarAction(EnergyBladeSwing.Method)); }
        catch (Exception e) { ModLog.Error("energy blade: its Swing action", e); }
    }
}

/// <summary>A Swing action's method (the game looks its saved names up among its own block models: not ours).</summary>
[Feature(Features.EnergyBlade)]
[HarmonyPatch(typeof(DetailModelButtonToolbarAction), nameof(DetailModelButtonToolbarAction.Method), MethodType.Getter)]
static class BladeSwingMethodPatch
{
    static bool Prefix(DetailModelButtonToolbarAction __instance, ref MethodInfo __result)
    {
        if (!EnergyBladeSwing.Is(__instance)) return true;
        __result = EnergyBladeSwing.Method;
        return false;
    }
}

/// <summary>A Swing slot run (server): the mech carrying the blade swings (GridNpcMelee.cs); never the game's button invoke.</summary>
[Feature(Features.EnergyBlade)]
[HarmonyPatch(typeof(DetailModelButtonToolbarAction), nameof(DetailModelButtonToolbarAction.TryRun))]
static class BladeSwingRunPatch
{
    static bool Prefix(DetailModelButtonToolbarAction __instance, Entity block, ref bool __result)
    {
        if (!EnergyBladeSwing.Is(__instance)) return true;
        __result = EnergyBlade.IsBlade(block);
        if (__result && Features.On(Features.GridNpcs)) RoboBrain.ServerQueue.Enqueue(_ => GridNpc.PilotSwingAsk(block));
        return false;
    }
}

/// <summary>A Swing slot is picked by its number key and stays picked (as a tool's), not run once as a button's is.</summary>
[Feature(Features.EnergyBlade)]
[HarmonyPatch(typeof(ToolbarActionTile), nameof(ToolbarActionTile.AllowLightSelection), MethodType.Getter)]
static class BladeSwingPickPatch
{
    static bool Prefix(ToolbarActionTile __instance, ref bool __result)
    {
        if (!EnergyBladeSwing.Is(__instance.Action)) return true;
        __result = false;
        return false;
    }
}

/// <summary>The cockpit's hotbar handler picking a Swing slot: kept (BladeSwing), not run; picking anything else lets it go
/// (a button run by its number key leaves the picked slot as it was).</summary>
[Feature(Features.EnergyBlade)]
[HarmonyPatch(typeof(BlockToolbarHandlerComponent), nameof(BlockToolbarHandlerComponent.TryHandle))]
static class BladeSwingHandlePatch
{
    static bool Prefix(BlockToolbarHandlerComponent __instance, ToolbarTile tile, bool activateImmediately, ref bool __result)
    {
        if (EnergyBladeSwing.Is(tile))
        {
            // (a tool equipped for the slot picked before, a gun's say, put away as picking a slot of no tool does)
            try { __instance.StopHandling(true, false); } catch (Exception e) { ModLog.Error("energy blade: putting the cockpit's tool away for Swing", e); }
            BladeSwing.Picked(__instance); __result = true; return false;
        }
        if (BladeSwing.IsPicked(__instance) && !(activateImmediately && tile != null && tile.AllowLightSelection)) BladeSwing.Unpicked(__instance);
        return true;
    }
}

[Feature(Features.EnergyBlade)]
[HarmonyPatch(typeof(BlockToolbarHandlerComponent), nameof(BlockToolbarHandlerComponent.StopHandling))]
static class BladeSwingStopPatch
{
    static void Prefix(BlockToolbarHandlerComponent __instance, bool immediateActivation)
    {
        if (!immediateActivation) BladeSwing.Unpicked(__instance);
    }
}
