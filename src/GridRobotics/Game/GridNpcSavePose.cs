using System;
using System.Collections.Generic;
using HarmonyLib;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A body is saved standing as it was built. A walking body's grids are where the mod poses them, its limbs swung about
/// the walk's own axes, not only its hinges' (the log: joints 0.4 m apart and 39 deg off their axes as a save came back),
/// and the world was saved so: a load had to put it back together from that. Now, the moment the game takes the world's
/// entities for a save, every body's grids are set where they stand as built (each part's place in its design, at the
/// body's own place in the world), and put back where they were once they are taken: what is saved is the body whole, its
/// joints shut, as a fresh paste is.
/// </summary>
public static partial class GridNpc
{
    static int _serverThread = -1;   // the simulation's own thread (its tick: ServerUpdate)
    static bool _savePoseLogged, _saveThreadLogged, _saveFlyLogged;

    /// <summary>The world about to be taken for a save: every ready body's grids set where they stand as built. Returns
    /// where they were (put back by SavePoseEnd); null: nothing moved.</summary>
    internal static List<(Entity Grid, WorldTransform At)> SavePoseBegin()
    {
        if (Bodies.Count == 0 && Assemblies.Count == 0) return null;
        if (Environment.CurrentManagedThreadId != _serverThread)
        {
            // (only on the simulation's thread, where the bodies are moved every tick; elsewhere nothing is touched and a
            // load puts it together as before)
            if (!_saveThreadLogged) { _saveThreadLogged = true; ModLog.Write("grid npcs: a save was taken off the simulation's thread: its bodies are saved as they stand"); }
            return null;
        }
        var held = new List<(Entity, WorldTransform)>();
        int bodies = 0;
        foreach (var b in Bodies)
        {
            if (!b.Ready || b.Released || b.Grids == null || b.RestM == null || b.RestM.Length != b.Grids.Length) continue;
            bool any = false;
            for (int i = 0; i < b.Grids.Length; i++)
            {
                var g = b.Grids[i];
                if (g == null || !Live(g) || (b.Detached != null && i < b.Detached.Length && b.Detached[i])) continue;
                var to = RigRel(b.RestM[i]) * b.LastAt;
                if (!double.IsFinite(to.Position.X) || !double.IsFinite(to.Position.Y) || !double.IsFinite(to.Position.Z) || !float.IsFinite(to.Orientation.W)) continue;
                held.Add((g, g.Data.GetWorldTransform()));
                g.Data.SetWorldTransform(in to);
                any = true;
            }
            if (any) bodies++;
        }
        // a body flying together (switched on, pasted, coming out of or going into a warp portal): its grids saved where
        // they will stand (a portal's parts wait 400 m under it; saved so, a load had them there)
        int flying = 0;
        foreach (var a in Assemblies)
        {
            if (a.Grids == null || a.To == null) continue;
            for (int i = 0; i < a.Grids.Count && i < a.To.Length; i++)
            {
                var g = a.Grids[i];
                if (g == null || !Live(g)) continue;
                var to = a.To[i];
                if (!double.IsFinite(to.Position.X) || !double.IsFinite(to.Position.Y) || !double.IsFinite(to.Position.Z)) continue;
                held.Add((g, g.Data.GetWorldTransform()));
                g.Data.SetWorldTransform(in to);
                flying++;
            }
        }
        if (flying > 0 && !_saveFlyLogged) { _saveFlyLogged = true; ModLog.Write($"grid npcs: the world is saved with a body flying together: its {flying} grid(s) set where they will stand for the save, then put back"); }
        if (bodies > 0 && !_savePoseLogged)
        {
            _savePoseLogged = true;
            ModLog.Write($"grid npcs: the world is saved with its {bodies} body/bodies standing as built ({held.Count} grid(s) set in their designs' places for the save, then put back)");
        }
        return held.Count > 0 ? held : null;
    }

    /// <summary>The save has taken them: each grid back where it was.</summary>
    internal static void SavePoseEnd(List<(Entity Grid, WorldTransform At)> held)
    {
        if (held == null) return;
        foreach (var (g, at) in held)
        {
            try { if (Live(g)) { var w = at; g.Data.SetWorldTransform(in w); } }
            catch { }
        }
        held.Clear();
    }
}

/// <summary>The game takes the world's entities for a save (WorldSessionComponent.Serialize, on the simulation's thread,
/// before the files are written in parallel): bodies stand as built for it.</summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch(typeof(Keen.Game2.Game.SessionComponents.WorldSessionComponent), nameof(Keen.Game2.Game.SessionComponents.WorldSessionComponent.Serialize))]
static class BodySavePosePatch
{
    static void Prefix(out List<(Entity Grid, WorldTransform At)> __state)
    {
        __state = null;
        try { __state = GridNpc.SavePoseBegin(); }
        catch (Exception e) { ModLog.Error("grid npcs: standing bodies as built for a save", e); }
        try { GridNpc.SaveBladesBegin(); }
        catch (Exception e) { ModLog.Error("grid npcs: switching swung Energy Blades off for a save", e); }
    }

    static Exception Finalizer(Exception __exception, List<(Entity Grid, WorldTransform At)> __state)
    {
        try { GridNpc.SavePoseEnd(__state); }
        catch (Exception e) { ModLog.Error("grid npcs: putting bodies back after a save", e); }
        try { GridNpc.SaveBladesEnd(); }
        catch (Exception e) { ModLog.Error("grid npcs: switching swung Energy Blades back on after a save", e); }
        return __exception;
    }
}
