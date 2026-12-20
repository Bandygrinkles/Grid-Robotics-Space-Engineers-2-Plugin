using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Keen.VRage.Core.Project;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Game content the mod builds with the Space Engineers 2 Mod SDK (sdkmod/, built by tools/robot/build_robot_mod.py into
/// SdkMods beside the plugin's DLL): the grid NPCs' puppet, the orbital beacon and the NPC Spawner block. The game loads
/// such content as a mod project; this makes every world load it while the plugin runs, the way an enabled local mod
/// would be: its folder is added to the game's project search paths and its project to the projects the world data
/// requires.
/// </summary>
public static class SdkContent
{
    /// <summary>The SdkMods folder beside the plugin's DLL (the plugin's folder is self-contained: the Prototype Hub and
    /// install.py copy it whole).</summary>
    public static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(SdkContent).Assembly.Location) ?? ".", "SdkMods");
    public static readonly Guid ModProject = new("ad5ef234-f1b4-471d-b918-e1f4d5db2b0b");

    public static bool Installed => File.Exists(Path.Combine(Folder, "GridRobotics", "GridRobotics.vrgproj"));

    internal static bool LoggedSearch, LoggedRequired;
}

/// <summary>Lets the game's project locator find the mod's SDK content folder.</summary>
[HarmonyPatch]
static class SdkContentSearchPathPatch
{
    static MethodBase TargetMethod() => AccessTools.Method(typeof(LocalProjectLocator), nameof(LocalProjectLocator.LoadProjectAsync));

    static void Prefix(LocalProjectLocator __instance)
    {
        if (!SdkContent.Installed) return;
        __instance.AddSearchPath(SdkContent.Folder);
        if (!SdkContent.LoggedSearch) { SdkContent.LoggedSearch = true; ModLog.Write($"sdk content: project search includes {SdkContent.Folder}"); }
    }
}

/// <summary>Adds the mod's SDK project to the projects the next world's data is built from.</summary>
[HarmonyPatch]
static class SdkContentRequiredPatch
{
    static MethodBase TargetMethod() => AccessTools.Method(
        AccessTools.TypeByName("Keen.Game2.Simulation.RuntimeSystems.GameData.GameDataLoaderComponent"), "GetOrCreateGameWorldData");

    static void Prefix(object __instance)
    {
        if (!SdkContent.Installed) return;
        var field = Traverse.Create(__instance).Field("_requiredProjects");
        var required = field.GetValue<VRageProjectID[]>() ?? Array.Empty<VRageProjectID>();
        if (required.Any(p => p.Guid == SdkContent.ModProject)) return;
        var id = new VRageProjectID { Guid = SdkContent.ModProject, ServiceId = "" };
        field.SetValue(required.Append(id).ToArray());
        if (!SdkContent.LoggedRequired) { SdkContent.LoggedRequired = true; ModLog.Write("sdk content: Grid Robotics's game content added to the world's required projects"); }
    }
}
