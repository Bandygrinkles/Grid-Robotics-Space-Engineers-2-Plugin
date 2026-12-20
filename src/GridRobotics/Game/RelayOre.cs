using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Client.WorldObjects.Voxels;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Voxels;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Ore through the Orbital Relays. The game shows a block ore detector's finds only from ships near the player (its client
/// runs the detection, for the ship the player flies, or one with an antenna and the detector's Broadcast on:
/// OreDetectionClientSessionComponent). Here every working ore detector on a ship a chain of the player's Orbital Relays
/// reaches (OrbitalRelay.ReachedShips and every grid joined to one) is kept detecting on the server (a subscriber of its
/// own, as the game's Event Controller is: OreDetectorBlockServerComponent turns its detector on while it has one) and its
/// finds are heard (OreDetectionAdded/Removed signals); the player's HUD shows each as the game's own ore marker (its type,
/// icon and colour, OreDetectorHUDConfiguration; its name the ore's, marked "(relay)"), wherever the player is in the
/// network, while the HUD draws (GPSMarkerRenderSessionComponent.DrawHUDMarkers: its list of the player's own GPS markers
/// given with these added, the saved list itself untouched). A find within MergeM of a marker the game itself shows (a
/// detector near the player) isn't shown twice. Single player (the server's finds are read in the same process).
/// </summary>
public static class RelayOre
{
    const double MergeM = 30;
    sealed class Watched
    {
        public Entity Block;
        public OreDetectorComponent Detector;
        public OreDetectorComponent.OreDetectionAddedSignal.ExternalApi Added;
        public OreDetectorComponent.OreDetectionRemovedSignal.ExternalApi Removed;
    }

    static readonly Dictionary<Entity, Watched> Detectors = new();   // (server thread)
    static readonly ConcurrentDictionary<(Entity, OreDetectionId), (VoxelMaterialDefinition Material, Vector3D At)> Finds = new();
    static volatile int _version;
    static int _tick, _loggedCount = -1, _loggedFinds = -1;

    // ================= the server: which detectors, their finds =================
    public static void ServerTick(Session server)
    {
        if (++_tick % 60 != 0) return;
        var want = new HashSet<Entity>();
        if (OrbitalRelay.InRange && OrbitalRelay.Required)
        {
            var grids = new HashSet<Entity>();
            foreach (var ship in OrbitalRelay.ReachedShips.ToList())
                foreach (var g in ShipWarp.Assembly(ship)) grids.Add(g);
            foreach (var e in server.GetEntitiesOfType<OreDetectorComponent>())
            {
                try
                {
                    var grid = e.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                    if (grid != null && grids.Contains(grid) && OrbitalRelay.Working(e)) want.Add(e);
                }
                catch { }
            }
        }
        foreach (var e in Detectors.Keys.Where(k => !want.Contains(k)).ToList()) Forget(e);
        foreach (var e in want)
            if (!Detectors.ContainsKey(e)) Watch(e);
        if (Detectors.Count != _loggedCount)
        {
            _loggedCount = Detectors.Count;
            ModLog.Write($"relay ore: {Detectors.Count} ore detector(s) on ships the relays reach feed the HUD");
        }
        if (Finds.Count != _loggedFinds && _tick % 600 == 0)
        {
            _loggedFinds = Finds.Count;
            ModLog.Write($"relay ore: {Finds.Count} deposit(s) found through the relays");
        }
    }

    static void Watch(Entity e)
    {
        try
        {
            var det = e.TryGet<OreDetectorComponent>();
            if (det == null) return;
            var w = new Watched { Block = e, Detector = det };
            w.Added = (_, id, deposit) => { Finds[(e, id)] = (deposit.Material, deposit.Bounds.Center); _version++; };
            w.Removed = (_, id, _) => { if (Finds.TryRemove((e, id), out _)) _version++; };
            OreDetectorComponent.OreDetectionAddedSignal.Subscribe(e, w.Added);
            OreDetectorComponent.OreDetectionRemovedSignal.Subscribe(e, w.Removed);
            det.AddSubscriber();   // (its block turns it on while it has a subscriber and works)
            Detectors[e] = w;
        }
        catch (Exception ex) { ModLog.Error("relay ore: watching a detector", ex); }
    }

    static void Forget(Entity e)
    {
        if (!Detectors.Remove(e, out var w)) return;
        try
        {
            OreDetectorComponent.OreDetectionAddedSignal.Unsubscribe(e, w.Added);
            OreDetectorComponent.OreDetectionRemovedSignal.Unsubscribe(e, w.Removed);
            if (w.Detector.SubscriberCount > 0) w.Detector.RemoveSubscriber();
        }
        catch { }
        foreach (var k in Finds.Keys.Where(k => k.Item1 == e).ToList()) Finds.TryRemove(k, out _);
        _version++;
    }

