using System;
using System.Collections.Generic;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK: parts of the copy set into each other. A part about to go onto the physics inside another part of the copy (its
/// blocks' boxes in theirs, the blocks about the joint between them left out) goes onto the ghost layer first: it meets the
/// floor and the blocks on it, never the copy, so nothing is thrown. Once it is clear of the rest it goes back to its own
/// layer and meets them again. A drag into another part is untouched: the physics stops it there, as before.
/// </summary>
public static partial class GridNpc
{
    sealed partial class GkCopy
    {
        public bool[] Ghosted;     // the parts passing through the copy (set into another part as they went onto the physics)
        public bool ClashLogged;
    }

    const float ClashDepth = 0.02f;   // m: deeper than this into another part is a clash

    /// <summary>Part i, about to go onto the physics: set into another part of the copy, it goes onto the ghost layer first.</summary>
    static void GkClashGhost(GkCopy c, int i)
    {
        try
        {
            if (c.Grids == null || c.EditorParts == null || i < 0 || i >= c.Grids.Length || GkFixed(c, i)) return;   // (docked: on the ghost layer already)
            if (c.Ghosted != null && i < c.Ghosted.Length && c.Ghosted[i]) return;
            if (c.Grids.Length > 64) return;   // (a copy of very many parts: not looked at)
            if (c.SwimBoxes == null || c.SwimBoxes.Length != c.Grids.Length) GkSwimBoxes(c);
            float pen = SwimPenAll(c, i, GkEditorPose(c, i), false, ClashDepth, skipDocked: true);
            if (pen <= ClashDepth) return;
            var server = World.Server;
            if (server == null) return;
            ToGhostLayer(server, c.Grids[i]);
            c.Ghosted ??= new bool[c.Grids.Length];
            c.Ghosted[i] = true;
            if (!c.ClashLogged)
            {
                c.ClashLogged = true;
                ModLog.Write($"rig editor (GK): '{c.Name}''s {Role(c.EditorParts[i])} is set into another part of it: it passes through the copy (meeting the floor) until it is clear of it, so the physics doesn't throw the two apart");
            }
        }
        catch (Exception e) { if (!_clashErrLogged) { _clashErrLogged = true; ModLog.Error("rig editor (GK): a part set into another", e); } }
    }

    /// <summary>Six times a second: each part passing through the copy that is clear of the rest now goes back to its own layer.</summary>
    static void GkClashTick(GkCopy c)
    {
        if (c.Ghosted == null || c.Tick % 10 != 5) return;
        try
        {
            for (int i = 0; i < c.Ghosted.Length && i < c.Grids.Length; i++)
            {
                if (!c.Ghosted[i]) continue;
                var g = c.Grids[i];
                if (g == null || !Live(g)) { c.Ghosted[i] = false; continue; }
                if (SwimPenAll(c, i, GkEditorPose(c, i), false, ClashDepth, skipDocked: true) > ClashDepth) continue;
                ToOwnLayer(g);
                c.Ghosted[i] = false;
            }
        }
        catch (Exception e) { if (!_clashErrLogged) { _clashErrLogged = true; ModLog.Error("rig editor (GK): a part clear of the rest again", e); } }
    }
    static bool _clashErrLogged;
}
