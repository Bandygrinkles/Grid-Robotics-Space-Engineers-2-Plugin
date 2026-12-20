using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Content;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Grid Warp Remote: a hand tool (the game's pistol copied, tools/commandpad/make_command_pad.py). Right click picks
/// the next of the player's grids with a Grid Warper (ShipWarp.Picks: its name, and whether the relays reach it); R lists
/// them all; left click fires one Grid Warp Charge (the game's own magazine, reload and ammo count: none needed in
/// creative) and the grid picked warps in where the holder looks (the first ground or grid within Reach;
/// ShipWarp.WarpGrid, as a beacon's warp). A click the pick can't use fires nothing; a round fired that the warp then
/// refuses goes back in the magazine. (RemoteScreen.cs): its screen's dropdown (Alt: the cursor) picks the grid too, and a
/// Grid Warp Charge is two shots: the first marks where it comes (where the holder looks), the second warps it there.
/// </summary>
public static class WarpRemote
{
    /// <summary>The remote: its composition in a client's scene (in hand) and in the server's (make_command_pad.py's).</summary>
    internal static readonly Guid ClientComposition = new("7c4bf774-1629-aaa7-f298-59ba6bc70c59");
    internal static readonly Guid ServerComposition = new("df37c383-dfde-e60c-6d32-5c7166a55030");

    const float Reach = 300f;     // m along the look: where the grid comes (the first ground or grid within it, else that far)
    const double FreshS = 6;      // s a click's pick waits for its round (an empty remote reloads first: 1.5 s)
    const string Label = "Grid Warp";

    sealed class Order
    {
        public Entity Warper;
        public string Name;
        public Vector3D From;
        public Vector3 Dir;
        public DateTime At;
    }

    static Entity _picked;                                    // (client) the Grid Warper picked
    static volatile Order _order;                             // (client -> server) the confirming shot: its pick and the look marked
    static DateTime _pickShot;                                // (client -> server) a first shot (marking) let fire at
    static Entity _markGun;                                   // (server) the remote whose first shot marked (its round put back if the mark is dropped)
    static volatile bool _unmark;                             // (client -> server) the mark dropped: its round back
    static readonly ConcurrentQueue<Entity> Fired = new();    // (server) remotes that fired a round

    static AccessTools.FieldRef<GunToolInputHandlerComponent, GunToolControllableComponent> _gunRef;

    /// <summary>Is this gun input handler the remote's?</summary>
    internal static bool IsRemote(GunToolInputHandlerComponent h)
    {
        try
        {
            var gun = (_gunRef ??= AccessTools.FieldRefAccess<GunToolInputHandlerComponent, GunToolControllableComponent>("_gunToolControllable"))(h);
            return gun?.Entity?.GetComposition()?.Guid == ClientComposition;
        }
        catch { return false; }
    }

    static string Status(ShipWarp.Pick p) => p.Why ?? (OrbitalRelay.Required ? "in relay range" : "ready");
    static string Line(ShipWarp.Pick p, int i, int n) => $"{i + 1}/{n} '{Hud.Name(p.Name, 18)}': {Status(p)}";
    static Hud.Kind KindOf(ShipWarp.Pick p) => p.Why == null ? Hud.Kind.Info : Hud.Kind.Warning;
    static int Picked(ShipWarp.Pick[] picks) => _picked == null ? -1 : Array.FindIndex(picks, p => p.Warper == _picked);
    const string NoGrids = "Grid Warp: no grids of yours with a Grid Warper";

    /// <summary>Its screen (RemoteScreen): the grids, the one picked, what its shots do.</summary>
    internal static RemoteScreen.Snap Screen()
    {
        var picks = ShipWarp.Picks;
        int k = Picked(picks);
        return new RemoteScreen.Snap
        {
            Title = "GRID WARP",
            Head = k >= 0 ? picks[k].Name : picks.Length > 0 ? "Pick a grid" : "No grids with a Grid Warper",
            Items = picks.Select(p => (p.Name, (string)null, p.Why == null, (object)p.Warper)).ToArray(),
            Sel = k,
            Status = "Shot 1 marks the spot, shot 2 warps it",
        };
    }

    /// <summary>Its screen's dropdown: this grid's Grid Warper picked.</summary>
    internal static void Choose(Entity warper)
    {
        var picks = ShipWarp.Picks;
        int i = Array.FindIndex(picks, p => p.Warper == warper);
        if (i < 0) return;
        _picked = warper; Unmark();
        RoboBrain.Notify("Warp " + Line(picks[i], i, picks.Length), KindOf(picks[i]));
    }

    static void Unmark()
    {
        if (RemoteScreen.Pending(RemoteScreen.Tool.Warp) == null) return;
        RemoteScreen.Disarm();
        _unmark = true;
    }

    /// <summary>Right click: the next grid (a mark waiting: dropped instead).</summary>
    internal static void Next()
    {
        if (RemoteScreen.Pending(RemoteScreen.Tool.Warp) != null) { Unmark(); RoboBrain.Notify("Grid Warp: the mark dropped"); return; }
        var picks = ShipWarp.Picks;
        if (picks.Length == 0) { RoboBrain.Notify(NoGrids, Hud.Kind.Warning); return; }
        int i = (Picked(picks) + 1) % picks.Length;
        _picked = picks[i].Warper;
        RoboBrain.Notify("Warp " + Line(picks[i], i, picks.Length), KindOf(picks[i]));
    }

    /// <summary>R: every grid, the one picked marked.</summary>
    internal static void List()
    {
        var picks = ShipWarp.Picks;
        if (picks.Length == 0) { RoboBrain.Notify(NoGrids, Hud.Kind.Warning); return; }
        int ready = picks.Count(p => p.Why == null), k = Picked(picks);
        RoboBrain.Notify($"Grid Warp: {picks.Length} grid(s), {ready} {(OrbitalRelay.Required ? "in relay range" : "ready")}");
        for (int i = 0; i < picks.Length; i++)
            RoboBrain.Notify((i == k ? "> " : "") + Line(picks[i], i, picks.Length), KindOf(picks[i]));
    }

    /// <summary>Left click: the round may go (true) when the grid picked can warp: the first marks where it comes, the
    /// second warps it there (its pick and the marked look noted for the server); else nothing fires and the HUD says why
    /// (none picked yet: the first shown, picked for the next click).</summary>
    internal static bool Fire()
    {
        var picks = ShipWarp.Picks;
        if (picks.Length == 0) { RoboBrain.Notify(NoGrids, Hud.Kind.Warning); return false; }
        int i = Picked(picks);
        if (i < 0)
        {
            _picked = picks[0].Warper;
            RoboBrain.Notify($"Warp {Line(picks[0], 0, picks.Length)}: click again", KindOf(picks[0]));
            return false;
        }
        var p = picks[i];
        if (p.Why != null) { RoboBrain.Notify($"{Label}: '{Hud.Name(p.Name, 18)}' {p.Why}", Hud.Kind.Warning); return false; }
        if (!World.HasCamera) return false;
        var m = RemoteScreen.Pending(RemoteScreen.Tool.Warp, p.Warper);
        if (m == null)
        {
            RemoteScreen.Arm(RemoteScreen.Tool.Warp, p.Warper, $"Warp '{Hud.Name(p.Name, 18)}' here", Reach);
            _pickShot = DateTime.UtcNow;
            RoboBrain.Notify($"{Label}: '{Hud.Name(p.Name, 18)}' comes where marked: fire again to warp it");
            return true;
        }
        RemoteScreen.Disarm();
        _order = new Order { Warper = p.Warper, Name = p.Name, From = m.From, Dir = m.Dir, At = DateTime.UtcNow };
        return true;
    }

    /// <summary>Server, in the game's shooting job (GunToolComponent.AfterShoot): a remote fired a round.</summary>
    internal static void Shot(Entity gun) => Fired.Enqueue(gun);

    /// <summary>Server, each frame (the session's update, where grids may be moved): each round fired, its grid warped where
    /// its holder looked; the remote stops (a round a click) and loads its next charge.</summary>
    public static void ServerUpdate(Session server)
    {
        if (_unmark) { _unmark = false; if (_markGun != null) { Refund(_markGun); _markGun = null; } }
        while (Fired.TryDequeue(out var e))
        {
            GunToolComponent gun = null;
            try
            {
                gun = e.TryGet<GunToolComponent>();
                if (gun != null) gun.IsShooting = false;   // (held down, it fires no more)
                var o = _order;
                _order = null;
                if (o == null && (DateTime.UtcNow - _pickShot).TotalSeconds <= FreshS)
                {
                    _pickShot = default; _markGun = e;   // (a first shot: it marked where the grid comes)
                    continue;
                }
                if (o == null || (DateTime.UtcNow - o.At).TotalSeconds > FreshS)
                {
                    ModLog.Write("grid warp remote: a round fired with no click's pick waiting: put back");
                    Refund(e);
                    continue;
                }
                var grid = Alive(o.Warper) ? o.Warper.TryGet<CubeBlockComponent>()?.Grid?.Entity : null;
                var why = grid == null ? "has no Grid Warper any more" : ShipWarp.WhyNotWarp(o.Warper, grid);
                if (why != null)
                {
                    Hud.Post($"{Label}: '{Hud.Name(o.Name, 18)}' {why}", Hud.Kind.Warning);
                    ModLog.Write($"grid warp remote: '{o.Name}' refused ({why}): the charge put back");
                    Refund(e); if (_markGun == e) Refund(e);
                    _markGun = null;
                    continue;
                }
                var at = ShipWarp.AimPoint(server, o.From, o.Dir, Reach, new HashSet<Entity>(ShipWarp.Assembly(grid)));
                ModLog.Write($"grid warp remote: '{o.Name}' to {at} ({(at - o.From).Length():0} m along the look)");
                if (!ShipWarp.WarpGrid(server, o.Warper, Label, at)) { Refund(e); if (_markGun == e) Refund(e); }
                _markGun = null;   // (no arrival sound: the game's respawn jingle it was)
            }
            catch (Exception ex)
            {
                ModLog.Error("grid warp remote", ex);
                Hud.Post($"{Label}: the warp failed", Hud.Kind.Error);
            }
            finally
            {
                try { if (gun != null && e.Data.GetReadPtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>().Ammo <= 0) gun.TryReloadDirect(); } catch { }   // (the next charge loaded once both shots are gone, when the holder has one)
            }
        }
    }

    /// <summary>A round fired for a warp that didn't go: back in the remote's magazine.</summary>
    static void Refund(Entity gun)
    {
        try
        {
            ref var d = ref gun.Data.GetWritePtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>();
            if (!d.HasUnlimitedAmmo) d.Ammo += 1;
        }
        catch (Exception e) { ModLog.Error("grid warp remote: putting its charge back", e); }
    }

    static bool Alive(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }

    /// <summary>The world closed: nothing picked or waiting.</summary>
    public static void Clear()
    {
        _picked = null;
        _order = null; _markGun = null; _unmark = false; _pickShot = default;
        while (Fired.TryDequeue(out _)) { }
    }
}

/// <summary>The remote's left click: fires (one Grid Warp Charge) only when the grid picked can warp. Every other gun fires
/// as the game does.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "PrimaryAction")]
static class WarpRemoteLeftClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!WarpRemote.IsRemote(__instance)) return true;
            if (!value) return true;                                    // (let go: the game stops shooting)
            return activation == ControlActivation.Start && WarpRemote.Fire();
        }
        catch (Exception e) { ModLog.Error("grid warp remote: left click", e); return false; }
    }
}

/// <summary>The remote's right click: the next grid (no aiming down its sights).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "SecondaryAction")]
static class WarpRemoteRightClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!WarpRemote.IsRemote(__instance)) return true;
            if (value && activation == ControlActivation.Start) WarpRemote.Next();
            return false;
        }
        catch (Exception e) { ModLog.Error("grid warp remote: right click", e); return true; }
    }
}

/// <summary>The remote's reload key: the list (it loads its charges itself: after each warp, and on a click when empty).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "ReloadAction")]
static class WarpRemoteReloadPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!WarpRemote.IsRemote(__instance)) return true;
            if (value && activation == ControlActivation.Start) WarpRemote.List();
            return false;
        }
        catch (Exception e) { ModLog.Error("grid warp remote: R", e); return true; }
    }
}

/// <summary>A gun fired a round on the server: the remote's warps its grid (WarpRemote.ServerUpdate).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolComponent), "AfterShoot")]
static class WarpRemoteShotPatch
{
    static void Postfix(GunToolComponent __instance)
    {
        try
        {
            var e = __instance.Entity;
            if (e?.GetComposition()?.Guid == WarpRemote.ServerComposition) WarpRemote.Shot(e);
        }
        catch { }
    }
}
