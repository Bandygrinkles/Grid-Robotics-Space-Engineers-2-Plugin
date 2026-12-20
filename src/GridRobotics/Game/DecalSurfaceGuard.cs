using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.Decals;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Physics.Definitions;
using Keen.VRage.Physics.Materials;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Every session the game's physics fails to register one or more physics material definitions
/// (PhysicsMaterialPostProcessor asserts 'couldAdd': they get the invalid id 65535). That was harmless until two of them
/// were ones the game's decal table maps: its post-processor then adds id 65535 twice, throws, and the world's
/// definitions fail to load (the game crashes on exit after). Here the table is built again without those entries (no
/// impact decals on those materials), and which materials failed is logged once.
/// </summary>
[HarmonyPatch(typeof(DecalSurfacesConfigurationPostProcessor), nameof(DecalSurfacesConfigurationPostProcessor.PostProcess))]
static class DecalSurfaceGuard
{
    static readonly PropertyInfo Mapping = AccessTools.Property(typeof(DecalSurfacesConfiguration), "PhysicsMaterialsToSurfaceMapping");
    static readonly MethodInfo SetMapping = AccessTools.Method(typeof(DecalSurfacesConfiguration), "SetMaterialIdMapping");
    static bool _logged;

    static Exception Finalizer(Exception __exception, DefinitionManager.TypeAndDescendantsEnumerable<DecalSurfacesConfiguration> definitions)
    {
        if (__exception is not ArgumentException || Mapping == null || SetMapping == null) return __exception;
        try
        {
            var skipped = new List<string>();
            foreach (var item in definitions)
            {
                var map = new Dictionary<MaterialId, DecalSurfaceDefinition>();
                if (Mapping.GetValue(item) is IEnumerable pairs)
                    foreach (var o in pairs)
                    {
                        if (o is not KeyValuePair<PhysicsMaterialDefinition, DecalSurfaceDefinition> kv || kv.Key == null) continue;
                        var id = kv.Key.MaterialId;
                        if (!id.IsValid || map.ContainsKey(id)) { skipped.Add($"{kv.Key.DebugName ?? kv.Key.Guid.ToString()} (#{id})"); continue; }
                        map.Add(id, kv.Value);
                    }
                SetMapping.Invoke(item, new object[] { map });
            }
            if (!_logged)
            {
                _logged = true;
                ModLog.Write($"decal surfaces: the game's decal table named physics materials the physics didn't register ({__exception.Message}); " +
                             $"built without them so the world loads: {string.Join(", ", skipped)}");
            }
            return null;
        }
        catch (Exception e)
        {
            ModLog.Error("decal surfaces: rebuilding the table", e);
            return __exception;
        }
    }
}

/// <summary>Which physics material definitions the physics didn't register (invalid or shared ids), logged once per set.</summary>
[HarmonyPatch(typeof(PhysicsMaterialPostProcessor), nameof(PhysicsMaterialPostProcessor.PostProcess))]
static class PhysicsMaterialReport
{
    static readonly HashSet<string> Logged = new();

    static void Postfix(DefinitionManager.TypeAndDescendantsEnumerable<PhysicsMaterialDefinition> definitions)
    {
        try
        {
            var all = definitions.ToList();
            var bad = all.GroupBy(d => d.MaterialId).Where(g => !g.Key.IsValid || g.Count() > 1)
                         .SelectMany(g => g.Select(d => $"{d.DebugName ?? d.Guid.ToString()} #{g.Key}")).ToList();
            if (bad.Count == 0) return;
            string key = string.Join("|", bad);
            lock (Logged) if (!Logged.Add(key)) return;
            ModLog.Write($"physics materials: {bad.Count} of {all.Count} definitions not registered on their own id: {string.Join(", ", bad)}");
        }
        catch (Exception e) { ModLog.Error("physics materials: the report", e); }
    }
}
