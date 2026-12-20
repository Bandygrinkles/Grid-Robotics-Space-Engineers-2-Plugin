using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.Characters.Consumables;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// The orbital beacon items (Mod SDK content, tools/orbitals/make_orbital_items.py): one per orbital (orbitals sheet,
/// item column), made at the Gearforge, a consumable the game keeps in the engineer's consumables inventory and puts on
/// the hotbar. Using one (the game's consumables tool: the use key with the beacon selected on the hotbar, or using it
/// from the inventory screen) throws that orbital's beacon where the engineer looks (RoboBrain.ThrowBeacon), and the
/// game uses it up: its count, its cooldown (the orbital's, shown on its hotbar tile) and its "none left" hint are the
/// game's own. A call that can't be made (no Orbital Relay in range, no turret in its Salvo Group on the relay's ship)
/// isn't made: the beacon is kept and the game's HUD says why. (Single player: the engineer using it is the player.)
/// </summary>
public static class OrbitalItems
{
    static Dictionary<Guid, OrbitalsRow> _byItem;

    /// <summary>The orbital whose beacon item this is, or null (any other consumable).</summary>
    public static OrbitalsRow Of(ConsumableDefinition item)
    {
        if (item == null) return null;
        _byItem ??= Data.Orbitals.ToDictionary(s => ItemId(s.Id));
        return _byItem.TryGetValue(item.Guid, out var s) ? s : null;
    }

    /// <summary>An orbital's beacon item's id, as the item generator gives it (rmtools.stable_id).</summary>
    public static Guid ItemId(string orbitalId) => StableId($"orbital-item:{orbitalId}:item");

    /// <summary>.NET's Guid of MD5("RoboMod:" + s): the mod's fixed ids (tools/rmtools.py stable_id).</summary>
    static Guid StableId(string s) => new(MD5.HashData(Encoding.UTF8.GetBytes("RoboMod:" + s)));

    /// <summary>Why this call can't be made now, or null when it can: as the HUD shows it (short: a notice is one line;
    /// a second sentence is a second notice). (What it reads is the Orbital Relay's last check, twice a second on the
    /// server.)</summary>
    public static string WhyNot(OrbitalsRow s)
    {
        if (!OrbitalRelay.InRange)
            return OrbitalRelay.Why == OrbitalRelay.NoRelay
                ? "No Orbital Relay in range. Name a large antenna Orbital Relay"
                : $"Orbital Relay: {OrbitalRelay.Why}";
        if (!RoboBrain.Available(s))
            return s.Effect switch
            {
                "salvo" => $"No turrets in Salvo Group {s.Group} on the relay ship",
                "planet_buster" => "No turrets in Salvo Groups 1-3 on the relay ship",
                "teleport" => "No working Teleporter on a relay ship",
                "warp" => OrbitalRelay.PadProblem ?? "No Turret Teleporter with a turret on it",
                "ship_warp" => ShipWarp.WhyNot(s.Group) ?? "Not available",
                _ => "Not available",
            };
        if (s.Effect == "warp" && TurretWarp.InFlight >= OrbitalRelay.TurretPads) return "Every turret is already warping";
        if (s.Effect == "teleport")
        {
            if (Teleporter.Busy) return "A teleport is already triangulating";
            if (World.PlayerSeated) return "Leave your seat first";
        }
        return null;
    }

    /// <summary>Server: may this consumable be used? Not an orbital's beacon: as the game decides. A beacon whose call
    /// can't be made: no, and the HUD says why (the beacon is kept).</summary>
    internal static bool MayUse(ConsumableDefinition item)
    {
        var s = Of(item);
        if (s == null) return true;
        if (!Hooked)
        {
            ModLog.Write($"orbital item: {s.Item} kept: Grid Robotics couldn't hook the game's consumables");
            Hud.Post("Can't call: Grid Robotics error (see gridrobotics.log)", Hud.Kind.Error);
            return false;
        }
        var why = WhyNot(s);
        if (why == null) return true;
        ModLog.Write($"orbital item: {s.Item} kept: {why}");
        Hud.Post(why, OrbitalRelay.InRange ? Hud.Kind.Warning : Hud.Kind.RelayLost);
        return false;
    }

