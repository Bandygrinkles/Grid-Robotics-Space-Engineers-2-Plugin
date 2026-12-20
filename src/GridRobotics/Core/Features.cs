using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GridRobotics.Core;

/// <summary>
/// The plugin's features, each switched on or off in %APPDATA%\SpaceEngineers2\GridRobotics\features.ini (written with
/// every feature on the first time the plugin runs; read as the game starts). A feature switched off isn't patched into
/// the game and runs nothing; its blocks and items still load (worlds that hold them keep loading), they just do nothing.
/// Some belong to a module (the Future Tech module: Future Tech's extra turret features): the module's switch turns all
/// of them off, and each can be turned off on its own.
/// </summary>
public static class Features
{
    public const string GridNpcs = "grid_npcs", OrbitalApi = "orbital_api", GravityWaves = "gravity_waves",
                        HostileShips = "hostile_ships", LightMenus = "light_menus",
                        CameraHotbar = "camera_hotbar", ElbowJoints = "elbow_joints",
                        FutureTech = "future_tech", ArtilleryArcs = "artillery_arcs", IndirectFire = "indirect_fire",
                        TankTreads = "tank_treads", ProjectileCamera = "projectile_camera", RemoteControl = "remote_control",
                        SignalJammer = "signal_jammer", GrenadeWeapons = "grenade_weapons", GuidedRockets = "guided_rockets",
                        EnergyBlade = "energy_blade", EnergyShield = "energy_shield", DebugLog = "debug_log";

    /// <summary>Each feature: its key, what it does, the switch it sits under (off with it; null: none).</summary>
    static readonly (string Key, string What, string Under)[] All =
    {
        (DebugLog, "debug mode: the plugin writes what it does to its own log, gridrobotics.log, and the game's (off, as it starts: only its errors)", null),
        (GridNpcs, "grid NPCs (the Mech Creator: grids named \"NPC: <name>\") and the NPC Spawner block", null),
        (OrbitalApi, "the Orbital Relay and its salvos (Salvo Groups, the beacons)", null),
        (GravityWaves, "the Gravity Wave Gun and the Tractor Beam Turret", null),
        (HostileShips, "hostile ships from your blueprints, brought by NPC Spawners named after them", null),
        (TankTreads, "the Tank Track pieces' moving links and skid steering", null),
        (ProjectileCamera, "the shot camera: fire with Ctrl held and the view follows that round", null),
        (RemoteControl, "the Grid Remote and the Remote Control block: pilot a grid of yours from anywhere your relays reach", OrbitalApi),
        (ElbowJoints, "Elbow Joints build their hinge on their turntable (off: place an Elbow Hinge on it by hand)", null),
        (SignalJammer, "the Signal Jammer block: it switches off the antennas of hostile grids named on it while it is within their range", null),
        (GrenadeWeapons, "the Grenade Launcher Turret and the Mine Layer throw the game's frag grenades (the launcher's start their fuse when they hit something; the layer's lie as mines until another grid or a character touches them)", null),
        (GuidedRockets, "the Guided Rocket Launcher: hold Ctrl and its rockets steer onto your crosshair", null),
        (EnergyBlade, "the Energy Blade: while it works its blade of ion fire is drawn and cuts the blocks of other grids it passes through", null),
        (EnergyShield, "the Energy Shield: while it works its bubble stops rounds, other grids, loose objects and NPCs coming in, and meets the ground, until its hit points run out; players pass", null),
        (FutureTech, "the Future Tech module: Future Tech's extra turret features below, all of them (Future Tech works without them)", null),
        (LightMenus, "a block's light menu colours its turning parts' glow and its shots too (any mod's turrets)", FutureTech),
        (CameraHotbar, "the ship's hotbar in camera turrets' views (Future Tech's Camera Turret and Pilot Camera)", FutureTech),
        (ArtilleryArcs, "shells marked to fall under gravity (Future Tech's Plasma Artillery, Cruiser, Battleship and Super-Heavy " +
                        "shells) fly in arcs, and their turrets aim for the arc", FutureTech),
        (IndirectFire, "those turrets lob their shells over hills at targets they can't see straight", ArtilleryArcs),
    };

