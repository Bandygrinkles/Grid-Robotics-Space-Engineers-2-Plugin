using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Signal Jammer. It is the game's small antenna, ids swapped (tools/signaljammer/make_signal_jammer.py).
///
/// Its targets are typed in its name: "Signal Jammer: Pirate Frigate, Raider 2" (the names after the colon, commas between),
/// or a name of its own with no colon (then that name is the target). Once a second each working jammer switches off the
/// antennas (only antenna blocks) of grids of those names that are hostile to its owner, while it is within that antenna's
/// own range. An antenna it switched off carries " [jammed]" in its name, so the jam outlives a save; one no working jammer
/// holds any more is switched back on and its name put back. Antennas that were already off are left as they are.
/// </summary>
static class SignalJammer
{
    /// <summary>The Signal Jammer's block (its powerable block definition).</summary>
    internal static readonly Guid JammerBlock = new("8dd8c565-0c03-90c3-ed09-b748046ebd5f");
    const string Mark = " [jammed]";
    const string DefaultName = "Signal Jammer";
    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    static double _next;
    static bool _toldFirst;

    sealed class Jammer
    {
        public Entity Block, Grid; public Vector3D At; public IdentityId Owner; public string[] Names; public string Label;
    }

    static bool IsJammer(Entity blk) => blk?.TryGet<CubeBlockComponent>()?.Definition?.Guid == JammerBlock;

    /// <summary>The grid names a jammer's name targets (none: it jams nothing).</summary>
    internal static string[] TargetsOf(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return Array.Empty<string>();
        int colon = name.IndexOf(':');
        string list = colon >= 0 ? name[(colon + 1)..] : name.Equals(DefaultName, StringComparison.OrdinalIgnoreCase) ? "" : name;
        return list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
    }

    internal static void Clear() { _next = 0; _toldFirst = false; _released = false; }
    static bool _released;

    /// <summary>The feature off (features.ini): every antenna a jammer switched off (marked in its name) back on, once a
    /// world, so none stays jammed with nothing left to let it go.</summary>
    internal static void ReleaseAll(Session server)
    {
        if (_released) return;
        _released = true;
        int n = 0;
        foreach (var a in server.GetEntitiesOfType<AntennaComponent>())
        {
            try
            {
                var fb = OrbitalRelay.Find<FunctionalBlockComponent>(a);
                var pb = OrbitalRelay.Find<PowerableBlockComponent>(a);
                string raw = fb?.DisplayName.RawText ?? "";
                if (fb == null || pb == null || !raw.EndsWith(Mark, StringComparison.Ordinal)) continue;
                fb.DisplayName = new LocalizableText(raw[..^Mark.Length]);
                if (!pb.Enabled) pb.Enabled = true;
                n++;
            }
            catch { }
        }
        if (n > 0) ModLog.Write($"signal jammer: the feature is off: {n} jammed antenna(s) switched back on");
    }

