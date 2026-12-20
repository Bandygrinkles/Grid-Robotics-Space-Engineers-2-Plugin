using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core;
using Keen.VRage.Core.Model;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Game.Client.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Materials;
using GridRobotics.Core;

namespace GridRobotics.FutureTech;

/// <summary>
/// A block's light menu lights its moving parts too (client): the game's lit-material swap (ColoringMaterialSwapper, the
/// light menu's) lights only the block's own models, never a turret's head or anything else that turns or spins on it.
/// For every block with a light menu and moving parts (any mod's), the mesh parts its swap lists are lit the same way on
/// those parts: the swap's lit material, a runtime copy in the menu's colour, its brightness times the swap's own
/// multiplier, while the block works; while it doesn't, they wear their own look. A turret's head parts are drawn by
/// block renderers of their own (BlockSubpartRenderComponent: no model renderer, which is why v0.4's first tries found
/// none): those get the glow as the game's swap gives it to the block, as material replacements on that renderer (kept
/// through paint and rebuilds); parts with a plain model renderer (a spinning oculus) get it on their model. A mod lists its moving parts' glow in
/// its light's swap (WorkingReplacementsMeshParts) for this; on the block's own models those names match nothing, so
/// without the plugin the menu changes nothing there. Found every 2 s; a part whose model the game remakes is dressed again.
/// </summary>
public static class TurretGlow
{
    const double ScanEvery = 2;
    const double DressGap = 0.1;   // s: the glow changes at most this often (a slider being dragged)

    /// <summary>A lit glow's look: the cache key of the runtime materials (as the game's swap keys its own).</summary>
    sealed record GlowKey(ColorSRGB Color, float Brightness, MaterialDefinition Template) : IAssignableToDefinition<PBREmissiveMaterialDefinition>
    {
        public void AssignToDefinition(PBREmissiveMaterialDefinition definition)
        {
            definition.EmissiveColor = Color;
            definition.EmissivityMultiplier = Brightness;
        }
    }

    sealed class Lit
    {
        public Entity Block;
        public ColoringMaterialSwapperDefinition Swap;
        public List<Entity> Parts = new();          // its moving parts drawn with a model
        public Dictionary<Entity, ModelEntity> Dressed = new();   // the render model each was dressed on
        public Dictionary<Entity, ResourceHandle<ModelAsset>> DressedAsset = new();   // a block-rendered part's model then
        public GlowKey Worn;                         // what they wear (null: their own look; its Template null: each part's own)
        public List<SharedRuntimeMaterialHandle<PBREmissiveMaterialDefinition>> Materials = new();   // the runtime copies worn
        public Dictionary<StringId, MaterialDefinition> ByPart;   // each glow mesh part: what it wears now
        public bool HasMaterial;
        public double WornAt, PartsAt;
        public bool Failed;
    }

    static readonly Dictionary<Entity, Lit> Blocks = new();
    static CachedRuntimeMaterialsFactory<PBREmissiveMaterialDefinitionObjectBuilder, PBREmissiveMaterialDefinition, GlowKey> _factory;
    static double _scanAt;
    static int _errors;
    static readonly HashSet<string> Told = new();

    // (the light menu's swapper keeps its definition in a field of its own, hiding its base class's field of the same name:
    // read through the base class that one was never the light's, and no turret was found)
    static AccessTools.FieldRef<ColoringMaterialSwapperComponent, ColoringMaterialSwapperDefinition> _defRef;
    static ColoringMaterialSwapperDefinition DefOf(ColoringMaterialSwapperComponent c) =>
        (_defRef ??= AccessTools.FieldRefAccess<ColoringMaterialSwapperComponent, ColoringMaterialSwapperDefinition>("_definition"))(c);