    const string Layout = "# layout 8";   // (the file's layout: an older one is written again, its switches kept; 4: tank_treads back, projectile_camera, remote_control; 5: signal_jammer; 6: grenade_weapons, guided_rockets; 7: energy_blade, energy_shield; 8: debug_log)
    static readonly Dictionary<string, bool> Values = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> UnderOf = All.Where(f => f.Under != null).ToDictionary(f => f.Key, f => f.Under);

    public static string FilePath => Path.Combine(ModLog.DataDir, "features.ini");

    /// <summary>Is this feature on (unknown names: on)? Off when what it sits under is off. "a|b": either.</summary>
    public static bool On(string key)
    {
        if (key.Contains('|')) return key.Split('|').Any(On);
        if (Values.TryGetValue(key, out var v) && !v) return false;
        return !UnderOf.TryGetValue(key, out var under) || On(under);
    }

    public static void Load()
    {
        Values.Clear();
        bool current = false;
        try
        {
            if (File.Exists(FilePath))
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    var line = raw.Trim();
                    if (line == Layout) current = true;
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var v = line[(eq + 1)..].Trim().ToLowerInvariant();
                    Values[line[..eq].Trim()] = v is "1" or "on" or "true" or "yes";
                }
        }
        catch (Exception e) { ModLog.Error("features.ini", e); }
        // debug mode starts off for players: a file without the switch gets it off
        if (!Values.ContainsKey(DebugLog)) Values[DebugLog] = false;
        // (a new file, an older layout or a feature newer than the file: written again, every switch as it was, new ones on)
        try
        {
            if (!current || All.Any(f => !Values.ContainsKey(f.Key))) Write();
        }
        catch (Exception e) { ModLog.Error("features.ini: writing it", e); }
        ModLog.Debug = On(DebugLog);
        if (!ModLog.Debug) ModLog.Always("debug_log=off in features.ini: only errors are written");
        foreach (var (key, what, under) in All)
            ModLog.Write($"feature {key}: {(On(key) ? "on" : Values.TryGetValue(key, out var v) && !v ? "OFF" : $"off (with {under})")} ({what})");
    }

    /// <summary>The file in its layout: the plugin's own features, then each module's, every switch as it is now.</summary>
    static void Write()
    {
        Directory.CreateDirectory(ModLog.DataDir);
        string Line(string key) => $"{key}={(!Values.TryGetValue(key, out var v) || v ? "on" : "off")}";
        var lines = new List<string>
        {
            "# Grid Robotics' features: on or off (read as the game starts).",
            "# A feature that's off does nothing; its blocks and items still load, so worlds that hold them still open.",
            Layout,
        };
        foreach (var (key, what, under) in All.Where(f => f.Under == null && f.Key != FutureTech)) { lines.Add(""); lines.Add($"# {what}"); lines.Add(Line(key)); }
        lines.Add("");
        lines.Add("# ---------------------------------------------------------------------------------------------------------");
        lines.Add("# The Future Tech module: Future Tech's extra turret features, in one place. future_tech=off turns all of");
        lines.Add("# them off; each can also be turned off on its own. Future Tech: Weapons & Tools works without any of them.");
        lines.Add(Line(FutureTech));
        foreach (var (key, what, under) in All.Where(f => f.Under != null))
        {
            lines.Add("");
            lines.Add($"#   {what}{(under != FutureTech ? $" (needs {under})" : "")}");
            lines.Add(Line(key));
        }
        File.WriteAllLines(FilePath, lines);
    }
}

/// <summary>Marks a Harmony patch class as part of a feature: it isn't applied while that feature is off.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class FeatureAttribute : Attribute
{
    public string Name { get; }
    public FeatureAttribute(string name) => Name = name;
}
