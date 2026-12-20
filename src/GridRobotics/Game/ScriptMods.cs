using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Keen.VRage.Core.Game.GameSystems.SpatialTrigger;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Library.Utils;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The scripted Workshop mods the plugin carries (Gravity Waves: the Gravity Wave Gun and the Tractor Beam Turret; Hostile
/// Ships: the hostile ships' motion; Tank Treads: the track pieces' moving links and skid steering), run as the game runs a
/// mod's scripts, without -loadScripts:
/// - their scripts compiled the way the game compiles a mod's (tools/script_build.py: GridRobotics.&lt;Mod&gt;.Simulation.dll
///   and .Client.dll beside the plugin), loaded and added to the engine's metadata as the plugin starts (as the game adds
///   a plugin's own assembly), each only while its feature is on (features.ini);
/// - their engine jobs added to each world's sessions as the game's script loader adds a mod's
///   (LoadedScriptsProviderComponent.ConfigureSession: the simulation's to every session, the client's to the client's).
/// Their content is in the plugin's SDK content (SdkMods).
/// </summary>
public static class ScriptMods
{
    /// <summary>(feature, the assemblies' name prefix, what it is, another feature that needs it too)</summary>
    static readonly (string Feature, string Name, string What, string Also)[] Mods =
    {
        (Features.GravityWaves, "GridRobotics.Gravity", "the Gravity Wave Gun and the Tractor Beam Turret", null),
        (Features.HostileShips, "GridRobotics.Ships", "the hostile ships' motion, the flying grid NPC mechs' physics", Features.GridNpcs),
        (Features.TankTreads, "GridRobotics.Treads", "the Tank Track pieces' moving links and skid steering", null),
    };

    /// <summary>Are these scripts loaded (an assembly name prefix: GridRobotics.Ships)?</summary>
    internal static bool Has(string name) => Simulation.Exists(a => a.GetName().Name?.StartsWith(name + ".", StringComparison.Ordinal) == true);

    static readonly List<Assembly> Simulation = new(), Client = new();
    static bool _pushed;

    /// <summary>Every loaded script assembly (the stutter probe times their jobs).</summary>
    internal static List<Assembly> Loaded
    {
        get { var all = new List<Assembly>(Simulation); all.AddRange(Client); return all; }
    }

    /// <summary>Plugin start: each switched-on mod's two assemblies loaded from beside the plugin.</summary>
    public static void Load()
    {
        var dir = Path.GetDirectoryName(typeof(ScriptMods).Assembly.Location) ?? ".";
        var all = new List<Assembly>();
        foreach (var (feature, name, what, also) in Mods)
        {
            if (!Features.On(feature) && !(also != null && Features.On(also))) continue;
            try
            {
                string sim = Path.Combine(dir, name + ".Simulation.dll"), client = Path.Combine(dir, name + ".Client.dll");
                if (!File.Exists(sim)) { ModLog.Write($"{feature}: its scripts aren't beside the plugin; off"); continue; }
                var s = Assembly.LoadFrom(sim);
                Simulation.Add(s); all.Add(s);
                if (File.Exists(client)) { var c = Assembly.LoadFrom(client); Client.Add(c); all.Add(c); }   // (a client part when it has one)
                ModLog.Write($"{feature}: its scripts loaded ({what})");
            }
            catch (Exception e) { ModLog.Error($"{feature}: loading its scripts", e); }
        }
        if (all.Count == 0) return;
        try { Singleton<MetadataManager>.Instance.PushContext(all); _pushed = true; }
        catch (Exception e) { ModLog.Error("script mods: their metadata", e); }
    }

    /// <summary>Plugin end: their metadata context off the engine's stack again.</summary>
    public static void Unload()
    {
        if (!_pushed) return;
        _pushed = false;
        try { Singleton<MetadataManager>.Instance.PopContext(); } catch { }
    }

    static readonly ConditionalWeakTable<object, object> Added = new();

    /// <summary>A session being built: the scripts' jobs into its scene (once per session).</summary>
    internal static void AddJobs(SessionBuilder session)
    {
        if (Simulation.Count == 0 || session?.SceneBuilder == null || Added.TryGetValue(session.SceneBuilder, out _)) return;
        Added.Add(session.SceneBuilder, null);
        try
        {
            if (!session.IsServer)
                foreach (var a in Client) session.SceneBuilder.AddJobsFromAssembly(a);
            foreach (var a in Simulation) session.SceneBuilder.AddJobsFromAssembly(a);
            ModLog.Write($"script mods: their jobs added to the {(session.IsServer ? "server's" : "client's")} session");
        }
        catch (Exception e) { ModLog.Error("script mods: adding their jobs", e); }
    }
}

/// <summary>Each world session's build, right after the game's session configurators (WorldSessionComponent.InitAsync
/// calls this for every session): the carried mods' script jobs added (a postfix on a public method).</summary>
[HarmonyPatch(typeof(SpatialTriggerSystemSessionComponent), nameof(SpatialTriggerSystemSessionComponent.ConfigureSession))]
static class ScriptJobsPatch
{
    static void Postfix(SessionBuilder sessionBuilder) => ScriptMods.AddJobs(sessionBuilder);
}
