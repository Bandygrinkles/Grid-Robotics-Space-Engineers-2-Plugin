using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The game's own saved blueprints read as designs for the rig editor. A game blueprint is a folder under the game's
/// Blueprints folder with grid.json.vrb and snapshot.vrb: the very files a design's blueprint keeps, named with .vrb
/// (BundleStore.LoadGame maps the names). Imported: its grids are spawned still, high over the player, looked over as a
/// pasted mech is (Analyze: its parts, joints, limbs), kept as a design with the blueprint itself as its bundle, and
/// removed again. With no joints it is one part: the body alone.
/// </summary>
public static partial class GridNpc
{
    internal static string GameBlueprintsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "AppData", "Blueprints");

    /// <summary>The names of the game blueprints the player saved (a folder listing; any thread).</summary>
    internal static List<string> GameBlueprints()
    {
        try
        {
            if (!Directory.Exists(GameBlueprintsDir)) return new();
            return Directory.GetDirectories(GameBlueprintsDir)
                .Where(d => File.Exists(Path.Combine(d, "grid.json.vrb")) || File.Exists(Path.Combine(d, "grid.json")))
                .Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) { ModLog.Error("rig editor: the game's blueprints", e); return new(); }
    }

    sealed class Import { public string Name; public List<Entity> Grids; public long Frame; public BundleStore Store; public int Version, Build; }
    static readonly List<Import> Imports = new();   // simulation thread

    /// <summary>Simulation thread: a game blueprint spawned to be read as a design (ImportTick finishes it).</summary>
    internal static void ImportBlueprint(Session server, string name)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
            if (Imports.Any(x => x.Name == name)) { Notices.Enqueue($"'{Hud.Name(name)}' is being read already"); return; }
            string dir = Path.Combine(GameBlueprintsDir, name);
            var (ver, build) = BundleStore.CurrentGameVersion();
            var store = BundleStore.LoadGame(dir, ver, build);
            if (store == null) { Notices.Enqueue($"'{Hud.Name(name)}': its blueprint files can't be read"); return; }
            var readClock = System.Diagnostics.Stopwatch.StartNew();
            var bundle = store.Read();
            long readMs = readClock.ElapsedMilliseconds;
            var spawner = server.TryGet<IEntitySpawner>();
            var roots = bundle.RootBuilders;
            if (spawner == null || roots.Length == 0) { Notices.Enqueue($"'{Hud.Name(name)}': its blueprint is empty"); return; }
            int blocks = 0;
            for (int i = 0; i < roots.Length; i++) blocks += roots[i].TryGetOB<HierarchyComponent, HierarchyComponentObjectBuilder>()?.Children?.Count ?? 0;
            int cap = RigMaxBlocks;   // (any size the game pastes; tuning.ini rig_max_blocks)
            if (blocks > cap) { Notices.Enqueue($"'{Hud.Name(name)}': {blocks} blocks, too many to read as a design (over {cap}: tuning.ini rig_max_blocks)"); return; }
            var player = GkPlayer(server);
            if (player == null) { Notices.Enqueue($"'{Hud.Name(name)}': no player to read it over"); return; }   // (the blueprint's own saved spot could be anywhere)
            var at = player.Data.GetWorldTransform().Position;
            var gv = GravityField.At(server, at);
            var up = gv.LengthSquared() > 0.25f ? -Vector3.Normalize(gv) : Vector3.Up;
            // (high over the player, where nothing stands: 400 m and its own reach, so a big ship's far end isn't in the ground)
            var baseWT = roots[0].GetWorldTransform();
            float reach = 0f;
            for (int i = 0; i < roots.Length; i++)
            {
                float far = 0f;
                var kids = roots[i].TryGetOB<HierarchyComponent, HierarchyComponentObjectBuilder>()?.Children;
                if (kids != null)
                    foreach (var kid in kids)
                    {
                        var ct = kid.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>();
                        if (ct != null) far = MathF.Max(far, ((Vector3)ct.Transform.Position).Length());
                    }
                reach = MathF.Max(reach, ((Vector3)WorldTransform.GetRelativeTransform(roots[i].GetWorldTransform(), baseWT).Position).Length() + far + 3f);
            }
            var hold = new WorldTransform(at + (Vector3D)(up * (400f + reach)), Quaternion.Identity);
            for (int i = 0; i < roots.Length; i++)
            {
                var r = WorldTransform.GetRelativeTransform(roots[i].GetWorldTransform(), baseWT);
                roots[i].GetWorldTransform() = new RelativeTransform((Vector3)r.Position, r.Orientation) * hold;
                var gb = new GridBuilder(server, roots[i]);
                gb.SetMotionType(BodyArgs.Motion.Dynamic);   // (as the GK copy is spawned: its joints join; held still below)
                gb.SetDampeners(false);
            }
            var spawnClock = System.Diagnostics.Stopwatch.StartNew();
            var ents = spawner.SpawnBundle(bundle);
            TickWatch.Note($"the game blueprint '{name}' spawned to be read ({blocks} blocks: read {readMs} ms, the game's spawn call {spawnClock.ElapsedMilliseconds} ms)");
            var grids = ents.Where(e => e.TryGet<CubeGridComponent>() != null).ToList();
            if (grids.Count == 0) { Notices.Enqueue($"'{Hud.Name(name)}': nothing was built from its blueprint"); return; }
            foreach (var g in grids)
            {
                GkGrids.Add(g);   // (never taken for a mech to make while it stands there)
                g.Data.TryRemove<IsSimulated>();   // (held still while it is read)
                try { var cg = g.TryGet<CubeGridComponent>(); if (cg != null && cg.GridIsTurnedOn) cg.SetGridPower(false); } catch { }   // (switched off: nothing on it acts)
            }
            Imports.Add(new Import { Name = name, Grids = grids, Frame = _frame, Store = store, Version = ver, Build = build });
            if (blocks > 4000) Notices.Enqueue($"'{Hud.Name(name)}' is being read as a design ({blocks} blocks): a few seconds");
            ModLog.Write($"rig editor: the game blueprint '{name}' is spawned to be read as a design ({grids.Count} grid(s), {blocks} block(s), {400f + reach:0} m over the player)");
        }
        catch (Exception e) { ModLog.Error($"rig editor: importing the game blueprint '{name}'", e); Notices.Enqueue($"'{Hud.Name(name)}' couldn't be imported (see the log)"); }
    }

    /// <summary>Each tick: an import whose grids have joined on their joints (looked at from 10 frames on, up to 3 s: a joint
    /// joins a few frames after the spawn) is looked over, kept as a design under a name of its own, and removed.</summary>
    static void ImportTick(Session server)
    {
        for (int i = Imports.Count - 1; i >= 0; i--)
        {
            var im = Imports[i];
            if (_frame - im.Frame < 10) continue;
            if ((_frame - im.Frame) % 10 != 0 && _frame - im.Frame < 180) continue;   // (every tenth frame while its joints join: Analyze walks every block)
            bool done = false;
            try
            {
                var live = im.Grids.Where(Live).ToList();
                var main = live.FirstOrDefault(g => BlocksOf(g).Any(b => Find<SeatComponent>(b) != null)) ?? live.OrderByDescending(g => BlocksOf(g).Count).FirstOrDefault();
                if (main == null) { Notices.Enqueue($"'{Hud.Name(im.Name)}': its grids are gone"); done = true; continue; }
                // (grids of the blueprint no joint reaches come in as fixed parts, docked to the one they are on or nearest; a
                // joint may still be joining: looked at again while any came in so, up to 3 s)
                var (design, order) = Analyze(server, main, im.Name, out _, quiet: true, also: live);
                if ((order.Count < live.Count || design.ByTouch > 0) && _frame - im.Frame < 180) continue;
                done = true;
                // (a design of that name already (a mech captured as one): this one gets its own name, never over it)
                string dname = Designs.ContainsKey(im.Name) && !(Designs[im.Name].Bundle is BundleStore bs && ReferenceEquals(bs, im.Store)) ? im.Name + " (BP)" : im.Name;
                design.Name = dname; design.GameVersion = im.Version; design.GameBuild = im.Build;
                design.Bundle = im.Store;
                im.Store.SaveTo(BundleDir(design.Name));
                Save(design);
                string note = (order.Count < live.Count ? $" ({live.Count - order.Count} grid(s) of it never joined: left out)" : "")
                            + (design.ByTouch > 0 ? $" ({design.ByTouch} grid(s) of it docked, locked on or lying in it: fixed parts, riding along)" : "");
                ModLog.Write($"rig editor: the game blueprint '{im.Name}' is the design '{dname}' now: {design.Parts.Count} part(s) of {live.Count} grid(s), {Count(design)} block(s), {design.Height:0.00} m tall, {_frame - im.Frame} frames after its spawn{note} (its grids removed again)");
                Notices.Enqueue($"'{Hud.Name(dname)}' is in the editor's Blueprints now ({design.Parts.Count} part(s){note})");
            }
            catch (Exception e) { done = true; ModLog.Error($"rig editor: reading the game blueprint '{im.Name}'", e); Notices.Enqueue($"'{Hud.Name(im.Name)}' couldn't be read as a design (see the log)"); }
            finally
            {
                if (done) { Imports.RemoveAt(i); foreach (var g in im.Grids) GkGrids.Remove(g); DeleteCaptured(server, im.Grids); }
            }
        }
    }
}
