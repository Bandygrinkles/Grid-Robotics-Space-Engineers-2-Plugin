using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Multiplayer.Sessions;
using Keen.VRage.Library.Utils;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.VRage.Physics.Data;
using GridRobotics.Content;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Grid Remote and the Remote Control block.
/// - The Remote Control block: a 0.5 m block (Automation > Remote Control; the Grid Warper's model, tools/remotecontrol).
/// - The Grid Remote: a hand tool (the game's pistol copied, as the Mech Command Pad: tools/commandpad/make_command_pad.py).
///   Right click picks the next grid of yours with a working Remote Control, an antenna and a cockpit or seat that your
///   relays reach (or any, with no relay needed); R lists them; left click takes its controls.
/// - Piloting: you are put at the grid's seat (the game's own seating, SeatComponent.TrySetPilotAsync: so its cockpit's
///   controls, its toolbar and its camera are exactly a pilot's), and where you stood is kept. F leaves the seat as from
///   any cockpit, and you are put back where you stood; so are you when the grid loses its Remote Control, antenna or seat,
///   when your relays no longer reach it, or when it is destroyed. The remote never fires (loaded with one harmless round,
///   as the pad is).
/// (RemoteScreen.cs): its screen's dropdown (Alt: the cursor) picks the grid, and it fires two harmless rounds a magazine
/// (put back once both are gone): the first picks the grid, the second takes its controls.
/// </summary>
public static class GridRemote
{
    /// <summary>The remote: its composition in a client's scene (in hand) and in the server's (make_command_pad.py's).</summary>
    internal static readonly Guid ClientComposition = new("ad96eae9-ee9b-0d6b-515e-cd6fce765865");
    internal static readonly Guid ServerComposition = new("f435170e-5a6d-3214-80e3-c921b11c3aa8");
    /// <summary>The Remote Control block's definition (tools/remotecontrol/make_remote_control.py: remote-control:Powerable).</summary>
    internal static readonly Guid Block = new("1c705c30-3315-b250-88d3-7b21cbbfaffc");
    const string Label = "Remote";

    /// <summary>A grid the remote can pick (server, each second): its name, its Remote Control and seat, why not now.</summary>
    internal sealed class Pick { public Entity Grid, Block, Seat; public string Name, Why; }
    internal static volatile Pick[] Picks = Array.Empty<Pick>();

    /// <summary>A grid piloted from afar: the player at its seat, and where they stood (given back when they leave it).</summary>
    sealed class Flight
    {
        public Entity Grid, Block, Seat, Player; public string Name; public double Since; public int Checked;
        public WorldTransform ReturnAt;         // where the player stood when the remote took them to the seat
        public Entity Stood; public RelativeTransform StoodRel;   // the grid they stood on (a block within 3 m), and where on it: the spot rides with it
        public bool Seated;                     // they are at its seat (the game's seating is asked for, then its Pilot read)
        public bool Returning; public double ReturnAskedAt; public string Why;   // the seat asked to let them go: home once it has
        public double ClearedAt = -1; public int Homed;   // the seat let them go at: the game's own unseating places them first, then they are put home a few ticks over
    }
    static Flight _flight;                      // server
    static volatile bool _busy;                 // server -> client: a grid is piloted now
    static Entity _picked;                      // client: the grid picked
    static volatile Entity _wantGrid;           // client -> server: take its controls
    static int _tick;
    static string _picksLogged;
    static double Clock => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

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

    internal static bool IsRemoteBlock(Entity b) => b?.TryGet<CubeBlockComponent>()?.Definition?.Guid == Block;

    // ================= the tool (client) =================
    static string Line(Pick p, int i, int n) => $"{i + 1}/{n} '{Hud.Name(p.Name, 18)}': {p.Why ?? (OrbitalRelay.Required ? "in relay range" : "ready")}";
    static Hud.Kind KindOf(Pick p) => p.Why == null ? Hud.Kind.Info : Hud.Kind.Warning;
    static int Picked(Pick[] picks) => _picked == null ? -1 : Array.FindIndex(picks, p => p.Grid == _picked);
    const string NoGrids = "Remote: no grids of yours with a Remote Control, an antenna and a seat";

