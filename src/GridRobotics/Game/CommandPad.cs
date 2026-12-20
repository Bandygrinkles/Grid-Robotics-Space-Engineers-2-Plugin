using System;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.Input;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Mech Command Pad: a hand tool (the game's pistol copied, tools/commandpad/make_command_pad.py) whose clicks are
/// orders. Right click picks the order (Follow, Stay, Passive, Defensive, Aggressive, Haul Freight, Drop Freight, Park,
/// Wander, round again); left click gives it to the mech you look at (within 100 m), or to every mech of yours within 100 m
/// when you look at none. The freight orders go to one mech with a Ship Gravity Wave Gun on an arm (GridNpcFreight.cs). The
/// wheel stays the hotbar's (it would put the pad away). It never fires, aims down its sights or reloads. Client side: the
/// orders go to the server (Humanoids.Order). (RemoteScreen.cs): its screen's dropdown (Alt: the cursor) picks the order
/// too, and it fires two harmless rounds a magazine (put back once both are gone): the first picks the mech looked at
/// (marked), the second gives it the order.
/// </summary>
public static class CommandPad
{
    /// <summary>The pad in hand, in a client's scene: its composition (make_command_pad.py's ClientComp).</summary>
    internal static readonly Guid ClientComposition = new("cb2d4a8b-1f89-75b7-49b7-2e6d72a45efa");
    /// <summary>Its server composition (its rounds: RemoteRounds).</summary>
    internal static readonly Guid ServerComposition = new("a65eae06-416c-4e0d-2420-8aebd477506d");

    static Humanoids.PadOrder _order = Humanoids.PadOrder.Stay;

    static AccessTools.FieldRef<GunToolInputHandlerComponent, GunToolControllableComponent> _gunRef;

    /// <summary>Is this gun input handler the pad's?</summary>
    internal static bool IsPad(GunToolInputHandlerComponent h)
    {
        try
        {
            var gun = (_gunRef ??= AccessTools.FieldRefAccess<GunToolInputHandlerComponent, GunToolControllableComponent>("_gunToolControllable"))(h);
            return gun?.Entity?.GetComposition()?.Guid == ClientComposition;
        }
        catch { return false; }
    }

    static string Describe(Humanoids.PadOrder o) => o switch
    {
        Humanoids.PadOrder.Follow => "Follow me",
        Humanoids.PadOrder.Stay => "Stay here",
        Humanoids.PadOrder.Passive => "Passive (hold fire)",
        Humanoids.PadOrder.Defensive => "Defensive (fire when near)",
        Humanoids.PadOrder.HaulFreight => "Haul freight (the grid you look at)",
        Humanoids.PadOrder.DropFreight => "Drop freight (where you look)",
        Humanoids.PadOrder.Aggressive => "Aggressive (hunt hostiles)",
        Humanoids.PadOrder.Park => "Park (a foot locks)",
        Humanoids.PadOrder.Wander => "Wander (roam about)",
        _ => o.ToString(),
    };

    /// <summary>An order's name on its screen's dropdown, no description (they were cut off there).</summary>
    static string Short(Humanoids.PadOrder o) { var d = Describe(o); int i = d.IndexOf(" ("); return i > 0 ? d[..i] : d; }

    static readonly Humanoids.PadOrder[] Orders = Enum.GetValues<Humanoids.PadOrder>();

    /// <summary>Its screen (RemoteScreen): the orders, the one picked, what its shots do.</summary>
    internal static RemoteScreen.Snap Screen() => new()
    {
        Title = "MECH COMMAND PAD",
        Head = Short(_order),
        Items = Orders.Select(o => (Short(o), (string)null, true, (object)o)).ToArray(),
        Sel = (int)_order,
        Status = "Shot 1 picks a mech (none: all near), shot 2 orders",
    };

    /// <summary>Its screen's dropdown: this order picked.</summary>
    internal static void Choose(Humanoids.PadOrder o)
    {
        _order = o;
        RoboBrain.Notify($"Pad order: {Describe(_order)}");
    }

    /// <summary>Right click: the next order (a pick waiting: dropped instead).</summary>
    internal static void Next()
    {
        if (RemoteScreen.Pending(RemoteScreen.Tool.Pad) != null) { RemoteScreen.Disarm(); RoboBrain.Notify("Pad: the pick dropped"); return; }
        _order = (Humanoids.PadOrder)(((int)_order + 1) % Orders.Length);
        RoboBrain.Notify($"Pad order: {Describe(_order)}");
    }

    /// <summary>Left click: the first picks along the camera's look (marked); the second gives the order there. True: its
    /// round goes (the gun fires: two a magazine).</summary>
    internal static bool Give()
    {
        if (!World.HasCamera) return false;
        var m = RemoteScreen.Pending(RemoteScreen.Tool.Pad);
        if (m == null)
        {
            RemoteScreen.Arm(RemoteScreen.Tool.Pad, null, Describe(_order), 100f);
            RoboBrain.Notify($"Pad: '{Describe(_order)}' for the mech you look at (none: all within 100 m): fire again to give it");
            return true;
        }
        RemoteScreen.Disarm();
        Humanoids.Order(m.From, m.Dir, _order);
        return true;
    }
}

/// <summary>The pad's left click: a pick, then an order (each a harmless round). Every other gun fires as the game does.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "PrimaryAction")]
static class CommandPadLeftClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!CommandPad.IsPad(__instance)) return true;
            if (!value) return true;   // (let go: the game stops shooting)
            return activation == ControlActivation.Start && CommandPad.Give();
        }
        catch (Exception e) { ModLog.Error("command pad: left click", e); return true; }
    }
}

/// <summary>The pad's right click: the next order (no aiming down its sights).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "SecondaryAction")]
static class CommandPadRightClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!CommandPad.IsPad(__instance)) return true;
            if (value && activation == ControlActivation.Start) CommandPad.Next();
            return false;
        }
        catch (Exception e) { ModLog.Error("command pad: right click", e); return true; }
    }
}

/// <summary>The pad's reload key: nothing to reload.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "ReloadAction")]
static class CommandPadReloadPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance)
    {
        try { return !CommandPad.IsPad(__instance); }
        catch { return true; }
    }
}
