// Grid Robotics's compiler: builds a C# library with Space Engineers 2's own C# compiler (the Roslyn the game ships in its
// Game2 folder), on the .NET runtime Space Engineers 2 itself needs (Steam installs it with the game). So building the
// mod needs no .NET SDK: only Python, the game (and the Mod SDK for the game content).
//
// Usage (build.py runs it):
//   dotnet RoboModCompiler.dll --game2 <Game2 folder> --src <folder> --out <file.dll> --name <assembly name>
//       [--version 1.2.3] [--ref <file.dll>]... [--game-ref <name>]... [--nowarn CS0618,...] [--unsafe] [--x64]
//       [--pathmap <folder>=<as written in the DLL>]
// Every .cs file under --src (not under bin/ or obj/) is compiled. References: the .NET runtime's own libraries, each
// --game-ref (a DLL in the Game2 folder, by name), each --ref. The DLL carries its debug information inside (line
// numbers in stack traces), like <DebugType>embedded</DebugType>.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;

static class Program
{
    static string _game2;

    static int Main(string[] args)
    {
        try
        {
            var a = Parse(args);
            _game2 = a.Get("game2");
            if (_game2 == null || !File.Exists(Path.Combine(_game2, "Microsoft.CodeAnalysis.CSharp.dll")))
            {
                Console.Error.WriteLine("RoboModCompiler: no C# compiler in the Game2 folder (--game2): " + _game2);
                return 2;
            }
            // the game's Roslyn, loaded from its folder (before any of its types is touched)
            AssemblyLoadContext.Default.Resolving += (ctx, name) =>
            {
                var p = Path.Combine(_game2, name.Name + ".dll");
                return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
            };
            return Compile(a);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("RoboModCompiler: " + e);
            return 3;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Compile(Args a)
    {
        var src = Path.GetFullPath(a.Get("src") ?? throw new ArgumentException("--src"));
        var outPath = Path.GetFullPath(a.Get("out") ?? throw new ArgumentException("--out"));
        var name = a.Get("name") ?? Path.GetFileNameWithoutExtension(outPath);
        var version = a.Get("version");
        var (mapFrom, mapTo) = SplitMap(a.Get("pathmap"));

        var parse = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest);
        var trees = new List<Microsoft.CodeAnalysis.SyntaxTree>();
        foreach (var f in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(src, f);
            var top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (top is "bin" or "obj") continue;
            var text = Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllText(f), Encoding.UTF8);
            trees.Add(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text, parse, MapPath(f, mapFrom, mapTo)));
        }
        if (version != null)
        {
            var v4 = version.Count(c => c == '.') >= 3 ? version : version + string.Concat(Enumerable.Repeat(".0", 3 - version.Count(c => c == '.')));
            trees.Add(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(Microsoft.CodeAnalysis.Text.SourceText.From(
                $"[assembly: System.Reflection.AssemblyVersion(\"{v4}\")]\n" +
                $"[assembly: System.Reflection.AssemblyFileVersion(\"{v4}\")]\n" +
                $"[assembly: System.Reflection.AssemblyInformationalVersion(\"{version}\")]\n" +
                $"[assembly: System.Reflection.AssemblyProduct(\"{name}\")]\n" +
                $"[assembly: System.Reflection.AssemblyTitle(\"{name}\")]\n" +
                "[assembly: System.Runtime.Versioning.TargetFramework(\".NETCoreApp,Version=v9.0\", FrameworkDisplayName = \".NET 9.0\")]\n",
                Encoding.UTF8), parse, "AssemblyInfo.g.cs"));
        }