    /// <summary>Its screen (RemoteScreen): the grids, the one picked, what its shots do.</summary>
    internal static RemoteScreen.Snap Screen()
    {
        var picks = Picks;
        int k = Picked(picks);
        return new RemoteScreen.Snap
        {
            Title = "GRID REMOTE",
            Head = _busy ? "At a grid's seat" : k >= 0 ? picks[k].Name : picks.Length > 0 ? "Pick a grid" : "No grids with a Remote Control",
            Items = picks.Select(p => (p.Name, (string)null, p.Why == null, (object)p.Grid)).ToArray(),
            Sel = k,
            Status = "Shot 1 picks the grid, shot 2 takes control",
        };
    }

    /// <summary>Its screen's dropdown: this grid picked.</summary>
    internal static void Choose(Entity grid)
    {
        var picks = Picks;
        int i = Array.FindIndex(picks, p => p.Grid == grid);
        if (i < 0) return;
        _picked = grid;
        RoboBrain.Notify($"{Label} {Line(picks[i], i, picks.Length)}", KindOf(picks[i]));
    }

    /// <summary>Right click: the next grid (a pick waiting: dropped instead).</summary>
    internal static void Next()
    {
        if (RemoteScreen.Pending(RemoteScreen.Tool.Remote) != null) { RemoteScreen.Disarm(); RoboBrain.Notify($"{Label}: the pick dropped"); return; }
        var picks = Picks;
        if (picks.Length == 0) { RoboBrain.Notify(NoGrids, Hud.Kind.Warning); return; }
        int i = (Picked(picks) + 1) % picks.Length;
        _picked = picks[i].Grid;
        RoboBrain.Notify($"{Label} {Line(picks[i], i, picks.Length)}", KindOf(picks[i]));
    }

    /// <summary>R: every grid, the one picked marked.</summary>
    internal static void List()
    {
        var picks = Picks;
        if (picks.Length == 0) { RoboBrain.Notify(NoGrids, Hud.Kind.Warning); return; }
        int ready = picks.Count(p => p.Why == null), k = Picked(picks);
        RoboBrain.Notify($"{Label}: {picks.Length} grid(s), {ready} {(OrbitalRelay.Required ? "in relay range" : "ready")}");
        for (int i = 0; i < picks.Length; i++) RoboBrain.Notify((i == k ? "> " : "") + Line(picks[i], i, picks.Length), KindOf(picks[i]));
    }

    /// <summary>Left click: the first picks the grid (the list's, else the first), the second pilots it (you are taken to
    /// its seat). True: its round goes (two a magazine).</summary>
    internal static bool Click()
    {
        if (_busy) { RoboBrain.Notify($"{Label}: you are at a grid's seat already: F leaves it and brings you back", Hud.Kind.Warning); return false; }
        var picks = Picks;
        if (picks.Length == 0) { RoboBrain.Notify(NoGrids, Hud.Kind.Warning); return false; }
        int i = Picked(picks);
        if (i < 0) { i = 0; _picked = picks[0].Grid; }
        var p = picks[i];
        if (p.Why != null) { RemoteScreen.Disarm(); RoboBrain.Notify($"{Label}: '{Hud.Name(p.Name, 18)}' {p.Why}", Hud.Kind.Warning); return false; }
        if (RemoteScreen.Pending(RemoteScreen.Tool.Remote, p.Grid) == null)
        {
            RemoteScreen.Arm(RemoteScreen.Tool.Remote, p.Grid, $"pilot '{Hud.Name(p.Name, 18)}'", 10f);
            RoboBrain.Notify($"{Label}: '{Hud.Name(p.Name, 18)}' picked: fire again to take its controls", KindOf(p));
            return true;
        }
        RemoteScreen.Disarm();
        _wantGrid = p.Grid;
        return true;
    }