    /// <summary>Client frame.</summary>
    public static void ClientTick(double now)
    {
        if (_errors >= 5) return;
        try
        {
            var client = World.Client;
            if (client == null) return;
            Scan(client, now);
            List<Entity> gone = null;
            foreach (var l in Blocks.Values)
            {
                if (!Alive(l.Block)) { (gone ??= new()).Add(l.Block); continue; }
                if (l.Failed) continue;
                try { Dress(l, now); }
                catch (Exception e)
                {
                    l.Failed = true;
                    ModLog.Write($"turret glow: a block's moving parts can't be lit ({e.GetType().Name}: {e.Message}); left in their own look");
                    Undress(l);
                }
            }
            if (gone != null) foreach (var b in gone) { Release(Blocks[b]); Blocks.Remove(b); }
        }
        catch (Exception e)
        {
            ModLog.Error("turret glow", e);
            if (++_errors >= 5) { ModLog.Write("turret glow: stopped after 5 errors (moving parts in their own look)"); Clear(); }
        }
    }

    /// <summary>Every block with a light menu (its swap) and moving parts that its swap names parts for.</summary>
    // ---- finding them: a few blocks a frame (a big station has tens of thousands: all at once cost ~0.6 s every 2 s)
    const int PerFrame = 1500;
    static readonly Queue<Entity> Pending = new();
    static int _found, _checked, _lit, _withSwap, _withNames, _withParts, _round;
    static bool _fromLights;
    static int _toldCount = -1;

    /// <summary>Each frame: up to PerFrame blocks looked at; once they're all looked at, after ScanEvery, the next round.</summary>
    static void Scan(Session client, double now)
    {
        if (Pending.Count == 0)
        {
            if (now < _scanAt) return;
            _scanAt = now + ScanEvery;
            // (the blocks with a light: the session's own list of them if it has one, else every grid's blocks; the
            // session's list of the light swap's holders came back empty, as did each block's TryGet of it)
            var lights = client.GetEntitiesOfType<LightComponent>().ToList();
            _fromLights = lights.Count > 0;
            foreach (var e in _fromLights ? lights : AllBlocks(client)) Pending.Enqueue(e);
            if (_round > 1 && Blocks.Count != _toldCount)
            {
                _toldCount = Blocks.Count;
                ModLog.Write($"turret glow: {Blocks.Count} block(s) with a light menu and moving parts lit by it");
            }
            if (_round++ == 1)
                Tell("scan", $"turret glow: a round looked at {_checked} block(s) ({(_fromLights ? "the session's lights" : "every grid's blocks")}): " +
                             $"{_lit} with a light, {_withSwap} with a light swap, {_withNames} naming mesh parts, {_withParts} with moving parts");
            _checked = _lit = _withSwap = _withNames = _withParts = 0;
        }
        for (int i = 0; i < PerFrame && Pending.Count > 0; i++) Look(Pending.Dequeue(), now);
    }

    static void Look(Entity block, double now)
    {
        _checked++;
        if (Blocks.TryGetValue(block, out var known))
        {
            if (now - known.PartsAt > 10) { known.Parts = MovingParts(block); known.PartsAt = now; }   // (rebuilt heads)
            return;
        }
        if (!Alive(block) || block.TryGet<LightComponent>() == null) return;
        _lit++;
        var swapper = SwapperOf(block);
        if (swapper == null)
        {
            if (MovingParts(block).Count > 0)
                Tell("no-swap", "turret glow: a block with a light and moving parts has no light swap of its own; its components: " +
                                string.Join(", ", block.Components.Select(c => c?.GetType().Name)));
            return;
        }
        _withSwap++;
        var swap = DefOf(swapper);
        if (swap == null || swap.WorkingReplacementsMeshParts.Count == 0) return;
        _withNames++;
        var parts = MovingParts(block);
        if (parts.Count == 0) return;
        _withParts++;
        Blocks[block] = new Lit { Block = block, Swap = swap, Parts = parts, PartsAt = now };
        Tell("found", $"turret glow: blocks with a light menu and moving parts are lit by it (the first: {parts.Count} moving part(s), " +
                      $"{swap.WorkingReplacementsMeshParts.Count} glow part name(s))");
    }

    /// <summary>A block's light swap: among its components by type (asked for by its own type it isn't found).</summary>
    static ColoringMaterialSwapperComponent SwapperOf(Entity block)
    {
        foreach (var c in block.Components)
            if (c is ColoringMaterialSwapperComponent s) return s;
        return null;
    }

