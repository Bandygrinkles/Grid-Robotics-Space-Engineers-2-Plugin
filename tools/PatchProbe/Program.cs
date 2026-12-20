// Usage: PatchProbe <gameDir> <assembly> <type> <method> [more type/method pairs...]
// Tries a no-op Harmony postfix on each method and prints ok or the error. Nothing is written anywhere.
using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;

var dir = args[0];
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    var p = Path.Combine(dir, name.Name + ".dll");
    return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
};
var harmony = new Harmony("probe");
var post = new HarmonyMethod(typeof(Probe).GetMethod(nameof(Probe.Post)));
for (int i = 1; i + 2 < args.Length + 1; i += 3)
{
    try
    {
        var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir, args[i] + ".dll"));
        var type = asm.GetType(args[i + 1], true);
        var m = args[i + 2].StartsWith("~") ? (MethodBase)AccessTools.GetDeclaredMethods(type).First(x => x.Name.Contains(args[i + 2][1..])) : AccessTools.Method(type, args[i + 2]);
        harmony.Patch(m, postfix: post);
        Console.WriteLine($"ok   {args[i + 1]}.{args[i + 2]}");
    }
    catch (Exception e) { Console.WriteLine($"FAIL {args[i + 1]}.{args[i + 2]}: {e.GetBaseException().Message}"); }
}

public static class Probe { public static void Post() { } }
