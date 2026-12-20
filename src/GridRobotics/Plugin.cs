using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Render.Contracts;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Game;

namespace GridRobotics;

/// <summary>Loaded by Space Engineers 2's own plugin switch (-plugins:...SE2GridRobotics.dll).</summary>
public class Plugin : IPlugin, IDisposable
{
    public Plugin()
    {
        ModLog.Init();
        try
        {
            Tuning.Load();
            Features.Load();
            ScriptMods.Load();   // (before the patches: their job patch needs the scripts loaded)
            // Each patch class on its own: one the game's code can't take (Harmony can't rewrite every method) only
            // loses that feature, never the whole mod.
            var harmony = new Harmony("se2.gridrobotics");
            foreach (var t in Assembly.GetExecutingAssembly().GetTypes())
            {
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                if (t.GetCustomAttribute<FeatureAttribute>() is { } f && !Features.On(f.Name)) continue;   // (its feature is off)
                try { harmony.CreateClassProcessor(t).Patch(); }
                catch (Exception e) { ModLog.Error("patch " + t.Name, e); }
            }
            ModLog.Write("patches applied: " + string.Join(", ", Harmony.GetAllPatchedMethods().Select(m => m.DeclaringType?.Name + "." + m.Name)));
            if (Tuning.B("stutter_probe", true))   // (the hand cannon's stutter with the plugin, what its frames were)
            {
                try { StutterProbe.Install(harmony); }
                catch (Exception e) { ModLog.Error("stutter probe", e); }
            }
            if (Features.On(Features.GridNpcs)) GridNpc.Load();
        }
        catch (Exception e) { ModLog.Error("plugin start", e); }
    }

    public void Dispose() => ScriptMods.Unload();
}

[HarmonyPatch(typeof(Session), nameof(Session.Update), typeof(bool))]
static class SessionUpdatePatch
{
    static bool _serverSeen;

    /// <summary>
    /// Entities are spawned and removed at the start of the server's frame, so the engine's replication sees them
    /// inside the frame (removing entities after the frame has finished trips its bookkeeping and can freeze it).
    /// </summary>
    static bool IsServer(Session s) =>
        s.TryGet<Keen.Game2.Simulation.GameSystems.Explosions.IExplosions>() is not null &&
        s.TryGet<Keen.Game2.Client.UI.InGame.SessionInGameUISessionComponent>() is null;

    static void Prefix(Session __instance)
    {
        try
        {
            if (IsServer(__instance))
            {
                var s = __instance;
                TickWatch.Begin();   // (a long tick is told with what was in it: RoboBrain.cs)
                PhysicsMaterialGuard.ServerTick(s);   // (after an unknown physics material: which grid carries it)
                if (Features.On(Features.OrbitalApi))
                {
                    RoboBrain.Time("beacons", () => BeaconBlock.ServerUpdate(s), true);  // thrown orbital beacons: the bulb light block on the game's physics
                    RoboBrain.Time("turret warp", () => TurretWarp.ServerUpdate(s), true);   // the Turret Warp: a turret taken off its pad and put up where the beacon lay, and back
                    RoboBrain.Time("ship warp", () => ShipWarp.ServerUpdate(s), true);   // Grid Warp N: the grid Grid Warper N is on, warped in above the beacon (a powered-on grid mech: stood there)
                    RoboBrain.Time("grid warp remote", () => WarpRemote.ServerUpdate(s), true);   // the Grid Warp Remote's rounds: the grid picked warped in where its holder looked
                }
                if (Features.On(Features.HostileShips))
                    RoboBrain.Time("hostile ships", () => HostileShips.ServerUpdate(s), true);   // ships from the player's blueprints, flown
                if (Features.On(Features.ArtilleryArcs))
                    RoboBrain.Time("artillery arcs", () => GridRobotics.FutureTech.Ballistics.ServerTick(s), true);   // gravity where falling shells and their turrets are
                if (Features.On(Features.GrenadeWeapons))
                    RoboBrain.Time("grenades", () => GrenadeWeapons.ServerUpdate(s), true);   // the grenade weapons' shots thrown, their grenades watched
                if (Features.On(Features.EnergyBlade))
                    RoboBrain.Time("energy blades", () => EnergyBlade.ServerUpdate(s), true);   // the Energy Blades' cuts (blocks broken off and split away)
                if (Features.On(Features.GuidedRockets))
                    GuidedRockets.ServerUpdate(s);   // who the player is, for their guided rockets
                if (Features.On(Features.GridNpcs))
                {
                    RoboBrain.Time("soldiers", () => Humanoids.ServerUpdate(s), true);   // the game's own NPCs the NPC Spawners bring
                    RoboBrain.Time("grid npcs", () => GridNpc.ServerUpdate(s), true);    // grids named "NPC: <name>" become NPC designs; puppets report where they are
                }
                TickWatch.GameStart();
            }
            // the client's own session: the rig editor's hologram is made, moved and removed here (its entities, before
            // the frame's jobs run)
            else if (ReferenceEquals(World.Client, __instance) && Features.On(Features.GridNpcs)) RigStage.ClientUpdate(__instance);
        }
        catch (Exception e) { ModLog.Error("server spawns", e); }
    }

    static void Postfix(Session __instance)
    {
        try
        {
            if (IsServer(__instance))
            {
                TickWatch.GameEnd();
                if (!_serverSeen) { _serverSeen = true; ModLog.Write("server session found"); }
                World.Server = __instance;
                RoboBrain.ServerTick(__instance);
                TickWatch.End();
            }
        }
        catch (Exception e) { ModLog.Error("server update", e); }
    }
}

/// <summary>
/// The client world is closing (exit to menu or quitting the game): the mod forgets its state.
/// </summary>
[HarmonyPatch(typeof(UI3DSessionComponent), "Destroy")]
static class UI3DDestroyPatch
{
    static void Prefix(UI3DSessionComponent __instance)
    {
        try
        {
            if (World.UI3D != __instance) return;
            RoboBrain.OnWorldClosed();
            World.UI3D = null;
            World.Render = null;
            ModLog.Write("client world closed");
        }
        catch (Exception e) { ModLog.Error("world close", e); }
    }
}

[HarmonyPatch(typeof(UI3DSessionComponent), nameof(UI3DSessionComponent.UpdateTransform))]
static class UI3DUpdatePatch
{
    static FieldInfo _renderFieldRef;
    static FieldInfo RenderField => _renderFieldRef ??= AccessTools.Field(typeof(UI3DSessionComponent), "_renderContracts");
    static FieldInfo _playersFieldRef;
    static FieldInfo PlayersField => _playersFieldRef ??= AccessTools.Field(typeof(UI3DSessionComponent), "_players");
    static int _errors;

    static void Postfix(UI3DSessionComponent __instance)
    {
        try
        {
            if (World.UI3D != __instance)
            {
                if (World.UI3D != null) RoboBrain.OnWorldClosed();
                World.UI3D = __instance;
                World.Render = (RenderContracts)RenderField.GetValue(__instance);
                World.Players = (ClientPlayersSessionComponent)PlayersField.GetValue(__instance);
                World.Client = Keen.VRage.Core.Game.Components.GameEntityExtensions.GetSession(__instance);
                ModLog.Write("client world attached");
            }
            RoboBrain.ClientTick();
            GridRobotics.Game.RigUi.ClientTick();   // (the rig editor, while its terminal tab is open)
            GridRobotics.Game.ReticleKeeper.Tick();  // (the crosshair never left hidden after a mech's cockpit)
        }
        catch (Exception e)
        {
            if (_errors++ < 20) ModLog.Error("client tick", e);
        }
    }
}