    /// <summary>Every block of every grid in a session (a grid's blocks: its hierarchy's children that are blocks).</summary>
    static IEnumerable<Entity> AllBlocks(Session session)
    {
        foreach (var grid in session.GetEntitiesOfType<CubeGridComponent>().ToList())
        {
            var kids = grid.TryGet<HierarchyComponent>()?.Children;
            if (kids == null) continue;
            foreach (var c in kids.ToList())
                if (c != null && c.TryGet<CubeBlockComponent>() != null) yield return c;
        }
    }

    /// <summary>A block's descendants drawn with a model of their own (its turning and spinning parts), the block not.</summary>
    static List<Entity> MovingParts(Entity block)
    {
        var list = new List<Entity>();
        void Walk(Entity e, int depth)
        {
            if (depth > 8) return;
            var kids = e.TryGet<HierarchyComponent>()?.Children;
            if (kids == null) return;
            foreach (var c in kids)
            {
                if (c == null) continue;
                if (SubOf(c) != null || ModelRenderOf(c) != null) list.Add(c);
                Walk(c, depth + 1);
            }
        }
        Walk(block, 0);
        return list;
    }

    static void Dress(Lit l, double now)
    {
        var light = l.Block.TryGet<LightComponent>();
        bool on = Working(l.Block) && light != null;
        GlowKey want = null;
        if (on)
        {
            float bright = light.LightBrightness * l.Swap.BrightnessMultiplier;
            want = new GlowKey(light.LightColor.ToSRGB(), bright, null);
        }
        bool same = want == null ? l.Worn == null : l.Worn != null && l.Worn.Color.Equals(want.Color) && l.Worn.Brightness == want.Brightness;
        bool remade = l.Parts.Any(p => Alive(p) && Remade(l, p));
        if (same && !remade) return;
        if (!same && !remade && want != null && l.Worn != null && now < l.WornAt + DressGap) return;

        // each glow part in a runtime copy of its own lit material (the swap's for it: the light bulb's glow, or a mod's
        // own, e.g. Future Tech's Mandelbrot oculi in their picture, one material for every part had put the bulb's flat
        // glow on them) in the menu's colour; a lit material that isn't an emissive goes on as it is (as the swap does)
        var old = l.Materials;
        bool hadOld = l.HasMaterial && !same;
        Dictionary<StringId, MaterialDefinition> byPart = null;
        if (want != null)
        {
            if (same && l.HasMaterial) byPart = l.ByPart;
            else
            {
                byPart = new();
                var made = new Dictionary<MaterialDefinition, MaterialDefinition>();
                var handles = new List<SharedRuntimeMaterialHandle<PBREmissiveMaterialDefinition>>();
                foreach (var kv in l.Swap.WorkingReplacementsMeshParts)
                {
                    var template = kv.Value;
                    if (template == null) continue;
                    if (!made.TryGetValue(template, out var lit))
                    {
                        if (template is PBREmissiveMaterialDefinition pbr)
                        {
                            _factory ??= new CachedRuntimeMaterialsFactory<PBREmissiveMaterialDefinitionObjectBuilder, PBREmissiveMaterialDefinition, GlowKey>();
                            var h = _factory.Create(want with { Template = pbr }, pbr);
                            handles.Add(h);
                            lit = h.Material;
                        }
                        else lit = template;
                        made[template] = lit;
                    }
                    byPart[kv.Key] = lit;
                }
                l.Materials = handles;
                l.ByPart = byPart;
                l.HasMaterial = true;
            }
        }
        foreach (var p in l.Parts)
        {
            if (!Alive(p)) continue;
            var sub = SubOf(p);
            if (sub != null)
            {
                var r = RendererOf(sub);
                if (r == null) continue;
                var full = r.CurrentFullModelHandle;
                if (byPart == null) r.SetMaterialReplacements(l, null);
                else
                {
                    var pairs = ImmutableArray.CreateRange(byPart.Select(kv => new MeshPartMaterialPair(kv.Key, kv.Value)));
                    var map = new Dictionary<ResourceHandle<ModelAsset>, ImmutableArray<MeshPartMaterialPair>> { [full] = pairs };
                    var damaged = r.CurrentDamagedModelHandle;
                    if (!damaged.Equals(full) && !damaged.Equals(default(ResourceHandle<ModelAsset>))) map[damaged] = pairs;
                    r.SetMaterialReplacements(l, map);
                }
                l.DressedAsset[p] = full;
                continue;
            }
            var m = Model(p);
            if (!m.IsValid) continue;
            foreach (var key in l.Swap.WorkingReplacementsMeshParts.Keys)
            {
                if (byPart != null && byPart.TryGetValue(key, out var mat)) m.SetMaterial(key, mat);
                else m.ResetMaterial(key);
            }
            l.Dressed[p] = m;
        }
        if (hadOld) foreach (var h in old) h.Dispose();   // (after the new ones are on, as the game's swap does)
        if (want == null) { l.HasMaterial = false; l.Materials = new(); l.ByPart = null; }
        l.Worn = want;
        l.WornAt = now;
        if (want != null) Tell("lit", $"turret glow: moving parts lit by their light menu (sRGB {want.Color.R},{want.Color.G},{want.Color.B}, x{want.Brightness:0.#})");
    }

