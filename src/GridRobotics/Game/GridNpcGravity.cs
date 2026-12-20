using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Gravity Wave Gun won't take a grid mech's body while it is powered. The gun's scripts ask GravityLink.Refuses
/// (tools/gravity_patches.py) about each grid jointed to the one shot; the answer comes from a copy of the bodies' grids
/// taken on the plugin's tick (the gun runs on its own thread).
/// </summary>
public static partial class GridNpc
{
    static volatile HashSet<Entity> _bodyGridsShared = new();
    static bool _gravityHooked;

    static void ShareBodiesWithGravityGun()
    {
        if (_frame % 10 == 0) _bodyGridsShared = new HashSet<Entity>(BodyGrids);
        if (_gravityHooked) return;
        _gravityHooked = true;
        if (!Features.On(Features.GravityWaves)) return;
        try { HookGravityGun(); ModLog.Write("grid npcs: the Gravity Wave Gun won't take a body while it is powered on"); }
        catch (Exception e) { ModLog.Error("grid npcs: telling the Gravity Wave Gun about bodies", e); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]   // (the gun's assembly is touched only with its feature on)
    static void HookGravityGun() =>
        GridRobotics.Gravity.GravityLink.Refuses = e => e != null && _bodyGridsShared.Contains(e)
            ? "it is a grid mech's body (powered down it is an ordinary grid again)" : null;
}
