using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core;
using Keen.VRage.DCS.Components;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Mecha Brain. A 0.5 m block (sdkmod Assets/MechaBrain, tools/mechabrain). A grid mech with a working one on it
/// (built, switched on, powered) acts on its own as before. Without one, and no pilot in it, it stands by: held as a parked
/// mech is (its NPC's AI resting), and it picks no targets, fires nothing, uses no tools, follows no one, takes no orders,
/// doesn't fly. A pilot drives it as ever. Turrets on it are the game's own and work as on any grid. Tuning
/// grid_npc_brain_required=false lets every mech act on its own again.
/// </summary>
public static partial class GridNpc
{
    /// <summary>The Mecha Brain's block (tools/mechabrain/make_mecha_brain.py: stable_id("mecha-brain:Powerable"); it checks
    /// this file knows it).</summary>
    internal static readonly Guid BrainBlock = new("22d91fae-992d-26e5-2ecf-e83209b4306a");

    sealed partial class Body
    {
        public readonly List<(Entity Block, int Part)> Brains = new();   // its Mecha Brain blocks (on parts still on it)
        public bool Brain;                  // a working brain on it (none until one is seen; a change taken once it has lasted a moment)
        public bool BrainNow;               // ... as last read
        public bool Mindless = true;        // no working brain and no pilot: it stands by (Held), only a pilot moves it
        public string BrainWhy;             // why it has none working (logged, told)
        public double BrainAt = -100, BrainScanAt = -100, BrainChangedAt = -100, BrainFirstAt = -1;
        public bool BrainLogged;
    }

    static bool BrainRequired => Tuning.B("grid_npc_brain_required", true);
    static readonly ConcurrentDictionary<Entity, byte> BrainlessNpcs = new();   // body NPCs with no working brain (any thread)
    static double _brainToldAt = -100; static int _brainTold;

    /// <summary>Has this body NPC no working Mecha Brain (any thread)? Its orders wait for one.</summary>
    internal static bool HasNoBrain(Entity npc) => npc != null && BrainlessNpcs.ContainsKey(npc);

    static bool IsBrain(Entity blk) => blk?.TryGet<CubeBlockComponent>()?.Definition?.Guid == BrainBlock;

    /// <summary>No working brain on it (and the rule is on): its own AI may not act.</summary>
    static bool NoBrain(Body b) => BrainRequired && !b.Brain;

    static void FindBrains(Body b)
    {
        b.Brains.Clear();
        for (int i = 0; i < b.Grids.Length; i++)
        {
            if (b.Detached[i] || !Live(b.Grids[i])) continue;
            foreach (var blk in BlocksOf(b.Grids[i])) if (IsBrain(blk)) b.Brains.Add((blk, i));
        }
    }

    /// <summary>
    /// Server, each body tick, before its parking: is a brain on it working (read every half second; looked for again when
    /// one is gone or, with none working, every 5 s: one built on it)? A brain that stops or starts working counts once it
    /// has for a second (its power coming on as the body wakes). Mindless: none working and no pilot.
    /// </summary>
    static void UpdateBrain(Body b, double now)
    {
        if (!BrainRequired || !b.Ally)
        {
            if (!b.Ally && !b.BrainLogged) { b.BrainLogged = true; ModLog.Write($"grid npcs: a hostile '{b.Design.Name}' needs no Mecha Brain: it acts on its own (the regular hostile NPC mode)"); }
            b.Brain = b.BrainNow = true; b.Mindless = false; b.BrainWhy = null;
            BrainlessNpcs.TryRemove(b.Npc, out _);
            return;
        }
        if (now - b.BrainAt >= 0.5)
        {
            b.BrainAt = now;
            bool stale = false;
            foreach (var (blk, part) in b.Brains) if (!Live(blk) || b.Detached[part]) { stale = true; break; }
            if (stale || (!b.BrainNow && now - b.BrainScanAt > 5) || b.BrainScanAt < 0) { b.BrainScanAt = now; FindBrains(b); }
            bool works = false;
            string why = b.Brains.Count == 0 ? "none on it" : null;
            foreach (var (blk, part) in b.Brains)
            {
                if (!Live(blk) || b.Detached[part]) continue;
                string w;
                try { w = OrbitalRelay.WhyNotWorking(blk); } catch { w = "not working"; }
                if (w == null) { works = true; break; }
                why ??= w;
            }
            if (works != b.BrainNow) { b.BrainNow = works; b.BrainChangedAt = now; }
            b.BrainWhy = works ? null : why;
            if (b.BrainFirstAt < 0) b.BrainFirstAt = now;
            string name = Hud.Name(b.Design.Name, 14);
            if (!b.BrainLogged)
            {
                // the first reading: a working brain counts at once; one on it not (yet) working gets a second (its power
                // coming on as the body wakes), held meanwhile
                if (works || b.Brains.Count == 0 || now - b.BrainFirstAt >= 1.0)
                {
                    b.BrainLogged = true;
                    b.Brain = works;
                    ModLog.Write(works ? $"grid npcs: a '{b.Design.Name}' has a working Mecha Brain: it acts on its own (its NPC mode)"
                                       : $"grid npcs: a '{b.Design.Name}' has no working Mecha Brain ({why}): it stands by, only a pilot moves it");
                    if (!works && b.Ally && Tell(now)) Notices.Enqueue($"'{Hud.Name(b.Design.Name)}' has no Mecha Brain: pilot it");
                }
            }
            else if (works != b.Brain && now - b.BrainChangedAt >= 1.0)
            {
                b.Brain = works;
                ModLog.Write(works ? $"grid npcs: a '{b.Design.Name}''s Mecha Brain works: its own AI takes over again"
                                   : $"grid npcs: a '{b.Design.Name}' loses its Mecha Brain ({why}): it stands by, only a pilot moves it");
                if (b.Ally) Notices.Enqueue(works ? $"'{name}': its Mecha Brain is on" : $"'{name}': Mecha Brain off, it stands by");
            }
        }
        b.Mindless = !b.Brain && !b.Piloted;
        if (!b.Brain) BrainlessNpcs[b.Npc] = 0;
        else BrainlessNpcs.TryRemove(b.Npc, out _);
    }

    /// <summary>At most 3 notices about brains every 10 s (a world loading with many mechs).</summary>
    static bool Tell(double now)
    {
        if (now - _brainToldAt > 10) { _brainToldAt = now; _brainTold = 0; }
        return ++_brainTold <= 3;
    }
}