    static void Undress(Lit l)
    {
        foreach (var p in l.Parts)
        {
            try
            {
                var sub = SubOf(p);
                if (sub != null) { RendererOf(sub)?.SetMaterialReplacements(l, null); continue; }
                var m = Model(p);
                if (!m.IsValid) continue;
                foreach (var key in l.Swap.WorkingReplacementsMeshParts.Keys) m.ResetMaterial(key);
            }
            catch { }
        }
        Release(l);
    }

    static void Release(Lit l)
    {
        if (l.HasMaterial) foreach (var h in l.Materials) { try { h.Dispose(); } catch { } }
        l.Materials = new();
        l.ByPart = null;
        l.HasMaterial = false;
        l.Worn = null;
    }

    public static void Clear()
    {
        foreach (var l in Blocks.Values) Release(l);
        Blocks.Clear();
        Pending.Clear();
        _toldCount = -1;
        _round = 0;
        _errors = 0;
    }

    static ModelEntity Model(Entity e) => ModelRenderOf(e)?.RenderModelEntity ?? default;

    /// <summary>A part's plain model renderer (asked for by type a derived one may not be found: its components looked at).</summary>
    static ModelRenderBaseComponent ModelRenderOf(Entity e)
    {
        if (e == null) return null;
        var r = e.TryGet<ModelRenderBaseComponent>();
        if (r != null) return r;
        foreach (var c in e.Components) if (c is ModelRenderBaseComponent m) return m;
        return null;
    }

    /// <summary>A part drawn as a piece of its block (a turret head's look and glow parts).</summary>
    static BlockSubpartRenderComponent SubOf(Entity e)
    {
        if (e == null) return null;
        foreach (var c in e.Components) if (c is BlockSubpartRenderComponent s) return s;
        return null;
    }

    static AccessTools.FieldRef<BlockSubpartRenderComponent, BlockModelRenderer> _rendererRef;
    static BlockModelRenderer RendererOf(BlockSubpartRenderComponent s) =>
        (_rendererRef ??= AccessTools.FieldRefAccess<BlockSubpartRenderComponent, BlockModelRenderer>("_renderer"))(s);

    /// <summary>Whether a dressed part's model was made again since (a plain one: a new render model; a block-rendered one:
    /// another model, e.g. a build stage; its renderer keeps the replacements through everything else).</summary>
    static bool Remade(Lit l, Entity p)
    {
        var sub = SubOf(p);
        if (sub != null)
        {
            var r = RendererOf(sub);
            return r != null && (!l.DressedAsset.TryGetValue(p, out var a) || !a.Equals(r.CurrentFullModelHandle));
        }
        return !Model(p).Id.Equals(l.Dressed.TryGetValue(p, out var m) ? m.Id : default);
    }

    static bool Alive(Entity e) => e != null && e.Scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e);

    static bool Working(Entity block) => !block.Data.Has<DisabledTag>() && !block.Data.Has<StagingTag>();

    static void Tell(string key, string line) { if (Told.Add(key)) ModLog.Write(line); }
}