    public static void Clear()
    {
        foreach (var e in Detectors.Keys.ToList()) Forget(e);
        Finds.Clear();
        _version++;
        _loggedCount = -1; _loggedFinds = -1; _tick = 0;
        _built = -1; _marks = null; _combined = null;
    }

    // ================= the client: the finds as the game's ore markers =================
    [ThreadStatic] static bool _drawing;
    [ThreadStatic] static List<Vector3D> _shown;   // (where the game's own ore markers are, this draw)
    static int _built = -1;
    static List<GPSMarker> _marks;
    static ObservableList<GPSMarker> _combined;
    static ObservableList<GPSMarker> _base;
    static int _baseCount = -1, _combinedFor = -1;

    internal static void DrawStart(GPSMarkerRenderSessionComponent hud)
    {
        if (Finds.IsEmpty) return;
        _drawing = true;
        _shown ??= new List<Vector3D>();
        _shown.Clear();
        try
        {
            foreach (var d in OreDetectors(hud))
                foreach (var m in d.Markers) _shown.Add(m.Position);
        }
        catch { }
    }

    internal static void DrawEnd() => _drawing = false;

    /// <summary>The player's own GPS markers, with the relay's finds after them while the HUD draws.</summary>
    internal static ObservableList<GPSMarker> WhileDrawing(ObservableList<GPSMarker> own)
    {
        if (!_drawing || Finds.IsEmpty) return own;
        try
        {
            var marks = Marks();
            if (marks.Count == 0) return own;
            if (_combined == null || !ReferenceEquals(_base, own) || _baseCount != own.Count || _combinedFor != _built)
            {
                _combined = new ObservableList<GPSMarker>();
                foreach (var m in own) _combined.Add(m);
                foreach (var m in marks)
                    if (!_shown.Any(p => (p - m.Position).LengthSquared() < MergeM * MergeM)) _combined.Add(m);
                _base = own; _baseCount = own.Count; _combinedFor = _built;
            }
            return _combined;
        }
        catch (Exception e) { ModLog.Error("relay ore: markers", e); return own; }
    }

    /// <summary>A marker for each find (one per place and ore), made again when the finds change.</summary>
    static List<GPSMarker> Marks()
    {
        int v = _version;
        if (_marks != null && _built == v) return _marks;
        var defs = Singleton<DefinitionManager>.Instance;
        var hud = defs.GetConfiguration<OreDetectorHUDConfiguration>();
        var gps = defs.GetConfiguration<GPSMarkersConfiguration>();
        var names = defs.GetPostProcessor<VoxelMaterialGameDefinitionPostProcessor>();
        var list = new List<GPSMarker>();
        var seen = new HashSet<(VoxelMaterialDefinition, long, long, long)>();
        foreach (var ((_, id), f) in Finds)
        {
            if (!seen.Add((f.Material, (long)(f.At.X / 10), (long)(f.At.Y / 10), (long)(f.At.Z / 10)))) continue;
            string name;
            try { name = names.Get(f.Material).YieldType.DisplayName.EvaluateText(); } catch { name = "Ore"; }
            var info = hud.GetVoxelMaterialMarker(f.Material);
            list.Add(new GPSMarker(hud.OreDepositGPSType, name + " (relay)", string.Empty, f.At, info?.Icon ?? gps.DefaultIcon, info?.Color ?? gps.DefaultColor,
                                   alwaysShow: true, hidden: false, removeWithEntity: false, "relay-ore:" + id));
        }
        _marks = list;
        _built = v;
        return list;
    }

    static AccessTools.FieldRef<GPSMarkerRenderSessionComponent, HashSet<OreDetectorLocalHUDComponent>> _detectorsRef;
    static HashSet<OreDetectorLocalHUDComponent> OreDetectors(GPSMarkerRenderSessionComponent hud) =>
        (_detectorsRef ??= AccessTools.FieldRefAccess<GPSMarkerRenderSessionComponent, HashSet<OreDetectorLocalHUDComponent>>("_oreDetectors"))(hud);
}

/// <summary>The HUD drawing its markers: the relay's ore finds join them (RelayOre).</summary>
[Feature(Features.OrbitalApi)]
[HarmonyPatch(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers")]
static class RelayOreDrawPatch
{
    static void Prefix(GPSMarkerRenderSessionComponent __instance)
    {
        try { RelayOre.DrawStart(__instance); } catch { }
    }

    static Exception Finalizer(Exception __exception)
    {
        RelayOre.DrawEnd();
        return __exception;
    }
}

/// <summary>The player's GPS markers, read while the HUD draws: with the relay's ore finds after them (RelayOre).</summary>
[Feature(Features.OrbitalApi)]
[HarmonyPatch(typeof(GPSMarkersData), nameof(GPSMarkersData.GPSMarkers), MethodType.Getter)]
static class RelayOreMarkersPatch
{
    static void Postfix(ref ObservableList<GPSMarker> __result)
    {
        try { __result = RelayOre.WhileDrawing(__result); } catch { }
    }
}
