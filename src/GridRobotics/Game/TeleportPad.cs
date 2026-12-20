using System;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Teleport Pad: the Command Pad copied (tools/commandpad/make_command_pad.py, its "teleport" tool). Its screen (Alt)
/// lists every working Teleporter the relay network reaches by its block's name (renamed in its control panel, or the Grid
/// Programming tab) and its ship; right click the next, R lists them. Shot 1 picks the one chosen, shot 2 starts the
/// teleport there: the beacon's own (Teleporter.Begin: stand still while it triangulates, the swirl and hum, the backlash
/// if they move). Its rounds are harmless and given back (RemoteRounds), as the pad's.
/// </summary>
public static class TeleportPad
{
    /// <summary>The pad: its composition in a client's scene (in hand) and in the server's (make_command_pad.py's).</summary>
    internal static readonly Guid ClientComposition = new("e90317c5-4a41-112e-9ca5-54abc4a4969f");
    internal static readonly Guid ServerComposition = new("20153d0f-791c-11af-ca36-e08c303deb92");

    const string Label = "Teleport Pad";
    static Entity _picked;   // (client) the Teleporter picked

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

    static OrbitalRelay.TeleporterPick[] Picks => OrbitalRelay.InRange && OrbitalRelay.Required ? OrbitalRelay.TeleporterPicks : Array.Empty<OrbitalRelay.TeleporterPick>();
    static int Picked(OrbitalRelay.TeleporterPick[] p) => _picked == null ? -1 : Array.FindIndex(p, t => t.Block == _picked);
    static string Where(OrbitalRelay.TeleporterPick p) => p.Distance >= 1000 ? $"{p.Distance / 1000:0.0} km" : $"{p.Distance:0} m";
    static string Line(OrbitalRelay.TeleporterPick p, int i, int n) => $"{i + 1}/{n} '{Hud.Name(p.Name, 18)}' on '{Hud.Name(p.Ship, 14)}' ({Where(p)})";

    static string NoneWhy() =>
        !OrbitalRelay.Required ? "Teleport Pad: needs the Orbital Relay (tuning orbital_relay is off)"
        : !OrbitalRelay.InRange ? $"Teleport Pad: out of relay range ({OrbitalRelay.Why})"
        : "Teleport Pad: no working Teleporters in the relay network";

    /// <summary>Its screen (RemoteScreen): the Teleporters by name, the one picked, what its shots do.</summary>
    internal static RemoteScreen.Snap Screen()
    {
        var p = Picks;
        int k = Picked(p);
        return new RemoteScreen.Snap
        {
            Title = "TELEPORT PAD",
            Head = k >= 0 ? p[k].Name : p.Length > 0 ? "Pick a Teleporter" : OrbitalRelay.InRange ? "No Teleporters" : "Out of relay range",
            Items = p.Select(t => (t.Name, (string)$"{t.Ship}, {Where(t)}", true, (object)t.Block)).ToArray(),
            Sel = k,
            Status = "Shot 1 picks it, shot 2 teleports (stand still)",
        };
    }

    /// <summary>Its screen's dropdown: this Teleporter picked.</summary>
    internal static void Choose(Entity block)
    {
        var p = Picks;
        int i = Array.FindIndex(p, t => t.Block == block);
        if (i < 0) return;
        _picked = block;
        RoboBrain.Notify("Teleport to " + Line(p[i], i, p.Length));
    }

    /// <summary>Right click: the next Teleporter (a pick waiting: dropped instead).</summary>
    internal static void Next()
    {
        if (RemoteScreen.Pending(RemoteScreen.Tool.Teleport) != null) { RemoteScreen.Disarm(); RoboBrain.Notify($"{Label}: the pick dropped"); return; }
        var p = Picks;
        if (p.Length == 0) { RoboBrain.Notify(NoneWhy(), Hud.Kind.Warning); return; }
        int i = (Picked(p) + 1) % p.Length;
        _picked = p[i].Block;
        RoboBrain.Notify("Teleport to " + Line(p[i], i, p.Length));
    }

    /// <summary>R: every Teleporter, the one picked marked.</summary>
    internal static void List()
    {
        var p = Picks;
        if (p.Length == 0) { RoboBrain.Notify(NoneWhy(), Hud.Kind.Warning); return; }
        int k = Picked(p);
        RoboBrain.Notify($"{Label}: {p.Length} Teleporter(s) in the relay network");
        for (int i = 0; i < p.Length; i++) RoboBrain.Notify((i == k ? "> " : "") + Line(p[i], i, p.Length));
    }

    /// <summary>Left click: the first picks the Teleporter chosen, the second starts the teleport there (the beacon's own).
    /// True: its round goes (two a magazine, given back).</summary>
    internal static bool Fire()
    {
        var p = Picks;
        if (p.Length == 0) { RoboBrain.Notify(NoneWhy(), Hud.Kind.Warning); return false; }
        if (Teleporter.Busy) { RoboBrain.Notify("A teleport is already triangulating", Hud.Kind.Warning); return false; }
        int i = Picked(p);
        if (i < 0)
        {
            _picked = p[0].Block;
            RoboBrain.Notify($"Teleport to {Line(p[0], 0, p.Length)}: click again");
            return false;
        }
        var t = p[i];
        if (!World.HasCamera) return false;
        if (RemoteScreen.Pending(RemoteScreen.Tool.Teleport, t.Block) == null)
        {
            RemoteScreen.Arm(RemoteScreen.Tool.Teleport, t.Block, $"teleport to '{Hud.Name(t.Name, 18)}'", 5f);
            RoboBrain.Notify($"{Label}: '{Hud.Name(t.Name, 18)}' on '{Hud.Name(t.Ship, 14)}': fire again to teleport");
            return true;
        }
        RemoteScreen.Disarm();
        var row = Teleporter.CallRow;
        if (row == null) { RoboBrain.Notify($"{Label}: the Teleport Call is missing from the orbitals sheet", Hud.Kind.Error); return true; }
        ModLog.Write($"teleport pad: to '{t.Name}' on '{t.Ship}' ({t.Distance:0} m)");
        Teleporter.Begin(row, t.Block);
        return true;
    }

    /// <summary>The world closed: nothing picked.</summary>
    public static void Clear() => _picked = null;
}

/// <summary>The Teleport Pad's left click: a pick, then the teleport (each a harmless round).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "PrimaryAction")]
static class TeleportPadLeftClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!TeleportPad.IsPad(__instance)) return true;
            if (!value) return true;   // (let go: the game stops shooting)
            return activation == ControlActivation.Start && TeleportPad.Fire();
        }
        catch (Exception e) { ModLog.Error("teleport pad: left click", e); return false; }
    }
}

/// <summary>The Teleport Pad's right click: the next Teleporter (no aiming down its sights).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "SecondaryAction")]
static class TeleportPadRightClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!TeleportPad.IsPad(__instance)) return true;
            if (value && activation == ControlActivation.Start) TeleportPad.Next();
            return false;
        }
        catch (Exception e) { ModLog.Error("teleport pad: right click", e); return true; }
    }
}

/// <summary>The Teleport Pad's reload key: the list.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "ReloadAction")]
static class TeleportPadReloadPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!TeleportPad.IsPad(__instance)) return true;
            if (value && activation == ControlActivation.Start) TeleportPad.List();
            return false;
        }
        catch (Exception e) { ModLog.Error("teleport pad: R", e); return true; }
    }
}
