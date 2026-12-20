using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A hostile body's guns reload as any gun does, and need no ammo in its cargo. The game starts a weapon block's reload
/// only when its own inventory (or one its conveyors reach) holds one of its ammo items; an NPC's weapon then gets a
/// whole load for it. So each weapon block on a hostile body (arms, torso, legs, turrets; any weapon's own ammo, a
/// mod's too) is kept stocked with one such item: it fires its magazine, reloads for its reload time, and fires again,
/// for as long as it stands. (The game's unlimited-ammo flag, set here for a day, skipped the reload altogether: it is
/// taken off again.) The player's own bodies keep what their blueprint holds.
/// </summary>
public static partial class GridNpc
{
    static HarmonyLib.AccessTools.FieldRef<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition> _weaponDefRef;
    static HarmonyLib.AccessTools.FieldRef<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition> WeaponDef =>
        _weaponDefRef ??= HarmonyLib.AccessTools.FieldRefAccess<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition>("_definition");
    static bool _ammoErrLogged, _ammoStockLogged;

    sealed partial class Body { public double AmmoStockedAt = -100; }

    /// <summary>A hostile body's weapons: each one with none of its ammo in its own inventory gets `count` of it. How
    /// many were given some.</summary>
    static int StockAmmo(Body b, int count)
    {
        int stocked = 0;
        for (int i = 0; i < b.Grids.Length; i++)
        {
            if (b.Detached != null && b.Detached[i]) continue;
            if (!Live(b.Grids[i])) continue;
            foreach (var blk in BlocksOf(b.Grids[i]))
            {
                try
                {
                    var w = Find<ProjectileWeaponBaseComponent>(blk);
                    if (w == null || IsGravityGun(blk)) continue;
                    var def = WeaponDef(w);
                    if (def == null || def.AmmoTypes.Length == 0) continue;
                    // (the unlimited-ammo flag from before: off, it counts its rounds and reloads)
                    var e = w.Entity;
                    if (e != null && e.Data.TryGet<ProjectileWeaponBaseComponent.ProjectileWeaponData>(out var data) && data.HasUnlimitedAmmo)
                    {
                        data.HasUnlimitedAmmo = false;
                        e.Data.Set(data);
                    }
                    bool has = false;
                    foreach (var inv in BlockFill.AllComponents<InventoryComponent>(blk))
                    {
                        foreach (var item in def.AmmoTypes)
                            if (item != null && inv.HasItem(item)) { has = true; break; }
                        if (has) break;
                    }
                    if (has) continue;
                    foreach (var item in def.AmmoTypes)
                        if (item != null && BlockFill.Fill(blk, item.Guid, count, quiet: true) > 0) { stocked++; break; }
                }
                catch (Exception ex) { if (!_ammoErrLogged) { _ammoErrLogged = true; ModLog.Error("grid npcs: stocking a hostile body's guns", ex); } }
            }
        }
        return stocked;
    }

    /// <summary>Each second: a hostile body's guns kept stocked (one that has just used its last item up gets the next).</summary>
    static void StockAmmoTick(Body b, double now)
    {
        if (!b.Armed || now - b.AmmoStockedAt < 1.0) return;
        b.AmmoStockedAt = now;
        int n = StockAmmo(b, 1);
        if (n > 0 && !_ammoStockLogged) { _ammoStockLogged = true; ModLog.Write($"grid npcs: a hostile '{b.Design.Name}''s gun had used its ammo up: stocked again ({n} weapon(s)); it reloads as any gun does, with nothing in its cargo"); }
    }
}
