using System;
using System.Collections.Generic;
using Keen.Game2.Simulation.GameSystems.PCU;
using Keen.Game2.Simulation.GameSystems.TrashRemoval;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The grid NPCs' bodies and the game's PCU trash removal (GridPCUTrashRemovalSessionComponent). A body's grids belong
/// to its NPC, so they count towards the game's limit for NPC-owned grids (200,000 PCU, TrashRemovalConfiguration;
/// a body is some 37,000 across its grids). Past it, the game deletes NPC grids, smallest first, until they are under
/// 150,000: a few bodies and the world's own stations crossed it, and it took a newly stood-up body (its NPC left
/// without one), parts of others and the world's stations with it. So:
/// - every body's grids are pinned (the game's own IGridPinning: "required for gameplay"), so it never takes them, and
/// - the bodies don't count towards the limit: when the NPC-owned grids are under it without them, the game's cleanup
///   doesn't run (BodyPcuTrashPatch). Past it even without them, it runs as the game has it (and can't take a body).
/// A powered-down body is the player's (its grids unpinned): it counts as theirs, as any grid they own.
/// </summary>
public static partial class GridNpc
{
    static readonly Dictionary<Entity, IDisposable> Pins = new();   // simulation thread
    static bool _pinLogged;
    /// <summary>The bodies' PCU (their grids'), as the game counts it (simulation thread writes, the trash job reads).</summary>
    internal static volatile int BodiesPcu;

    /// <summary>Server: a body's grids pinned against the game's trash removal.</summary>
    static void Pin(Session server, IEnumerable<Entity> grids)
    {
        var pinning = server.TryGet<IGridPinning>();
        if (pinning == null)
        {
            if (!_pinLogged) { _pinLogged = true; ModLog.Write("grid npcs: the game's grid pinning isn't there: its trash removal could take a body"); }
            return;
        }
        int n = 0;
        foreach (var g in grids)
        {
            if (g == null || Pins.ContainsKey(g)) continue;
            var cg = g.TryGet<CubeGridComponent>();
            if (cg == null) continue;
            try { Pins[g] = pinning.Pin(cg); n++; }
            catch (Exception e) { if (!_pinLogged) { _pinLogged = true; ModLog.Error("grid npcs: pinning a body grid", e); } }
        }
        if (n > 0 && !_pinLogged) { _pinLogged = true; ModLog.Write($"grid npcs: a body's grids are pinned ({n}): the game's trash removal never takes them, and they don't count towards its NPC grid limit"); }
    }

    /// <summary>Server: a grid unpinned (it is the player's now, or going).</summary>
    static void Unpin(Entity g)
    {
        if (g != null && Pins.Remove(g, out var pin)) try { pin.Dispose(); } catch { }
    }

    /// <summary>Server, now and then: the bodies' PCU, for BodyPcuTrashPatch.</summary>
    static void CountBodiesPcu()
    {
        int sum = 0;
        foreach (var b in Bodies)
        {
            if (b.KeepGrids || b.Grids == null) continue;
            foreach (var g in b.Grids)
            {
                if (!Live(g)) continue;
                try { var cg = g.TryGet<CubeGridComponent>(); if (cg != null) sum += PCUExtensions.GetPCU(cg); } catch { }
            }
        }
        BodiesPcu = sum;
    }
}

/// <summary>
/// The game's PCU trash removal leaves the grid NPCs' bodies out of its count: when the NPC-owned grids are under its
/// limit without them, it doesn't run (the bodies, pinned, it could never take anyway; without this it took the world's
/// stations and other NPC grids in their place). Every other case is the game's own.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(GridPCUTrashRemovalSessionComponent), "GridTrashRemoval")]
static class BodyPcuTrashPatch
{
    static long _loggedAt = -1;

    static bool Prefix(TrashRemovalJobContext context)
    {
        try
        {
            int bodies = GridNpc.BodiesPcu;
            if (bodies <= 0 || context?.Settings == null || !context.Settings.Enable) return true;
            var pcu = World.Server?.TryGet<IPCU>();
            if (pcu == null) return true;
            var s = context.Settings;
            bool playerOver = pcu.PlayerPCU >= s.PlayerGridPCU.ExecuteCleanupLimit;
            bool npcOver = pcu.NonPlayerPCU >= s.NonPlayerGridPCU.ExecuteCleanupLimit;
            if (!npcOver || playerOver) return true;                                         // (not ours to change)
            if (pcu.NonPlayerPCU - bodies >= s.NonPlayerGridPCU.ExecuteCleanupLimit) return true;   // over even without the bodies
            long now = Environment.TickCount64;
            if (_loggedAt < 0 || now - _loggedAt > 60000)
            {
                _loggedAt = now;
                ModLog.Write($"grid npcs: the game's trash removal would clean NPC grids ({pcu.NonPlayerPCU} PCU, its limit {s.NonPlayerGridPCU.ExecuteCleanupLimit}), " +
                             $"but {bodies} of it is the grid NPCs' bodies: without them it's under, so it doesn't run");
            }
            return false;
        }
        catch { return true; }
    }
}
