using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Throwables;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// The orbital beacons as thrown items. Each listed orbital's beacon is a copy of the game's flashbang
/// (tools/orbitals/make_beacon_throwables.py): held, aimed and thrown by the game's own throwing, with no flash or bang.
/// Here, on the server: a thrown beacon plays its call's sound; when its fuse runs out (5 s) the game removes it and its
/// orbital arrives where it was (Orbitals.ArriveAt), or, when the call can't be made then (OrbitalItems.WhyNot: no Orbital
/// Relay in range, no turret in its Salvo Group, ...), the HUD says why. It is always thrown.
/// </summary>
public static class BeaconThrowables
{
    static Dictionary<Guid, OrbitalsRow> _byItem;

    /// <summary>The throwable beacon's item id, as make_beacon_throwables.py gives it (stable_id("beacon-throwable:<id>:item")).</summary>
    public static Guid ItemId(string orbitalId) => new(MD5.HashData(Encoding.UTF8.GetBytes($"RoboMod:beacon-throwable:{orbitalId}:item")));

    /// <summary>The orbital whose throwable beacon this item is, or null.</summary>
    public static OrbitalsRow Of(ItemDefinition item)
    {
        if (item == null) return null;
        _byItem ??= Data.Orbitals.ToDictionary(s => ItemId(s.Id));
        return _byItem.TryGetValue(item.Guid, out var s) ? s : null;
    }

    static FieldInfo _tool;

    /// <summary>The item a throwable tool is about to throw (its holder's current tool item).</summary>
    internal static ItemDefinition HeldItem(ThrowableToolComponent tool)
    {
        _tool ??= AccessTools.Field(typeof(ThrowableToolComponent), "_tool");
        var t = _tool?.GetValue(tool) as ToolComponent;
        return t?.Holder?.TryGet<ToolsComponent>()?.CurrentToolItem;
    }

    /// <summary>Server: a thrown beacon's fuse ran out where it lies: its orbital arrives there (the client's next frame), or
    /// the HUD says why it can't.</summary>
    internal static void WentOff(Entity thrown)
    {
        var s = Of(thrown?.TryGet<FloatingObjectComponent>()?.ItemType);
        if (s == null) return;
        var at = thrown.Data.GetWorldTransform().Position;
        var why = OrbitalItems.WhyNot(s);
        if (why != null)
        {
            ModLog.Write($"beacon went off with no call: {s.Item}: {why}");
            Hud.Post(why, OrbitalRelay.InRange ? Hud.Kind.Warning : Hud.Kind.RelayLost);
            return;
        }
        ModLog.Write($"beacon went off: {s.Item} at {at}");
        RoboBrain.ClientLater(() => Orbitals.ArriveAt(s, at));
    }
}

/// <summary>A throwable tool letting go (server): a beacon plays its call's sound. (Never stops the throw.)</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(ThrowableToolComponent), "Throw")]
static class BeaconThrowPatch
{
    static void Prefix(ThrowableToolComponent __instance, out OrbitalsRow __state)
    {
        __state = null;
        try { __state = BeaconThrowables.Of(BeaconThrowables.HeldItem(__instance)); }
        catch (Exception e) { ModLog.Error("beacon throw", e); }
    }

    static void Postfix(OrbitalsRow __state)
    {
        if (__state == null) return;
        var s = __state;
        ModLog.Write($"beacon thrown: {s.Item}");
        RoboBrain.ClientLater(() => Audio.Play(s.SoundCall));
    }
}

/// <summary>A thrown item's fuse running out (server, before the game removes it): a beacon's orbital arrives there.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(ThrowableFuseComponent), "GoOff")]
static class BeaconWentOffPatch
{
    static void Prefix(ThrowableFuseComponent __instance)
    {
        try { BeaconThrowables.WentOff(__instance.Entity); }
        catch (Exception e) { ModLog.Error("beacon went off", e); }
    }
}
