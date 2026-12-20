using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using HarmonyLib;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The stutter probe (tuning stutter_probe, on by default: the hand-held plasma cannon stutters when fired with the plugin
/// only, and the mod's own frame work was 0.1 ms of those frames). Times every method the mod patches, the script mods'
/// jobs, the game's weapon, projectile and effect components and entity spawns (HierarchyComponent), and counts the
/// exceptions thrown (caught ones too: each costs ~20 ms in SE2) and garbage collections; a hitch (RoboBrain) logs its
/// frame's slowest calls with them.
/// </summary>
static class StutterProbe
{
    static readonly string[] GameTypes =
    {
        "Keen.Game2.Client.WorldObjects.Weapons.ProjectileWeaponEffectsComponent",
        "Keen.Game2.Client.WorldObjects.Weapons.ProjectileWeaponEffectsAdapterComponent",
        "Keen.Game2.Client.WorldObjects.Weapons.ProjectileWeaponAudioComponent",
        "Keen.Game2.Client.WorldObjects.Weapons.ProjectileWeaponAnimationComponent",
        "Keen.Game2.Client.WorldObjects.Weapons.RocketAnimatorComponent",
        "Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.RocketEffectComponent",
        "Keen.Game2.Client.WorldObjects.Tools.GunToolControllableComponent",
        "Keen.Game2.Client.WorldObjects.Tools.GunToolRecoilComponent",
        "Keen.Game2.Client.WorldObjects.Tools.GunToolCameraADSComponent",
        "Keen.Game2.Client.GameSystems.Explosions.ExplosionEffectsSessionComponent",
        "Keen.Game2.Client.GameSystems.ProjectileSystems.ProjectileVisualsSessionComponent",
        "Keen.Game2.Client.GameSystems.ProjectileSystems.NearMissDetectorSessionComponent",
        "Keen.Game2.Client.GameSystems.Render.ParticleEffectComponent",
        "Keen.Game2.Client.WorldObjects.Shared.Render.Lights.Effects.LightEffectsComponent",
        "Keen.Game2.Client.WorldObjects.CubeGrids.GridHitEffectsComponent",
        "Keen.Game2.Client.WorldObjects.CubeGrids.GridExplosionEffectComponent",
        "Keen.Game2.Client.WorldObjects.Character.Effects.CharacterHitEffectsComponent",
        "Keen.Game2.Simulation.GameSystems.ProjectileSystems.ProjectileSystemSessionComponent",
        "Keen.Game2.Simulation.GameSystems.ProjectileSystems.SimulatedProjectileComponent",
        "Keen.Game2.Simulation.GameSystems.ProjectileSystems.ProjectileHitReceiverComponent",
        "Keen.Game2.Simulation.GameSystems.Explosions.ExplosionsServerSessionComponent",
        "Keen.Game2.Simulation.GameSystems.Explosions.ExplosionEffectsServerSessionComponent",
        "Keen.Game2.Simulation.WorldObjects.Weapons.ProjectileWeaponComponent",
        "Keen.Game2.Simulation.WorldObjects.Weapons.ProjectileWeaponBaseComponent",
        "Keen.Game2.Simulation.WorldObjects.Tools.GunToolComponent",
    };
    static readonly string[] HierarchyMethods = { "AddChild", "RemoveChild" };   // (entity spawns: a reload's magazine)

    static Dictionary<IntPtr, int> _index = new();   // (built before patching, then only read: from any thread)
    static string[] _names = Array.Empty<string>();
    static long[] _ticks = Array.Empty<long>(), _max = Array.Empty<long>();
    static int[] _calls = Array.Empty<int>();
    public static bool On { get; private set; }

    static readonly Dictionary<string, int> Thrown = new();
    static int _thrown;
    [ThreadStatic] static bool _inThrown;
    static int _gen0, _gen2;
    static TimeSpan _paused;

    public static void Install(Harmony harmony)
    {
        var targets = new List<MethodBase>();
        var seen = new HashSet<MethodBase>();
        void Add(MethodBase m) { if (m != null && Timeable(m) && seen.Add(m)) targets.Add(m); }
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        int patched = 0, game = 0, jobs = 0;
        foreach (var m in Harmony.GetAllPatchedMethods().ToList()) { Add(m); patched++; }
        var missing = new List<string>();
        foreach (var name in GameTypes)
        {
            var t = AccessTools.TypeByName(name);
            if (t == null) { missing.Add(name[(name.LastIndexOf('.') + 1)..]); continue; }
            foreach (var m in t.GetMethods(Declared)) { Add(m); game++; }
        }
        foreach (var m in typeof(HierarchyComponent).GetMethods(Declared))
            if (HierarchyMethods.Contains(m.Name)) Add(m);
        foreach (var a in ScriptMods.Loaded)
        {
            Type[] types;
            try { types = a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types)
                foreach (var m in t.GetMethods(Declared & ~BindingFlags.Instance))
                    if (IsJob(m)) { Add(m); jobs++; }
        }

        var index = new Dictionary<IntPtr, int>();
        var names = new List<string>();
        foreach (var m in targets)
        {
            IntPtr h;
            try { h = m.MethodHandle.Value; } catch { continue; }
            if (index.ContainsKey(h)) continue;
            index[h] = names.Count;
            names.Add((m.DeclaringType?.Name ?? "?") + "." + m.Name);
        }
        _names = names.ToArray();
        _ticks = new long[_names.Length];
        _max = new long[_names.Length];
        _calls = new int[_names.Length];
        _index = index;

        var begin = new HarmonyMethod(AccessTools.Method(typeof(StutterProbe), nameof(Begin))) { priority = Priority.First };
        var end = new HarmonyMethod(AccessTools.Method(typeof(StutterProbe), nameof(End))) { priority = Priority.Last };
        int ok = 0, failed = 0;
        foreach (var m in targets)
        {
            try { harmony.Patch(m, prefix: begin, postfix: end); ok++; }
            catch (Exception e)
            {
                if (++failed <= 3) ModLog.Write($"stutter probe: {m.DeclaringType?.Name}.{m.Name} can't be timed ({e.GetType().Name}: {e.Message})");
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += OnThrown;
        On = true;
        Reset();
        ModLog.Write($"stutter probe on (tuning stutter_probe=0 turns it off): timing {ok} method(s) ({failed} couldn't be): " +
                     $"the mod's patched ones, {jobs} script job(s), the game's weapon/effect components and entity spawns" +
                     (missing.Count > 0 ? $"; not found: {string.Join(", ", missing)}" : "") + "; hitches list their slowest calls");
    }

    /// <summary>Whether a method can be timed: has a body of its own, isn't generic or a property's, returns no reference.</summary>
    static bool Timeable(MethodBase m)
    {
        if (m.IsAbstract || m.ContainsGenericParameters || m.IsGenericMethodDefinition) return false;
        if (m.DeclaringType == null || m.DeclaringType.ContainsGenericParameters) return false;
        if (m.IsSpecialName || m.Name.Contains('<')) return false;   // (getters, setters, operators; lambdas)
        if (m is MethodInfo mi && mi.ReturnType.IsByRef) return false;
        try { return m.GetMethodBody() != null; } catch { return false; }
    }

    /// <summary>A script mod's job: a static method with the scene's attributes on it (its group, MustHave, ...).</summary>
    static bool IsJob(MethodInfo m)
    {
        try { return Timeable(m) && m.GetCustomAttributes(false).Any(a => a.GetType().Namespace?.StartsWith("System") != true); }
        catch { return false; }
    }

    static void Begin(out long __state) => __state = Stopwatch.GetTimestamp();

    static void End(long __state, MethodBase __originalMethod)
    {
        long dt = Stopwatch.GetTimestamp() - __state;
        if (__originalMethod == null || !_index.TryGetValue(__originalMethod.MethodHandle.Value, out int i)) return;
        Interlocked.Add(ref _ticks[i], dt);
        Interlocked.Increment(ref _calls[i]);
        long m;
        while (dt > (m = Volatile.Read(ref _max[i])) && Interlocked.CompareExchange(ref _max[i], dt, m) != m) { }
    }

    static void OnThrown(object sender, FirstChanceExceptionEventArgs e)
    {
        if (_inThrown) return;
        _inThrown = true;
        try
        {
            var ex = e.Exception;
            int n = Interlocked.Increment(ref _thrown);
            string key = ex.GetType().Name;
            if (n <= 16)   // (where it was thrown: only for the first few a frame, finding it costs)
            {
                var at = ex.TargetSite;
                string msg = ex.Message ?? "";
                if (msg.Length > 70) msg = msg[..70] + "...";
                key += (at != null ? $" in {at.DeclaringType?.Name}.{at.Name}" : "") + $" ({msg})" + Callers(at);
            }
            lock (Thrown) Thrown[key] = Thrown.GetValueOrDefault(key) + 1;
        }
        catch { }
        finally { _inThrown = false; }
    }

    /// <summary>
    /// Who called the method that threw (the first few, past the game's own helpers): the throw alone named only
    /// EntityTransformFunctions.GetWorldTransform (a 24 s stutter). The stack is whole here: the first-chance event comes
    /// before it unwinds.
    /// </summary>
    static string Callers(System.Reflection.MethodBase at)
    {
        try
        {
            var st = new StackTrace(1, false);
            var said = new List<string>();
            for (int f = 0; f < st.FrameCount && said.Count < 3; f++)
            {
                var m = st.GetFrame(f)?.GetMethod();
                var t = m?.DeclaringType;
                if (t == null || t == typeof(StutterProbe) || (at != null && t == at.DeclaringType)) continue;
                if ((t.Namespace ?? "").StartsWith("System", StringComparison.Ordinal)) continue;
                said.Add($"{t.Name}.{m.Name}");
            }
            return said.Count > 0 ? " from " + string.Join(" < ", said) : "";
        }
        catch { return ""; }
    }

    /// <summary>A client frame is over (called as the next begins): its slowest calls when it hitched, then all cleared.</summary>
    public static string Frame(bool hitch)
    {
        if (!On) return null;
        string said = null;
        if (hitch)
        {
            try { said = Describe(); }
            catch (Exception e) { said = "probe failed: " + e.GetType().Name; }
        }
        Reset();
        return said;
    }

    static void Reset()
    {
        Array.Clear(_ticks);
        Array.Clear(_max);
        Array.Clear(_calls);
        lock (Thrown) { Thrown.Clear(); _thrown = 0; }
        _gen0 = GC.CollectionCount(0);
        _gen2 = GC.CollectionCount(2);
        _paused = GC.GetTotalPauseDuration();
    }

    static string Describe()
    {
        static double Ms(long t) => t * 1000.0 / Stopwatch.Frequency;
        var slow = Enumerable.Range(0, _names.Length)
            .Where(i => _calls[i] > 0 && Ms(Math.Max(_max[i], _ticks[i])) >= 1)
            .OrderByDescending(i => _max[i]).Take(10)
            .Select(i => $"{_names[i]} {Ms(_max[i]):0.0} ms" + (_calls[i] > 1 ? $" (x{_calls[i]}, {Ms(_ticks[i]):0.0} ms in all)" : ""))
            .ToList();
        string thrown;
        lock (Thrown)
            thrown = _thrown == 0 ? "none" :
                $"{_thrown} (" + string.Join("; ", Thrown.OrderByDescending(kv => kv.Value).Take(4).Select(kv => kv.Value > 1 ? $"{kv.Key} x{kv.Value}" : kv.Key)) + ")";
        double paused = (GC.GetTotalPauseDuration() - _paused).TotalMilliseconds;
        int gcs = GC.CollectionCount(0) - _gen0, full = GC.CollectionCount(2) - _gen2;
        return $"probe: slowest calls {(slow.Count > 0 ? string.Join(", ", slow) : "none over 1 ms")}; exceptions thrown {thrown}; " +
               $"GC {gcs} ({full} full), {paused:0.0} ms paused";
    }
}
