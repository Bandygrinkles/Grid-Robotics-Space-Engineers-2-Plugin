// Grid Robotics: compiles the plugin's copies of scripted Workshop mods' scripts (src/<Mod>/Simulation and Client) the way
// Space Engineers 2 compiles a mod's scripts with -loadScripts: its C# compiler, the mod whitelist and the game's own
// source generators (their engine jobs need them). The two DLLs ship beside the plugin, which adds their jobs to each
// world itself (ScriptMods.cs), so the game needs no -loadScripts.
//
// A library run as a .NET startup hook in tools/Compiler's process (as tools/SdkBuild is); build.py starts it with its
// arguments in SCRIPTSCOMPILE_ARGS (one a line): --game2 <Game2 folder> --src <src/GravityWaves> --name <assembly
// prefix> --out <folder>.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Keen.Game2.Client.Input;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.Scripting;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Render;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Reflection;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer;
using Keen.VRage.Physics;
using Keen.VRage.Scripting;
using Keen.VRage.Scripting.Compilation;
using Microsoft.CodeAnalysis;

internal class StartupHook
{
    public static void Initialize()
    {
        var args = (Environment.GetEnvironmentVariable("SCRIPTSCOMPILE_ARGS") ?? "").Split((char)10, StringSplitOptions.RemoveEmptyEntries);
        Environment.Exit(Program.Main(args));
    }
}

static class Program
{
    static string _game2;

    internal static int Main(string[] args)
    {
        string src = null, outDir = null, name = null;
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--game2": _game2 = args[i + 1]; break;
                case "--src": src = args[i + 1]; break;
                case "--name": name = args[i + 1]; break;
                case "--out": outDir = args[i + 1]; break;
            }
        }
        if (_game2 == null || src == null || name == null || outDir == null)
        {
            Console.Error.WriteLine("usage: ScriptsCompile --game2 <Game2 folder> --src <folder> --name <prefix> --out <folder>");
            return 2;
        }
        // the game's own assemblies (and its Roslyn), from its folder
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            var p = Path.Combine(_game2, name.Name + ".dll");
            return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
        };
        try
        {
            return Run(Path.GetFullPath(src), name, outDir);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("ScriptsCompile: " + e);
            return 3;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(string src, string name, string outDir)
    {
        // the engine's metadata registry over the game's assemblies, as the game pushes it at startup (the compiler's tasks
        // and lifetimes look their helpers up in it)
        Singleton<MetadataManager>.Instance.PushContext(typeof(ScriptCompiler).Assembly, typeof(ModCompilationDescriptor).Assembly,
                                                         typeof(InputGameComponent).Assembly);
        // GameApp.AddScripting's statics, as the game sets them
        GameWhitelistProvider<ModWhitelistProvider>.AllowedAssemblies = new Type[]
        {
            typeof(int), typeof(Enumerable), typeof(ImmutableArray), typeof(MeshBuilder), typeof(StringId), typeof(Entity),
            typeof(Blob), typeof(UpdateTime), typeof(InputGameComponent), typeof(IPhysics), typeof(ClientId),
        };
        GameCompilationDescriptor.MetaDatas = new Type[]
        {
            typeof(MeshBuilder), typeof(StringId), typeof(Entity), typeof(Blob), typeof(UpdateTime), typeof(InputGameComponent),
            typeof(IPhysics), typeof(ClientId), typeof(JsonTokenType), typeof(ConcurrentDictionary<,>), typeof(DynamicObject),
        };
        var bundle = new BundleInfo(name, new Version(0, 0, 0, 0));
        Console.WriteLine($"ScriptsCompile: {name} ({src})");
        var sim = Compile(src, name, "Simulation", bundle, null, outDir, out bool simOk);
        Compile(src, name, "Client", bundle, sim, outDir, out bool clientOk);
        return simOk && clientOk ? 0 : 1;
    }

    static byte[] Compile(string mod, string name, string project, BundleInfo bundle, byte[] simulation, string outDir, out bool ok)
    {
        ok = true;
        var dir = Path.Combine(mod, project);
        if (!Directory.Exists(dir))
        {
            Console.WriteLine($"  {project}: no {project} folder (nothing to compile)");
            return null;
        }
        var scripts = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => new Script(Path.GetRelativePath(mod, f).Replace('\\', '/'), File.ReadAllText(f))).ToList();
        var descriptor = new ModCompilationDescriptor();
        descriptor.SetAssemblyBundle(bundle);
        if (simulation != null)
            descriptor.AddMetadataReference(MetadataReference.CreateFromImage(simulation));
        var compiler = new ScriptCompiler();   // (not disposed: its Dispose wants the engine's metadata context; the process ends anyway)
        // (the game's tasks refuse a blocking wait: polled until done)
        var awaiter = compiler.CompileAsync(name + "." + project, scripts, descriptor).GetAwaiter();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!awaiter.IsCompleted)
        {
            if (waited.Elapsed.TotalSeconds > 180) throw new TimeoutException("the compile didn't finish in 3 minutes");
            System.Threading.Thread.Sleep(20);
        }
        var result = awaiter.GetResult();
        int errors = 0, warnings = 0;
        foreach (var d in result.Diagnostics.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning))
        {
            if (d.Severity == DiagnosticSeverity.Error) errors++; else warnings++;
            if (d.Severity == DiagnosticSeverity.Error) Console.WriteLine("    " + d);
        }
        ok = result.Successful;
        Console.WriteLine($"  {project}: {(ok ? "compiled" : "FAILED")} ({scripts.Count} file(s), {errors} error(s), {warnings} warning(s))");
        if (ok && outDir != null && result.RawAssembly != null)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(Path.Combine(outDir, name + "." + project + ".dll"), result.RawAssembly);
        }
        return ok ? result.RawAssembly : null;
    }
}
