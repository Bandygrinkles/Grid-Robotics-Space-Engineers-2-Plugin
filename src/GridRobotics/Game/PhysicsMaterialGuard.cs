using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Definitions;
using Keen.VRage.Physics.Materials;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A body whose physics material isn't one of the game's material definitions crashed the game twice: an explosion or
/// a contact asks for the material's definition, gets none (the server asserts "Material must be registered as a
/// definition"), and the client's collision effects crash on it (CollisionEffectsComponent.OnContactDataReceived, a
/// null key). Every mod collider already uses 0.5/0.5/0. In game it was material #0, unnamed, 0.5/0.5/0: the physics
/// engine's default, on a body made without a material. Such a material is now given the game's grid material, and
/// logged once.
/// </summary>
[HarmonyPatch(typeof(PhysicsMaterialPostProcessor), nameof(PhysicsMaterialPostProcessor.GetMaterialDefinition))]
static class PhysicsMaterialGuard
{
    static readonly AccessTools.FieldRef<PhysicsMaterialPostProcessor, Dictionary<MaterialId, PhysicsMaterialDefinition>> Map =
        AccessTools.FieldRefAccess<PhysicsMaterialPostProcessor, Dictionary<MaterialId, PhysicsMaterialDefinition>>("_materialDefinitions");
    static readonly PropertyInfo ContextProp = AccessTools.Property(typeof(DefinitionPostProcessor), "Context");
    static readonly HashSet<MaterialId> Logged = new();
    static readonly object Gate = new();
    static readonly Guid GridMaterial = new("2cd1ac9d-c356-44ab-bd8c-156fc04df396");   // (Vanilla GridPhysicsMaterialDefinition)

    static PhysicsMaterialPostProcessor _pp;
    static volatile bool _scan;
    static int _scans;

    /// <summary>
    /// The server's frame after an unknown material turned up: which grids' bodies carry one (both times a grid mech
    /// had just powered down). Three scans a session at most.
    /// </summary>
    public static void ServerTick(Keen.VRage.Core.Game.Systems.Session s)
    {
        if (!_scan) return;
        _scan = false;
        _scans++;
        try
        {
            var physics = s.TryGet<IPhysics>();
            var map = _pp == null ? null : Map(_pp);
            if (physics == null || map == null) return;
            HashSet<MaterialId> logged;
            lock (Gate) logged = new HashSet<MaterialId>(Logged);
            var found = new List<string>();
            int seen = 0;
            foreach (var g in s.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>())
            {
                MaterialId m;
                try { m = physics.GetBodyMaterial(g.DEntity); } catch { continue; }
                seen++;
                if (map.ContainsKey(m) && !logged.Contains(m)) continue;   // (unknown: never registered, or one this guard mapped)
                string name = g.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>()?.DisplayName.ToString() ?? "?";
                bool simulated = g.Data.Has<Keen.VRage.Core.Game.Data.IsSimulated>();
                string layer = physics.TryGetEntityLayer(g.DEntity, out var l) ? l.ToString() : "?";
                found.Add($"'{name}' #{m} ({(GridNpc.IsBodyGrid(g) ? "a grid mech's body, " : "")}{(simulated ? "simulated" : "not simulated")}, layer {layer})");
            }
            ModLog.Write($"physics materials: {found.Count} of {seen} grid bodies carry an unknown material" +
                         (found.Count > 0 ? ": " + string.Join(", ", found.Take(12)) : " (so it is on something else: a character, a piece, a shot)"));
        }
        catch (Exception e) { ModLog.Error("physics materials: looking for the body", e); }
    }

    static void Prefix(PhysicsMaterialPostProcessor __instance, MaterialId materialId)
    {
        var map = Map(__instance);
        if (map == null || map.ContainsKey(materialId)) return;
        try { Resolve(__instance, materialId); }
        catch (Exception e) { ModLog.Error("physics materials: an unknown material", e); }
    }

    static void Resolve(PhysicsMaterialPostProcessor pp, MaterialId id)
    {
        lock (Gate)
        {
            var map = Map(pp);
            if (map.ContainsKey(id) || map.Count == 0) return;
            MaterialConfiguration? cfg = null;
            if (id.IsValid)
            {
                try
                {
                    var ctx = ContextProp?.GetValue(pp);
                    var get = ctx?.GetType().GetMethods().FirstOrDefault(m => m.Name == "Get" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
                    if (get?.MakeGenericMethod(typeof(IVRagePhysics)).Invoke(ctx, null) is IVRagePhysics physics) cfg = physics.Materials.Get(id);
                }
                catch { }
            }
            var defs = map.Values.Distinct().ToList();
            // (always the grid's: the first pick by equal values was a projectile's material, whose hit effects belong to
            // its shots, not to bumps on an unknown body)
            var pick = defs.FirstOrDefault(d => d.Guid == GridMaterial) ?? defs[0];
            // (copy, then swap: other threads keep reading the old map meanwhile)
            Map(pp) = new Dictionary<MaterialId, PhysicsMaterialDefinition>(map) { [id] = pick };
            _pp = pp;
            if (_scans < 3) _scan = true;   // (the next server tick looks for the body that carries it)
            if (!Logged.Add(id)) return;
            string what = cfg is { } k
                ? $"'{k.Name}' (friction {k.StaticFriction}/{k.DynamicFriction}, bounce {k.Restitution}, max impulse {k.MaxImpulse}, " +
                  $"welding {k.WeldingTolerance}, combine {k.FrictionCombinePolicy}/{k.RestitutionCombinePolicy})"
                : "(no values: an invalid id)";
            ModLog.Write($"physics materials: material #{id} {what} isn't one of the game's {defs.Count} material definitions " +
                         $"(it crashed the game on explosions and bumps): treated as '{pick.DebugName ?? pick.Guid.ToString()}'");
        }
    }
}
