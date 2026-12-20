using System;
using System.IO;
using System.Reflection;
using HarmonyLib;

// A .NET startup hook (DOTNET_STARTUP_HOOKS) for the Space Engineers 2 Mod SDK's content builder,
// Editor\VRage.ContentPipeline.Builder.exe. The builder runs unchanged from the SDK folder; this hook changes one
// setting in that process: loose metafiles (a .meta whose source file is missing) are ignored when projects load.
//
// Why: the SDK's own Vanilla project ships .meta files whose source images are not included (384 in SDK build
// 4.0.0.3169), and the command-line builder's validator rejects a project with any of them, so no mod that depends on
// Vanilla can be built. The builder already has this exact switch (ValidatingProjectItemsResolver.IgnoreLooseMetafiles)
// but only turns it on in its --checkUnsafeData mode. Nothing on disk is changed; the SDK files stay as installed.
//
// Used by tools/robot/build_robot_mod.py.
internal class StartupHook
{
    static readonly string Here = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location);

    public static void Initialize()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var file = Path.Combine(Here, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        Patch();
    }

    static void Patch()
    {
        var pipeline = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "VRage.ContentPipeline.dll"));
        var resolver = pipeline.GetType("Keen.VRage.ContentPipeline.Project.Structure.ResolutionHandlers.ValidatingProjectItemsResolver", true);
        new Harmony("gridrobotics.sdkbuild").Patch(AccessTools.Method(resolver, "TryResolveInitialItems"),
            prefix: new HarmonyMethod(typeof(StartupHook), nameof(IgnoreLooseMetafiles)));
        Console.WriteLine("SdkBuild hook: loose metafiles are ignored while loading projects");
    }

    static void IgnoreLooseMetafiles(object __instance) =>
        Traverse.Create(__instance).Property("IgnoreLooseMetafiles").SetValue(true);
}