    static bool? _hooked;

    /// <summary>Is the game's "consumable used" step hooked (BeaconUsedPatch)? If Harmony couldn't patch it, a beacon
    /// would be used up with nothing thrown: then none can be used at all (kept, and the HUD says so).</summary>
    static bool Hooked => _hooked ??= CheckHooked();

    static bool CheckHooked()
    {
        var m = AccessTools.Method(typeof(CharacterConsumablesComponent), "TryApplyConsumable");
        var info = m == null ? null : Harmony.GetPatchInfo(m);
        bool ok = info != null && info.Postfixes.Any(p => p.PatchMethod.DeclaringType == typeof(BeaconUsedPatch));
        ModLog.Write(ok ? "orbital items: the game's consumable use is hooked"
                        : "orbital items: the game's consumable use (TryApplyConsumable) isn't hooked: beacon items can't be used");
        return ok;
    }

    static bool _reported;

    /// <summary>Server, once a world: which beacon items the game has loaded (the mod's game content).</summary>
    internal static void ServerTick()
    {
        if (_reported) return;
        _reported = true;
        try
        {
            var defs = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;
            // (the throwable beacons: BeaconThrowables; the old consumable ones are gone from the content)
            var found = Data.Orbitals.Where(s => defs.TryGetDefinition(BeaconThrowables.ItemId(s.Id), out Keen.Game2.Simulation.WorldObjects.Items.ItemDefinition d) && d != null)
                                     .Select(s => s.Item).ToList();
            ModLog.Write($"orbital items: {found.Count} throwable beacon(s) in the game" +
                         (found.Count == 0 ? " (the mod's game content missing?)" : $" ({string.Join(", ", found)})"));
            _ = Hooked;
        }
        catch (Exception e) { ModLog.Error("orbital items: reading them", e); }
    }

    /// <summary>The world closed: report again on the next.</summary>
    internal static void Clear() => _reported = false;

    /// <summary>Server: the game has used one up (taken from the inventory, its cooldown started): its beacon is thrown,
    /// on the client's next frame.</summary>
    internal static void Used(ConsumableDefinition item)
    {
        var s = Of(item);
        if (s == null) return;
        ModLog.Write($"orbital item used: {s.Item}");
        RoboBrain.ClientLater(() => RoboBrain.ThrowBeacon(s));
    }
}

/// <summary>Using a consumable from the hotbar (the consumables tool), or the game using one by its kind.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(CharacterConsumablesComponent), nameof(CharacterConsumablesComponent.TryUseConsumableByDefinition))]
static class UseBeaconPatch
{
    static bool Prefix(ConsumableDefinition consumable, ref ConsumableStatus __result)
    {
        try
        {
            if (OrbitalItems.MayUse(consumable)) return true;
            __result = ConsumableStatus.MissingItem;   // (not used: the caller only checks for Ready)
            return false;
        }
        catch (Exception e) { ModLog.Error("orbital item: use", e); return true; }
    }
}

/// <summary>Using a consumable from the inventory screen (by its place in the consumables inventory).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(CharacterConsumablesComponent), nameof(CharacterConsumablesComponent.TryUseConsumableAtTileIndex))]
static class UseBeaconAtTilePatch
{
    static bool Prefix(CharacterConsumablesComponent __instance, int tileIndex, ref ConsumableStatus __result)
    {
        try
        {
            var item = __instance.ConsumablesInventory?.GetItemDefinition(tileIndex) as ConsumableDefinition;
            if (OrbitalItems.MayUse(item)) return true;
            __result = ConsumableStatus.MissingItem;
            return false;
        }
        catch (Exception e) { ModLog.Error("orbital item: use from the inventory", e); return true; }
    }
}

/// <summary>The game has taken one from the inventory and applied it (both ways of using one end here).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.OrbitalApi)]
[HarmonyPatch(typeof(CharacterConsumablesComponent), "TryApplyConsumable")]
static class BeaconUsedPatch
{
    static void Postfix(ConsumableDefinition consumable, ConsumableStatus __result)
    {
        try { if (__result == ConsumableStatus.Ready) OrbitalItems.Used(consumable); }
        catch (Exception e) { ModLog.Error("orbital item: used", e); }
    }
}
