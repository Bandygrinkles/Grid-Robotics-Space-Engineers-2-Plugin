using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Stocking blocks with the game's own items: ammo for a turret (the grid NPCs' weapons), and finding a block's components
/// (the orbital guns' rounds). Batteries are never topped up (a blueprint's batteries keep the charge they spawn with).
/// </summary>
public static class BlockFill
{
    /// <summary>The game's items: the Gatling ammo box, the rocket.</summary>
    internal static readonly Guid AmmoItem = new("a74caed5-d6ff-4b3d-9c6b-2f55bfb16c31");
    internal static readonly Guid RocketItem = new("248b2687-a9c6-4806-8c55-d0fe4ba65784");   // (AmmoRocket: rocket launchers' and turrets')

    static bool _loggedFill;

    /// <summary>Puts count of an item into the block's inventories (the first that takes it). Returns how many went in.
    /// quiet: none taking it is expected (trying which ammo a weapon takes), so it isn't logged.</summary>
    internal static int Fill(Entity block, Guid itemId, int count, bool quiet = false)
    {
        if (block == null || count <= 0) return 0;
        try
        {
            if (!Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance.TryGetDefinition<ItemDefinition>(itemId, out var item)) return 0;
            int seen = 0;
            foreach (var inv in AllComponents<InventoryComponent>(block))
            {
                seen++;
                var added = inv.AddItem(new ItemStack(item, count));
                if (added > FixedPoint.Zero) return (int)(float)added;
            }
            if (!quiet && !_loggedFill) { _loggedFill = true; ModLog.Write($"block inventory: {seen} inventories on {block}, none took {item}"); }
        }
        catch (Exception e) { ModLog.Error("block inventory", e); }
        return 0;
    }

    /// <summary>Every component of a kind on an entity and its children (tagged or not), a few levels down.</summary>
    internal static IEnumerable<T> AllComponents<T>(Entity e, int depth = 0) where T : Keen.VRage.DCS.Components.Component
    {
        if (e == null || depth > 4) yield break;
        if (!e.Components.IsDefault) foreach (var c in e.Components) if (c is T t) yield return t;   // every one, tagged or not
        var kids = e.TryGet<HierarchyComponent>()?.Children;
        if (kids != null) foreach (var k in kids.ToList()) foreach (var c in AllComponents<T>(k, depth + 1)) yield return c;
    }
}