    internal static void ServerTick(Session server)
    {
        double now = Clock.Elapsed.TotalSeconds;
        if (now < _next) return;
        _next = now + 1.0;
        var relations = server.TryGet<Keen.Game2.Simulation.GameSystems.Relations.IRelations>();
        var jammers = new List<Jammer>();
        var antennas = new List<Entity>();
        foreach (var e in server.GetEntitiesOfType<AntennaComponent>())
        {
            try
            {
                if (!Live(e)) continue;
                var grid = e.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                if (grid == null || GridNpc.IsEditorGrid(grid)) continue;   // (GK's copy on the editor's stage)
                antennas.Add(e);
                if (!IsJammer(e) || !OrbitalRelay.Working(e)) continue;
                var names = TargetsOf(OrbitalRelay.Find<FunctionalBlockComponent>(e)?.DisplayName.RawText);
                var owner = OwnerOf(e, grid);
                if (names.Length == 0 || !owner.HasValue) continue;
                jammers.Add(new Jammer { Block = e, Grid = grid, At = e.Data.GetWorldTransform().Position, Owner = owner.Value, Names = names,
                                         Label = grid.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "its grid" });
            }
            catch { }
        }
        foreach (var a in antennas)
        {
            try
            {
                var fb = OrbitalRelay.Find<FunctionalBlockComponent>(a);
                var pb = OrbitalRelay.Find<PowerableBlockComponent>(a);
                if (fb == null || pb == null) continue;
                // (a jammer isn't jammed: two naming each other's grid switched each other off and on every second)
                if (IsJammer(a)) continue;
                string raw = fb.DisplayName.RawText ?? "";
                if (raw.Length == 0) raw = fb.DisplayName.ToString() ?? "";   // (a block of the game's own default name: that name, as shown)
                bool marked = raw.EndsWith(Mark, StringComparison.Ordinal);
                var by = HeldBy(a, jammers, relations);
                if (by != null)
                {
                    if (!marked && pb.Enabled)
                    {
                        pb.Enabled = false;
                        fb.DisplayName = new LocalizableText(raw + Mark);
                        string target = GridName(a);
                        ModLog.Write($"signal jammer: '{target}''s antenna '{raw}' switched off by the jammer on '{by.Label}' ({(a.Data.GetWorldTransform().Position - by.At).Length():0} m from it, inside its range)");
                        RoboBrain.Notify($"Jammed: '{Hud.Name(target, 18)}''s antenna", Hud.Kind.Done);
                        if (!_toldFirst) { _toldFirst = true; ModLog.Write("signal jammer: a jammed antenna is switched off and carries \"[jammed]\" in its name until no jammer holds it; nothing else on its grid is touched"); }
                    }
                    else if (marked && pb.Enabled) pb.Enabled = false;   // (switched on again while still jammed: off again)
                }
                else if (marked)
                {
                    // (no working jammer holds it any more: back on, its own name back)
                    fb.DisplayName = new LocalizableText(raw[..^Mark.Length]);
                    if (!pb.Enabled) pb.Enabled = true;
                    ModLog.Write($"signal jammer: '{GridName(a)}''s antenna '{raw[..^Mark.Length]}' switched back on (no jammer holds it now)");
                }
            }
            catch (Exception e) { ModLog.Error("signal jammer: an antenna", e); }
        }
    }

    /// <summary>The working jammer that holds an antenna now: its grid is named on the jammer, hostile to the jammer's owner,
    /// and the jammer is within the antenna's own range (null: none).</summary>
    static Jammer HeldBy(Entity antenna, List<Jammer> jammers, Keen.Game2.Simulation.GameSystems.Relations.IRelations relations)
    {
        if (jammers.Count == 0 || relations == null) return null;
        var grid = antenna.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        var cg = grid?.TryGet<CubeGridComponent>();
        if (cg == null) return null;
        string shown = cg.DisplayName.ToString() ?? "", raw = cg.DisplayName.RawText ?? "";
        var owner = OwnerOf(antenna, grid);
        if (!owner.HasValue) return null;
        float range = OrbitalRelay.Find<AntennaComponent>(antenna)?.Definition?.MaxBroadcastRange ?? 0f;
        var at = antenna.Data.GetWorldTransform().Position;
        foreach (var j in jammers)
        {
            if (ReferenceEquals(j.Grid, grid) || ReferenceEquals(j.Block, antenna)) continue;
            if (!j.Names.Any(n => n.Equals(shown, StringComparison.OrdinalIgnoreCase) || n.Equals(raw, StringComparison.OrdinalIgnoreCase))) continue;
            if (relations.GetRelationFromOwners(j.Owner, owner.Value) != Keen.Game2.Simulation.GameSystems.Relations.RelationState.Hostile) continue;
            if ((at - j.At).LengthSquared() > (double)range * range) continue;
            return j;
        }
        return null;
    }

    /// <summary>A block's owner (else its grid's).</summary>
    static IdentityId? OwnerOf(Entity block, Entity grid) =>
        OrbitalRelay.Find<OwnershipComponent>(block)?.Owner ?? (grid != null ? OrbitalRelay.Find<OwnershipComponent>(grid)?.Owner : null);

    static string GridName(Entity block) =>
        block.TryGet<CubeBlockComponent>()?.Grid?.Entity?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "a grid";

    static bool Live(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }
}