        // references: the runtime's own libraries, the game's, and any others named
        var refs = new List<Microsoft.CodeAnalysis.MetadataReference>();
        var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in tpa)
        {
            var file = Path.GetFileName(p);
            if (file.StartsWith("RoboModCompiler", StringComparison.OrdinalIgnoreCase)) continue;
            refs.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p));
        }
        foreach (var g in a.All("game-ref"))
        {
            var p = Path.Combine(_game2, g.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? g : g + ".dll");
            if (!File.Exists(p)) { Console.Error.WriteLine($"RoboModCompiler: no {p}"); return 2; }
            refs.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p));
        }
        foreach (var r in a.All("ref"))
        {
            if (!File.Exists(r)) { Console.Error.WriteLine($"RoboModCompiler: no {r}"); return 2; }
            refs.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(Path.GetFullPath(r)));
        }

        var nowarn = (a.Get("nowarn") ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToDictionary(x => x, _ => Microsoft.CodeAnalysis.ReportDiagnostic.Suppress);
        var options = new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: Microsoft.CodeAnalysis.OptimizationLevel.Release,
            allowUnsafe: a.Has("unsafe"),
            platform: a.Has("x64") ? Microsoft.CodeAnalysis.Platform.X64 : Microsoft.CodeAnalysis.Platform.AnyCpu,
            nullableContextOptions: Microsoft.CodeAnalysis.NullableContextOptions.Disable,
            deterministic: true,
            specificDiagnosticOptions: nowarn);
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(name, trees, refs, options);

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        using var ms = new MemoryStream();
        var emit = new Microsoft.CodeAnalysis.Emit.EmitOptions(debugInformationFormat: Microsoft.CodeAnalysis.Emit.DebugInformationFormat.Embedded);
        // (the version Windows shows in the file's properties, from the assembly's version attributes, as the SDK writes it)
        using var win32 = compilation.CreateDefaultWin32Resources(versionResource: true, noManifest: true, manifestContents: null, iconInIcoFormat: null);
        var result = compilation.Emit(ms, win32Resources: win32, options: emit);
        int errors = 0, warnings = 0;
        foreach (var d in result.Diagnostics.Where(d => d.Severity >= Microsoft.CodeAnalysis.DiagnosticSeverity.Warning).OrderBy(d => d.Location.SourceTree?.FilePath).ThenBy(d => d.Location.SourceSpan.Start))
        {
            if (d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error) errors++; else warnings++;
            Console.WriteLine(Unmap(d.ToString(), mapFrom, mapTo));
        }
        if (!result.Success)
        {
            Console.WriteLine($"{name}: build failed, {errors} error(s), {warnings} warning(s)");
            return 1;
        }
        File.WriteAllBytes(outPath, ms.ToArray());
        Console.WriteLine($"{name} -> {outPath} ({warnings} warning(s))");
        return 0;
    }

    // the path written into the DLL (stack traces): the source folder as given by --pathmap, not the builder's own
    static (string, string) SplitMap(string map)
    {
        if (string.IsNullOrEmpty(map)) return (null, null);
        int i = map.LastIndexOf('=');
        return i <= 0 ? (null, null) : (Path.GetFullPath(map[..i]), map[(i + 1)..]);
    }

    static string MapPath(string file, string from, string to)
    {
        var full = Path.GetFullPath(file);
        if (from == null || !full.StartsWith(from, StringComparison.OrdinalIgnoreCase)) return full;
        var rest = full[from.Length..].TrimStart('\\', '/').Replace('\\', '/');
        return to.TrimEnd('/') + "/" + rest;
    }

    // the builder's messages name the real file (so an editor can open it): the mapped folder at the start of the message
    // only (the path itself may have the same name further in: src/GridRobotics/...)
    static string Unmap(string message, string from, string to)
    {
        if (from == null) return message;
        var prefix = to.TrimEnd('/') + "/";
        if (!message.StartsWith(prefix, StringComparison.Ordinal)) return message;
        int end = message.IndexOf('(');
        if (end < prefix.Length) end = message.IndexOf(':', prefix.Length);
        if (end < prefix.Length) return message;
        var rest = message[prefix.Length..end].Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(from, rest) + message[end..];
    }

    sealed class Args
    {
        public readonly List<(string key, string value)> Items = new();
        public string Get(string k) => Items.LastOrDefault(x => x.key == k).value;
        public IEnumerable<string> All(string k) => Items.Where(x => x.key == k).Select(x => x.value);
        public bool Has(string k) => Items.Any(x => x.key == k);
    }

    static Args Parse(string[] args)
    {
        var a = new Args();
        var flags = new HashSet<string> { "unsafe", "x64" };
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) throw new ArgumentException("unexpected " + args[i]);
            var k = args[i][2..];
            if (flags.Contains(k)) { a.Items.Add((k, "true")); continue; }
            if (i + 1 >= args.Length) throw new ArgumentException("--" + k + " needs a value");
            a.Items.Add((k, args[++i]));
        }
        return a;
    }
}