    /// <summary>Client frame: nothing to do while a grid is piloted (the game's own seat has the player).</summary>
    public static void ClientTick(double now) { }

    public static void Clear()
    {
        _picked = null; _wantGrid = null; _flight = null; _busy = false;
        Picks = Array.Empty<Pick>(); _picksLogged = null;
    }

    // ================= the server =================
    public static void ServerTick(Session server)
    {
        if (++_tick % 60 == 0) ListGrids(server);
        var want = _wantGrid;
        if (want != null) { _wantGrid = null; Start(server, want); }
        if (_flight != null) Fly(server);
    }

    /// <summary>Every second: the player's grids with a Remote Control, each once, and why each can't be piloted now.</summary>
    static void ListGrids(Session server)
    {
        IdentityId? me = null;
        try { me = server.TryGet<IPlayerIdentityProvider>()?.LocalIdentity; } catch { }
        var picks = new Dictionary<Entity, Pick>();
        foreach (var e in server.GetEntitiesOfType<LightComponent>())   // (the block is the Grid Warper's: a light underneath, so only lights are looked at)
        {
            try
            {
                if (!IsRemoteBlock(e)) continue;
                if (GridNpc.IsEditorGrid(e.TryGet<CubeBlockComponent>()?.Grid?.Entity)) continue;   // (GK's copy on the editor's stage)
                var owner = OrbitalRelay.Find<OwnershipComponent>(e)?.Owner;
                if (me.HasValue && owner.HasValue && !owner.Value.Equals(me.Value)) continue;
                var grid = e.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                if (grid == null) continue;
                string why = WhyNot(e, grid, out var seat);
                if (picks.TryGetValue(grid, out var had) && (had.Why == null || why != null)) continue;
                picks[grid] = new Pick { Grid = grid, Block = e, Seat = seat, Why = why, Name = grid.TryGet<CubeGridComponent>()?.DisplayName.ToString() is { Length: > 0 } n ? n : "a grid" };
            }
            catch { }
        }
        var list = picks.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        Picks = list;
        var said = string.Join("; ", list.Select(p => $"'{p.Name}' {p.Why ?? "ready"}"));
        if (said != _picksLogged)
        {
            _picksLogged = said;
            ModLog.Write($"grid remote: its list: {(list.Length == 0 ? "no grids of the player's with a Remote Control" : said)}");
        }
    }

    /// <summary>Can this seat fly its grid? The game's own rule: the seat's client controllable must take "Movement" (the
    /// player's controller gives the top controllable its definition's ConsumedInputKinds; the cockpit's input handler
    /// turns on its movement keys only for "Movement", the hotbar only for "Toolbar"). The 1.5 m passenger Seat has a
    /// cockpit component too, but its controllable takes only "Utility": seated there by the remote, the player had the HUD
    /// and F, and no hotbar or flight. Read once per block composition.</summary>
    static readonly Dictionary<Guid, bool> _flies = new();
    static readonly StringId PassengerSeat = StringId.Get("PassengerSeat");

    static bool Flies(Entity block, SeatComponent sc)
    {
        var comp = block.GetComposition();
        if (comp == null) return false;
        lock (_flies) if (_flies.TryGetValue(comp.Guid, out var known)) return known;
        bool? flies = null;
        try
        {
            // (the server composition's client prefab, as the game maps it: RuntimeBakedBlockPreciseCollidersComponent)
            var map = World.Server?.TryGet<IReplicationMapping>() ?? World.Client?.TryGet<IReplicationMapping>();
            if (map != null && map.HasPairing(comp))
                foreach (var d in map.GetClientPrefab(comp).Composition.Definitions)
                    if (d is CockpitControllableComponentDefinition cc) { flies = cc.ConsumedInputKinds.Contains(InputKinds.Movement); break; }
        }
        catch { }
        if (flies.HasValue) { lock (_flies) _flies[comp.Guid] = flies.Value; return flies.Value; }
        return !sc.SeatType.Id.Equals(PassengerSeat);   // (no pairing read: the seat's own type, asked again next time)
    }

    /// <summary>Why the grid a Remote Control is on can't be piloted now (short: a HUD line quotes it), or null; its seat
    /// (one that flies the grid, free, on the Remote Control's own grid first).</summary>
    static string WhyNot(Entity block, Entity grid, out Entity seat)
    {
        seat = null;
        if (OrbitalRelay.WhyNotWorking(block) is string off) return off == "not finished or damaged" ? "remote damaged" : $"remote {off}";
        var grids = ShipWarp.Assembly(grid).ToList();
        bool antenna = false, antennaOff = false, passengerOnly = false;
        Entity takenSeat = null; int best = -1;
        var f = _flight;
        foreach (var g in grids)
        {
            foreach (var b in GridNpc.GridBlocks(g))
            {
                if (!antenna && OrbitalRelay.Find<AntennaComponent>(b) != null) { if (OrbitalRelay.Working(b)) antenna = true; else antennaOff = true; }
                var sc = OrbitalRelay.Find<SeatComponent>(b);
                if (sc == null) continue;
                if (!Flies(b, sc)) { passengerOnly = true; continue; }          // (a passenger seat: F to get up, nothing else)
                bool ours = f != null && f.Seat == b && sc.Pilot == f.Player;    // (the player at it by this remote: not taken)
                if (sc.Pilot != null && !ours) { takenSeat ??= b; continue; }
                int score = g == grid ? 1 : 0;                                   // (a seat on the Remote Control's own grid first: not a docked mech's head)
                if (score > best) { best = score; seat = b; }
            }
            if (antenna && best == 1) break;
        }
        if (!antenna) return antennaOff ? "antenna not working" : "no antenna";
        if (seat == null && takenSeat != null) { seat = takenSeat; return "someone is at its seat"; }
        if (seat == null) return passengerOnly ? "only passenger seats" : "no cockpit or seat";
        if (OrbitalRelay.Required && !OrbitalRelay.Covers(block.Data.GetWorldTransform().Position) && !grids.Any(OrbitalRelay.ReachedShips.Contains)) return "out of relay range";
        if (GridNpc.IsAssembling(grid)) return "reassembling";
        return null;
    }

    /// <summary>The player is put at the grid's seat by the game's own seating; where they stood is kept.</summary>
    static void Start(Session server, Entity grid)
    {
        try
        {
            if (_flight != null) { Hud.Post($"{Label}: you are at a grid's seat already: F leaves it and brings you back", Hud.Kind.Warning); return; }
            var pick = Picks.FirstOrDefault(p => p.Grid == grid);
            if (pick == null || pick.Why != null || !Live(grid) || !Live(pick.Seat)) { Hud.Post($"{Label}: that grid can't be piloted now", Hud.Kind.Warning); return; }
            var player = GridNpc.PlayerCharacter(server);
            var seat = OrbitalRelay.Find<SeatComponent>(pick.Seat);
            if (player == null || seat == null) { Hud.Post($"{Label}: '{Hud.Name(pick.Name, 18)}''s seat can't take you", Hud.Kind.Warning); return; }
            if (!seat.CanSeat(player)) { Hud.Post($"{Label}: '{Hud.Name(pick.Name, 18)}''s seat won't take you now (unpowered, damaged, or someone is in it)", Hud.Kind.Warning); return; }
            var f = new Flight { Grid = grid, Block = pick.Block, Seat = pick.Seat, Player = player, Name = pick.Name, Since = Clock, ReturnAt = player.Data.GetWorldTransform() };
            // (standing on a grid, a ship under way say: the spot is kept on that grid, so it is where the grid has got to)
            try
            {
                var at = f.ReturnAt.Position; double best = 3.0 * 3.0;
                foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
                {
                    if (g == null || !Live(g)) continue;
                    if ((g.Data.GetWorldTransform().Position - at).LengthSquared() > 400.0 * 400.0) continue;
                    foreach (var b in GridNpc.GridBlocks(g))
                    {
                        double d2 = (b.Data.GetWorldTransform().Position - at).LengthSquared();
                        if (d2 < best) { best = d2; f.Stood = g; }
                    }
                }
                if (f.Stood != null) f.StoodRel = (RelativeTransform)WorldTransform.GetRelativeTransform(f.ReturnAt, f.Stood.Data.GetWorldTransform());
            }
            catch (Exception e) { ModLog.Error("grid remote: the grid under the player", e); f.Stood = null; }
            // (its own switch on: switched off, a seat takes the player but gives them no controls.)
            SeatOn(pick.Seat, pick.Name);
            _ = seat.TrySetPilotAsync(player);   // (the game's own seating; its outcome is read from the seat's Pilot each tick)
            _flight = f; _busy = true;
            Hud.Post($"{Label}: piloting '{Hud.Name(pick.Name, 18)}' from its seat (F leaves it and brings you back)", Hud.Kind.Done);
            ModLog.Write($"grid remote: the player is taken to '{pick.Name}''s seat ({(OrbitalRelay.Find<SeatComponent>(pick.Seat) is SeatComponent psc ? psc.SeatType.Id.ToString() : "a seat")}, one that flies the grid) from {f.ReturnAt.Position}: the game's own seating gives them its controls, toolbar and camera");
        }
        catch (Exception e) { ModLog.Error("grid remote: taking a grid's seat", e); _flight = null; _busy = false; }
    }

    /// <summary>A seat's own switch turned on, if it is off (the game's seat ignores its pilot's controls while it isn't working).</summary>
    static void SeatOn(Entity seatBlock, string name)
    {
        try
        {
            var pb = OrbitalRelay.Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.PowerableBlockComponent>(seatBlock);
            if (pb == null || pb.Enabled) return;
            pb.Enabled = true;
            ModLog.Write($"grid remote: '{name}''s seat was switched off: switched on, so its controls work");
        }
        catch (Exception e) { ModLog.Error("grid remote: switching its seat on", e); }
    }

    /// <summary>The seat is asked to let the player go; once it has, they are put back where they stood (Fly).</summary>
    static void Leave(Flight f, string why)
    {
        if (f.Returning) return;
        f.Returning = true; f.ReturnAskedAt = Clock; f.Why = why;
        try
        {
            var seat = Live(f.Seat) ? OrbitalRelay.Find<SeatComponent>(f.Seat) : null;
            if (seat != null && seat.Pilot == f.Player) _ = seat.TryClearPilotAsync();
        }
        catch (Exception e) { ModLog.Error("grid remote: leaving the seat", e); }
    }

    /// <summary>The player back where they stood, still.</summary>
    static void Home(Flight f)
    {
        try
        {
            if (!Live(f.Player)) return;
            var to = f.ReturnAt;
            if (f.Stood != null && Live(f.Stood)) { try { to = f.StoodRel * f.Stood.Data.GetWorldTransform(); } catch { } }
            f.Player.Data.SetWorldTransform(to);
            try { if (f.Player.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; f.Player.Data.Set(rb); } } catch { }
        }
        catch (Exception e) { ModLog.Error("grid remote: putting the player back", e); }
    }

    static void End(string why)
    {
        var f = _flight;
        _flight = null; _busy = false;
        if (f == null) return;
        Hud.Post($"{Label}: '{Hud.Name(f.Name, 18)}' let go ({why})", Hud.Kind.Info);
        ModLog.Write($"grid remote: '{f.Name}' is let go ({why}) after {Clock - f.Since:0} s; the player is back where they stood");
    }

    /// <summary>Each tick: the seating seen through; the player left the seat (F), or the grid can no longer be piloted:
    /// they are put back where they stood (Return).</summary>
    static void Fly(Session server)
    {
        var f = _flight;
        if (!Live(f.Player)) { End("you are gone"); return; }
        var seat = Live(f.Seat) ? OrbitalRelay.Find<SeatComponent>(f.Seat) : null;
        bool atSeat = seat != null && seat.Pilot == f.Player;
        if (f.Returning)
        {
            if (atSeat)
            {
                // (the seat still holds them: asked again every 3 s; never put home while it does)
                if (Clock - f.ReturnAskedAt > 3) { f.ReturnAskedAt = Clock; try { _ = seat.TryClearPilotAsync(); } catch { } }
                return;
            }
            Return(f);
            return;
        }
        if (!Live(f.Grid) || seat == null)
        {
            if (atSeat) Leave(f, "the grid or its seat is gone");
            else if (f.Seated) { f.Returning = true; f.Why = "the grid or its seat is gone"; f.ReturnAskedAt = Clock; }
            else End("the grid or its seat is gone");   // (never seated: they haven't moved)
            return;
        }
        if (!f.Seated)
        {
            if (atSeat) { f.Seated = true; SeatOn(f.Seat, f.Name); ModLog.Write($"grid remote: the player is at '{f.Name}''s seat"); return; }
            if (Clock - f.Since > 15) End("its seat didn't take you");   // (never seated: they haven't moved)
            return;
        }
        if (!atSeat) { f.Returning = true; f.Why = "you left its seat"; f.ReturnAskedAt = Clock; return; }
        if (++f.Checked % 120 == 0)   // (every two seconds: the walk over its blocks is kept rare)
        {
            string why = Live(f.Block) ? WhyNot(f.Block, f.Grid, out _) : "its Remote Control is gone";
            if (why != null && why != "someone is at its seat") Leave(f, why);
        }
    }

    /// <summary>The seat has let them go: the game's own unseating puts them beside the seat first (a job a moment after),
    /// then they are put home, a few ticks over so nothing of the game's moves them back, and the flight ends.</summary>
    static void Return(Flight f)
    {
        if (f.ClearedAt < 0) { f.ClearedAt = Clock; return; }
        if (Clock - f.ClearedAt < 0.3) return;
        Home(f);
        if (++f.Homed < 12) return;
        End(f.Why);
    }

    static bool Live(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }
}

/// <summary>The remote's left click: picks the grid, then pilots it (each a harmless round).</summary>
[Feature(Features.RemoteControl)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "PrimaryAction")]
static class GridRemoteLeftClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!GridRemote.IsRemote(__instance)) return true;
            if (!value) return true;   // (let go: the game stops shooting)
            return activation == ControlActivation.Start && GridRemote.Click();
        }
        catch (Exception e) { ModLog.Error("grid remote: left click", e); return false; }
    }
}

/// <summary>The remote's right click: the next grid (no aiming down its sights).</summary>
[Feature(Features.RemoteControl)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "SecondaryAction")]
static class GridRemoteRightClickPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!GridRemote.IsRemote(__instance)) return true;
            if (value && activation == ControlActivation.Start) GridRemote.Next();
            return false;
        }
        catch (Exception e) { ModLog.Error("grid remote: right click", e); return true; }
    }
}

/// <summary>The remote's reload key: the list.</summary>
[Feature(Features.RemoteControl)]
[HarmonyPatch(typeof(GunToolInputHandlerComponent), "ReloadAction")]
static class GridRemoteReloadPatch
{
    static bool Prefix(GunToolInputHandlerComponent __instance, bool value, ControlActivation activation)
    {
        try
        {
            if (!GridRemote.IsRemote(__instance)) return true;
            if (value && activation == ControlActivation.Start) GridRemote.List();
            return false;
        }
        catch (Exception e) { ModLog.Error("grid remote: R", e); return true; }
    }
}
