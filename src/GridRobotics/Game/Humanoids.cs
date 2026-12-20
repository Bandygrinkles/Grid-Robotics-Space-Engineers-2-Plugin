using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.AI.BehaviorTree.Definitions;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// Two-legged hostiles: Space Engineers 2's own NPC characters, spawned through the game's NPC framework
/// (NPCSpawnerSessionComponent.SpawnNPC), hostile to the player, with a behaviour tree and a weapon per type from the
/// humanoids sheet. The game does the rest: navigation, perception, cover, aiming and shooting, damage and death.
/// The client asks for spawns and reads the counts; all engine work runs on the simulation thread.
/// </summary>
public static class Humanoids
{
    sealed class Soldier
    {
        public HumanoidsRow Row; public NPCSpawnerSessionComponent.SpawnedNPC Npc; public Entity Entity;
    }

    static readonly ConcurrentQueue<(HumanoidsRow row, WorldTransform at, string design, Guid weapon)> ToSpawn = new();
    static readonly List<Soldier> Live = new();       // simulation thread
    /// <summary>Every live soldier of the mod and its faction (read by the NPC perception patch, any thread).</summary>
    static readonly ConcurrentDictionary<Entity, string> Mine = new();
    static readonly Random Rng = new(7);
    static long _tick;
    static volatile bool _clearWanted;
    static bool _loggedNoSpawner;
    static readonly HashSet<string> LoggedTypes = new(), NotLoadedLogged = new();

    /// <summary>
    /// Any thread: a hostile soldier of this type (a grid NPC wearing this design, if one is named) standing at pos: an
    /// NPC Spawner's.
    /// </summary>
    /// (weapon: a hand weapon's server prefab to carry instead of the type's own: an NPC Spawner's "weapon:"; empty: its own)
    public static void RequestFree(HumanoidsRow row, Vector3D pos, Vector3 forward, Vector3 up, string design = null, Guid weapon = default) =>
        ToSpawn.Enqueue((row, World.Stand(pos + (Vector3D)(up * 0.1f), forward, up), design, weapon));

    /// <summary>Any thread: an ally of this type (a grid NPC wearing this design, if one is named) standing at pos.</summary>
    public static void RequestAlly(HumanoidsRow row, Vector3D pos, Vector3 forward, Vector3 up, string design = null, Guid weapon = default) =>
        ShowcaseQueue.Enqueue((row, World.Stand(pos + (Vector3D)(up * 0.1f), forward, up), design, true, weapon));

    /// <summary>Client: remove every soldier (world closed).</summary>
    public static void Clear() { while (ToSpawn.TryDequeue(out _)) { } _clearWanted = true; HandWeapons.Forget(); }

    /// <summary>Simulation thread: is this entity one of the mod's soldiers?</summary>
    public static bool IsSoldier(Entity e) => e != null && Mine.ContainsKey(e);

    /// <summary>The side of the NPCs the player makes (an NPC: grid): theirs. Every other faction is its enemy.</summary>
    public const string AllyFaction = "ally";

    /// <summary>The faction of one of the mod's soldiers, or null.</summary>
    public static string FactionOf(Entity e) => e != null && Mine.TryGetValue(e, out var f) ? f : null;

    /// <summary>Simulation tick, at the start of the frame.</summary>
    internal static void ServerUpdate(Session server)
    {
        _tick++;
        var spawner = server.TryGet<NPCSpawnerSessionComponent>();
        if (_clearWanted)
        {
            _clearWanted = false;
            // (the world is closing: the game removes its own entities)
            Live.Clear(); Mine.Clear();
            Showcased.Clear(); while (ShowcaseQueue.TryDequeue(out _)) { }
            Allies.Clear(); _slots = 0; PassiveNpcs.Clear(); while (PadOrders.TryDequeue(out _)) { }
        }
        SpawnShowcases(server, spawner);
        try { ApplyPadOrders(server); } catch (Exception e) { ModLog.Error("allies: the command pad's orders", e); }
        if (_tick % 15 == 0) LeadAllies(server);
        int n = 0;
        while (n++ < 2 && ToSpawn.TryDequeue(out var job))
        {
            if (spawner == null)
            {
                if (!_loggedNoSpawner) { _loggedNoSpawner = true; ModLog.Write("soldiers: this session has no NPC spawner; none spawned"); }
                continue;
            }
            Spawn(spawner, job.row, job.at, job.design, job.weapon);
        }
        if (_tick % 10 != 0) return;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var s = Live[i];
            bool gone = s.Entity.Scene == null;
            bool dead = gone;
            if (!gone)
            {
                try { var life = s.Entity.TryGet<CharacterLifeComponent>(); dead = life != null && !life.IsAlive; }
                catch (NullReferenceException) { dead = gone = true; }
            }
            if (!dead) continue;
            // Down: the mod stops tracking it. Its body is the game's to handle like any dead NPC (removing it from the
            // mod's side upsets the game's NPC bookkeeping and its spatial index, and crashed the game).
            ModLog.Write($"soldiers: a {s.Row.Name} is down ({(gone ? "removed" : "killed")})");
            Mine.TryRemove(s.Entity, out _); Live.RemoveAt(i);
        }
    }

    // ---------- close-up: one neutral, unarmed humanoid standing still in front of the camera ----------
    static readonly ConcurrentQueue<(HumanoidsRow row, WorldTransform at, string design, bool ally, Guid weapon)> ShowcaseQueue = new();
    static readonly List<NPCSpawnerSessionComponent.SpawnedNPC> Showcased = new();
    /// <summary>Client: stand one of this type here, neutral and unarmed, for a close look.</summary>
    public static void Showcase(HumanoidsRow row, Vector3D pos, Vector3 forward, Vector3 up, string design = null) =>
        ShowcaseQueue.Enqueue((row, World.Stand(pos + (Vector3D)(up * 0.1f), forward, up), design, row.Id == GridNpc.HumanoidId && design != null, Guid.Empty));

    static void SpawnShowcases(Session server, NPCSpawnerSessionComponent spawner)
    {
        if (_clearWanted || spawner == null) return;
        while (ShowcaseQueue.TryDequeue(out var job))
        {
            try
            {
                if (!Choose(job.row, first: true, out var prefab, out var pick)) continue;
                if (job.ally) { SpawnAlly(spawner, job.row, prefab, job.at, job.design, job.weapon); continue; }
                var npc = spawner.SpawnNPC(prefab, job.at, hostile: false, null, "SE2Mod showcase " + job.row.Name, null);
                if (npc.Character == null) continue;
                Showcased.Add(npc);
                if (job.row.Id == GridNpc.HumanoidId) GridNpc.Attach(npc.Character, job.design);   // wears a player-built grid
                ModLog.Write($"showcase: a {job.row.Name} stands at {job.at.Position} (prefab {pick})");
            }
            catch (Exception e) { ModLog.Error("showcase spawn", e); }
        }
    }

    // ---------- allies: the NPCs the player makes fight for them and follow them ----------
    sealed class Ally
    {
        public Entity Entity; public string Design; public int Slot; public bool Following, Flying; public long LastOrder = -1000;
        // the Mech Command Pad's orders (not saved: a world loaded again starts them on Follow + Defensive)
        public MoveOrder Move = MoveOrder.Follow; public Stance Stance = Stance.Defensive;
        public Vector3D? Goal; public long GoalTick = -100000; public Entity Hunted;   // aggressive: where it is going, what it hunts
        public bool Wandering;   // the pad's Wander: it roams about on its own (hunting only when aggressive)
        public long IdleStop = -1000;   // following, at its spot: when its NPC was last told to stand (its own AI wandered off)
    }

    /// <summary>Where an ally goes: after the player, nowhere (it stays), or its own way (aggressive: hunting).</summary>
    enum MoveOrder { Follow, Stay, Roam }
    /// <summary>
    /// How an ally fights (the Mech Command Pad):
    /// - passive: never fires, sees no one as an enemy; it moves only as ordered (Stay, Follow);
    /// - defensive: fires at hostiles near it and keeps its Stay/Follow (as allies always did);
    /// - aggressive: hunts hostiles across the world on its own (walking or flying to them), wandering when there are none;
    ///   a Stay or Follow order ends it (back to defensive).
    /// </summary>
    enum Stance { Passive, Defensive, Aggressive }

    /// <summary>The Mech Command Pad's orders, in the order its right click goes through them.</summary>
    public enum PadOrder { Follow, Stay, Passive, Defensive, Aggressive, HaulFreight, DropFreight, Park, Wander }

    static readonly ConcurrentDictionary<Entity, byte> PassiveNpcs = new();   // any thread: the allies on passive
    static readonly ConcurrentQueue<(Vector3D From, Vector3 Dir, PadOrder Order)> PadOrders = new();   // client -> server

    /// <summary>Any thread: is this NPC one of the player's allies on passive (it never fires)?</summary>
    public static bool IsPassive(Entity npc) => npc != null && PassiveNpcs.ContainsKey(npc);

    /// <summary>Client: the Mech Command Pad clicked, looking along dir from from: the order goes to the ally looked at
    /// (within PadReach), or to every ally within PadReach of the player.</summary>
    public static void Order(Vector3D from, Vector3 dir, PadOrder order) => PadOrders.Enqueue((from, dir, order));

    static float PadReach => Tuning.F("command_pad_reach", 100f);
    static float HuntRange => Tuning.F("ally_hunt_range", 1500f);
    static float FollowFlyNear => Tuning.F("ally_fly_near", 25f);   // m: with the player this close, a following body doesn't fly

    /// <summary>Simulation thread: a body's park switch (P) asked it to stay (or to move again): its move order follows.</summary>
    internal static void NoteStay(Entity npc, bool stay)
    {
        var a = Allies.FirstOrDefault(x => x.Entity == npc);
        if (a == null) return;
        if (stay) { a.Move = MoveOrder.Stay; if (a.Stance == Stance.Aggressive) SetStance(a, Stance.Defensive); }
        else if (a.Move == MoveOrder.Stay) a.Move = MoveOrder.Follow;
    }

    /// <summary>Simulation thread: a body was warped (Grid Warp): where it was going is forgotten.</summary>
    internal static void NoteWarped(Entity npc)
    {
        var a = Allies.FirstOrDefault(x => x.Entity == npc);
        if (a == null) return;
        a.Goal = null; a.GoalTick = -100000; a.Flying = false;
    }

    static void SetStance(Ally a, Stance s)
    {
        a.Stance = s;
        if (s == Stance.Passive) PassiveNpcs[a.Entity] = 0;
        else PassiveNpcs.TryRemove(a.Entity, out _);
    }

    /// <summary>Simulation thread: the pad's orders given since the last tick.</summary>
    static void ApplyPadOrders(Session server)
    {
        while (PadOrders.TryDequeue(out var o))
        {
            Allies.RemoveAll(a => a.Entity.Scene == null);
            if (o.Order is PadOrder.HaulFreight or PadOrder.DropFreight) { FreightOrder(server, o.From, o.Dir, o.Order); continue; }
            float reach = PadReach;
            Ally aimed = null;
            if (Allies.Count > 0)
                foreach (var top in GridNpc.AlongRay(server, o.From, o.Dir * reach))
                {
                    var npc = GridNpc.AllyNpcOfGrid(top) ?? top;
                    aimed = Allies.FirstOrDefault(a => a.Entity == npc);
                    if (aimed != null) break;
                }
            var picked = new List<Ally>();
            if (aimed != null) picked.Add(aimed);
            else
                foreach (var a in Allies)
                {
                    try { if ((a.Entity.Data.GetWorldTransform().Position - o.From).LengthSquared() < reach * reach) picked.Add(a); }
                    catch { }
                }
            if (picked.Count == 0)
            {
                Hud.Post(Allies.Count == 0 ? "You have no mechs to order" : $"No mechs of yours within {reach:0} m", Hud.Kind.Warning);
                continue;
            }
            foreach (var a in picked) Apply(a, o.Order);
            string who = picked.Count == 1 ? $"'{Hud.Name(picked[0].Design)}'" : $"{picked.Count} mechs";
            string what = o.Order switch
            {
                PadOrder.Stay => "stay here",
                PadOrder.Follow => "follow you",
                PadOrder.Passive => "passive: hold fire",
                PadOrder.Defensive => "defensive: fire when near",
                PadOrder.Park => "park: a foot locks",
                PadOrder.Wander => "wander about",
                _ => "aggressive: hunt hostiles",
            };
            Hud.Post($"{who}: {what}", Hud.Kind.Done);
            // (a mech with no working Mecha Brain keeps the order for when it has one: till then only a pilot moves it)
            int brainless = picked.Count(a => GridNpc.HasNoBrain(a.Entity));
            if (brainless > 0)
                Hud.Post(picked.Count == 1 ? $"'{Hud.Name(picked[0].Design, 14)}' needs a Mecha Brain to obey" : $"{brainless} of them need a Mecha Brain to obey", Hud.Kind.Warning);
            ModLog.Write($"allies: the command pad orders {(aimed != null ? $"the '{aimed.Design}' looked at" : $"{picked.Count} within {reach:0} m")}: {o.Order}{(brainless > 0 ? $" ({brainless} with no working Mecha Brain: they stand by)" : "")}");
        }
    }

    /// <summary>
    /// The pad's Haul Freight (the loose grid looked at: the nearest free mech of the player's with a Ship Gravity Wave
    /// Gun on an arm, within PadReach, goes and takes it) or Drop Freight (where the player looks: the nearest mech
    /// holding freight takes it there and sets it down). A mech on Stay is sent on Follow (it walks to it, and follows the
    /// player with what it holds).
    /// </summary>
    static void FreightOrder(Session server, Vector3D from, Vector3 dir, PadOrder order)
    {
        float reach = PadReach;
        var mine = new HashSet<Entity>(Allies.Select(a => a.Entity));
        Entity npc;
        string answer = order == PadOrder.HaulFreight
            ? GridNpc.OrderHaul(server, from, dir, reach, mine, out npc)
            : GridNpc.OrderDrop(server, from, dir, reach, mine, out npc);
        var a = npc != null ? Allies.FirstOrDefault(x => x.Entity == npc) : null;
        if (a != null)
        {
            if (a.Move == MoveOrder.Stay) a.Move = MoveOrder.Follow;
            GridNpc.SetStay(a.Entity, false);
            a.Following = false; a.LastOrder = -1000;
        }
        Hud.Post(answer, a != null ? Hud.Kind.Done : Hud.Kind.Warning);
        ModLog.Write($"allies: the command pad's {order}: {answer}");
    }

    /// <summary>A mech on a freight errand (every quarter second): it walks (or flies) to goal, or stands still (stand).</summary>
    static void FreightWalk(Ally a, AIMovementComponent mv, Vector3D pos, Vector3D goal, bool stand, bool walk = false)
    {
        if (stand)
        {
            if (GridNpc.IsFlying(a.Entity)) GridNpc.FlyToPlace(a.Entity, pos, true, 0, 0);   // (in the air: it lands where it is)
            else if (a.Following) { try { mv.Stop(); } catch { } }
            a.Following = false; a.Flying = false;
            return;
        }
        var up = Vector3.Transform(Vector3.Up, a.Entity.Data.GetWorldTransform().Orientation);
        double off = (goal - pos).Length();
        double rise = Vector3D.Dot(goal - pos, (Vector3D)up);
        if (GridNpc.FlyToPlace(a.Entity, goal, true, off, rise)) { a.Flying = true; a.Following = false; return; }
        a.Flying = false;
        if (GridNpc.IsFlying(a.Entity)) { a.Following = false; return; }   // (on its way down: no walking in the air)
        if (!a.Following || _tick - a.LastOrder > 60)
        {
            mv.MoveTo(goal, useStopDistance: false, allowPartialPath: true, speed: !walk && off > 20 ? MoveSpeed.Run : MoveSpeed.Walk, arriveDistance: 3f);
            a.Following = true; a.LastOrder = _tick;
        }
    }

    /// <summary>Simulation thread: one mech told to stay where it is (the pad's Stay: it parks), or to move again (its
    /// program has it: the Grid Programming tab's Stay switch).</summary>
    internal static void StayNpc(Entity npc, bool stay)
    {
        var a = Allies.FirstOrDefault(x => x.Entity == npc);
        if (a == null) return;
        if (stay) { Apply(a, PadOrder.Stay); return; }
        a.Move = MoveOrder.Follow; GridNpc.SetStay(a.Entity, false); a.LastOrder = -1000;
    }

    /// <summary>One ally given one of the pad's orders.</summary>
    static void Apply(Ally a, PadOrder order)
    {
        var mv = a.Entity.TryGet<AIMovementComponent>();
        switch (order)
        {
            case PadOrder.Stay:
            case PadOrder.Park:
                a.Move = MoveOrder.Stay;
                if (a.Stance == Stance.Aggressive) SetStance(a, Stance.Defensive);
                break;
            case PadOrder.Follow:
                a.Move = MoveOrder.Follow;
                if (a.Stance == Stance.Aggressive) SetStance(a, Stance.Defensive);
                break;
            case PadOrder.Passive:
                SetStance(a, Stance.Passive);
                if (a.Move == MoveOrder.Roam) a.Move = MoveOrder.Stay;   // (it moves only when told to)
                break;
            case PadOrder.Defensive:
                SetStance(a, Stance.Defensive);
                if (a.Move == MoveOrder.Roam) a.Move = MoveOrder.Follow;
                break;
            case PadOrder.Aggressive:
                SetStance(a, Stance.Aggressive);
                a.Move = MoveOrder.Roam; a.Goal = null; a.Hunted = null;
                break;
            case PadOrder.Wander:
                a.Move = MoveOrder.Roam; a.Wandering = true; a.Goal = null; a.Hunted = null;
                break;
        }
        if (order is PadOrder.Stay or PadOrder.Park or PadOrder.Follow or PadOrder.Aggressive) a.Wandering = false;
        GridNpc.SetStay(a.Entity, a.Move == MoveOrder.Stay);
        // (Park: parked with a foot locked, as its pilot's P parks it; Stay, Follow and Aggressive: its feet free
        // again.)
        if (order is PadOrder.Park or PadOrder.Stay or PadOrder.Follow or PadOrder.Aggressive or PadOrder.Wander) GridNpc.SetFeetPark(a.Entity, order == PadOrder.Park);
        if (a.Move == MoveOrder.Stay || order == PadOrder.Passive)
        {
            try { mv?.Stop(); } catch { }
            a.Following = false; a.Goal = null;
        }
        a.LastOrder = -1000;   // (led again at once)
        GridNpc.ProgFromPad(a.Entity, order);   // (a mech's or robot's program follows the order: GridNpcProgram.cs)
    }

    /// <summary>
    /// An aggressive ally's own way (every quarter second): to the nearest hostile within HuntRange (to 25 m of it: its
    /// guns and its own fighting do the rest; flying there when it is far or high up, as a hostile body does), or, with none
    /// about, wandering: a spot 60-120 m off, a new one when it gets there or after 40 s.
    /// </summary>
    static bool Hunt(Session server, Ally a, AIMovementComponent mv, Vector3D pos, List<(Vector3D Pos, Entity E)> hostiles, bool wander = true)
    {
        (Vector3D Pos, Entity E)? best = null; double bd = HuntRange * (double)HuntRange;
        foreach (var h in hostiles)
        {
            double d2 = (h.Pos - pos).LengthSquared();
            if (d2 < bd) { bd = d2; best = h; }
        }
        var wt = a.Entity.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, wt.Orientation);
        Vector3D goal;
        bool run;
        if (best.HasValue)
        {
            double dist = Math.Sqrt(bd);
            if (a.Hunted != best.Value.E) { a.Hunted = best.Value.E; ModLog.Write($"allies: a '{a.Design}' (aggressive) hunts a hostile {dist:0} m away"); }
            if (dist < 25) { a.Goal = null; return true; }   // (close enough: its own fighting takes over)
            var to = (Vector3)(best.Value.Pos - pos);
            goal = best.Value.Pos - (Vector3D)(Vector3.Normalize(to) * 20f);
            run = true;
        }
        else
        {
            a.Hunted = null;
            if (!wander) return false;   // (a program's attack job: with no hostile about, its other jobs have it)
            bool arrived = a.Goal.HasValue && (a.Goal.Value - pos).LengthSquared() < 6 * 6;
            if (!a.Goal.HasValue || arrived || _tick - a.GoalTick > 40 * 60)
            {
                var fwd = Vector3.Transform(Vector3.Forward, wt.Orientation);
                var side = Vector3.Normalize(Vector3.Cross(fwd, up));
                double ang = Rng.NextDouble() * Math.PI * 2;
                float far = 60f + (float)Rng.NextDouble() * 60f;
                var dir = fwd * (float)Math.Cos(ang) + side * (float)Math.Sin(ang);
                a.Goal = pos + (Vector3D)(dir * far);
                a.GoalTick = _tick;
            }
            goal = a.Goal.Value;
            run = false;
        }
        double off = (goal - pos).Length();
        double rise = Vector3D.Dot(goal - pos, (Vector3D)up);
        if (GridNpc.FlyToPlace(a.Entity, goal, true, off, rise)) { a.Flying = true; return true; }
        a.Flying = false;
        if (_tick - a.LastOrder > 120 || !a.Following)
        {
            mv.MoveTo(goal, useStopDistance: false, allowPartialPath: true, speed: run ? MoveSpeed.Run : MoveSpeed.Walk, arriveDistance: 3f);
            a.Following = true; a.LastOrder = _tick;
        }
        return true;
    }
    static int _slots;
    static readonly List<Ally> Allies = new();   // simulation thread

    /// <summary>
    /// An NPC the player made (by naming a grid NPC:): armed like the hostiles, with the same fighting behaviour, but on
    /// the player's side: not hostile to the player, an enemy of every other faction (FactionRelationsPatch), and it
    /// follows the player around when there is no fight close by.
    /// </summary>
    static void SpawnAlly(NPCSpawnerSessionComponent spawner, HumanoidsRow row, PrefabDefinition prefab, WorldTransform at, string design, Guid weaponPick = default)
    {
        var defs = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;
        BehaviorTreeDefinition tree = null;
        if (!string.IsNullOrWhiteSpace(row.BehaviorTree)) defs.TryGetDefinition(new Guid(row.BehaviorTree), out tree);
        PrefabDefinition weapon = null;
        if (!string.IsNullOrWhiteSpace(row.Weapon)) defs.TryGetDefinition(new Guid(row.Weapon), out weapon);
        string weaponName = row.WeaponName;
        if (weaponPick != Guid.Empty && row.Id != GridNpc.HumanoidId && defs.TryGetDefinition(weaponPick, out PrefabDefinition picked)) { weapon = picked; weaponName = HandWeapons.NameOf(weaponPick); }
        string label = design ?? row.Name;
        var npc = spawner.SpawnNPC(prefab, at, hostile: false, tree, "SE2Mod ally " + label, weapon);
        if (npc.Character == null) { ModLog.Write("allies: the game returned no character"); return; }
        Mine[npc.Character] = AllyFaction;
        Allies.Add(new Ally { Entity = npc.Character, Design = label, Slot = _slots++ });
        if (row.Id == GridNpc.HumanoidId) GridNpc.Attach(npc.Character, design, ally: true);   // wears a player-built grid
        ModLog.Write($"allies: a '{label}' joins the player ({(weapon != null ? weaponName : "unarmed")}); it fights hostiles and follows the player");
    }

    /// <summary>
    /// Every half second: each ally walks to its leader (the nearest player) when it falls behind, unless a hostile is
    /// close to it (then its own fighting behaviour decides; it still comes back if the player gets far away).
    /// </summary>
    /// <summary>Simulation thread: an ally that stopped being an NPC (powered down to build on) is no longer led.</summary>
    internal static void Forget(Entity npc) { Allies.RemoveAll(a => a.Entity == npc); PassiveNpcs.TryRemove(npc, out _); }

    static void LeadAllies(Session server)
    {
        if (Allies.Count == 0) return;
        var players = new List<Entity>();
        var hostiles = new List<Vector3D>();
        var hunted = new List<(Vector3D Pos, Entity E)>();
        foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
        {
            bool alive;
            try { alive = e.TryGet<CharacterLifeComponent>()?.IsAlive ?? false; } catch { continue; }
            if (!alive) continue;
            var side = FactionOf(e);
            if (side == null) players.Add(e);
            else if (side != AllyFaction) { var hp = e.Data.GetWorldTransform().Position; hostiles.Add(hp); hunted.Add((hp, e)); }
        }
        for (int i = Allies.Count - 1; i >= 0; i--)
        {
            var a = Allies[i];
            try
            {
                if (a.Entity.Scene == null || !(a.Entity.TryGet<CharacterLifeComponent>()?.IsAlive ?? false))
                {
                    ModLog.Write($"allies: a '{a.Design}' is down");
                    PassiveNpcs.TryRemove(a.Entity, out _);
                    Allies.RemoveAt(i); continue;
                }
                var mv = a.Entity.TryGet<AIMovementComponent>();
                if (mv == null || players.Count == 0 || GridNpc.IsLegless(a.Entity) || GridNpc.IsPiloted(a.Entity) || GridNpc.IsBackingOff(a.Entity) || GridNpc.IsParked(a.Entity)) continue;   // no legs: it stays where it fell; a player drives it; it backs away from a target too close; parked
                Vector3D pos;
                try { pos = a.Entity.Data.GetWorldTransform().Position; }
                catch (NullReferenceException) { Allies.RemoveAt(i); continue; }   // just removed (powered down): it is gone
                // freight (the pad's Haul / Drop Freight: GridNpcFreight.cs): to the grid it takes, to where it goes, or still
                if (GridNpc.FreightWalk(a.Entity, pos, out var cargoGoal, out bool cargoStand)) { FreightWalk(a, mv, pos, cargoGoal, cargoStand); continue; }
                Entity leader = null; double best = double.MaxValue;
                foreach (var pl in players)
                {
                    double d2 = (pl.Data.GetWorldTransform().Position - pos).LengthSquared();
                    if (d2 < best) { best = d2; leader = pl; }
                }
                double dist = Math.Sqrt(best);
                var prog = GridNpc.ProgramOf(a.Entity);
                if (prog != null)
                {
                    // a mech's or robot's program (GridNpcProgram.cs): how it fights follows its switches, and the first of its
                    // jobs with work has it: attack, defend (hostiles near the player), repair, gather, patrol; with none it
                    // follows the player if it defends them, else it stays where it is
                    bool fights = GridNpc.ProgFights(a.Entity);
                    var want = !fights ? Stance.Passive : prog.Attack ? Stance.Aggressive : prog.Defend ? Stance.Defensive : Stance.Passive;
                    if (a.Stance != want) SetStance(a, want);
                    if (a.Move == MoveOrder.Stay) { GridNpc.NoteDoing(a.Entity, "staying where it was told to"); continue; }   // (the pad's Stay, its park switch)
                    if (a.Move == MoveOrder.Roam && a.Wandering)   // (the pad's Wander: it roams, fighting as its switches say)
                    {
                        Hunt(server, a, mv, pos, prog.Attack && fights ? hunted : new());
                        GridNpc.NoteDoing(a.Entity, "wandering about");
                        continue;
                    }
                    a.Move = MoveOrder.Follow;
                    if (prog.Attack && fights && Hunt(server, a, mv, pos, hunted, wander: false)) { GridNpc.NoteDoing(a.Entity, "attacking"); continue; }
                    var lp = leader.Data.GetWorldTransform().Position;
                    float nearby = GridNpc.DefendNearM;
                    bool threat = prog.Defend && fights && hostiles.Any(h => (h - lp).LengthSquared() < nearby * nearby);
                    if (!threat)
                    {
                        if (GridNpc.ProgramErrand(server, a.Entity, pos, out var jobGoal, out bool jobStand, out bool jobWalk)) { FreightWalk(a, mv, pos, jobGoal, jobStand, jobWalk); continue; }
                        if (!prog.Defend)
                        {
                            if (a.Following) { try { mv.Stop(); } catch { } a.Following = false; }
                            if (GridNpc.IsFlying(a.Entity)) GridNpc.FlyToPlace(a.Entity, pos, true, 0, 0);   // (in the air: it lands where it is)
                            GridNpc.NoteDoing(a.Entity, "standing by");
                            continue;
                        }
                    }
                    GridNpc.NoteDoing(a.Entity, threat ? "defending you" : "following you");
                }
                else
                {
                    if (a.Move == MoveOrder.Stay) continue;   // (the pad's Stay: a soldier stands where it was stopped)
                    if (a.Move == MoveOrder.Roam) { Hunt(server, a, mv, pos, a.Stance == Stance.Aggressive || !a.Wandering ? hunted : new()); continue; }
                }
                bool fight = hostiles.Any(h => (h - pos).LengthSquared() < 35 * 35);
                // its spot: on the line from the player to it, its own distance from the player (further out for each one
                // of them, so allies don't walk into each other). It stays put while the player turns or moves about near
                // it, and walks only when the player has gone off
                var lt = leader.Data.GetWorldTransform();
                var up = Vector3.Transform(Vector3.Up, lt.Orientation);
                float radius = 9f + (a.Slot % 6) * 3f + GridNpc.BodyHeight(a.Entity) * 0.3f;
                var dir = (Vector3)(pos - lt.Position);
                dir -= up * Vector3.Dot(dir, up);
                if (dir.LengthSquared() < 1e-4f) dir = -Vector3.Transform(Vector3.Forward, lt.Orientation);
                dir = Vector3.Normalize(dir);
                var place = lt.Position + (Vector3D)(dir * radius);
                // ground under its spot (a deck, the terrain): else nearer the player, where there is (the player stands on it)
                place = GridNpc.GroundedSpot(server, a.Entity, place, lt.Position, up);
                double off = (place - pos).Length();
                // a body with thrusters flies there when its place is well up (the player on a cliff, or flying) or far
                // off, and lands by them once they're on the ground again (GridNpc.FlyToPlace). Not with the player close
                // by (FollowFlyNear): it stays down (one in the air comes down), so the player can climb up to its seat
                // with their jetpack
                double rise = Vector3D.Dot(place - pos, (Vector3D)up);
                bool close = dist < FollowFlyNear;
                if (!close && GridNpc.FlyToPlace(a.Entity, place, GridNpc.OnGround(server, leader), off, rise))
                {
                    if (!a.Flying) ModLog.Write($"allies: a '{a.Design}' flies to its place ({off:0} m away, {rise:0} m up)");
                    a.Flying = true; a.Following = false;
                    continue;
                }
                if (a.Flying && close) ModLog.Write($"allies: a '{a.Design}' comes down (the player is {dist:0} m from it)");
                a.Flying = false;
                if (GridNpc.IsFlying(a.Entity)) { a.Following = false; continue; }   // (on its way down: no walking in the air)
                // it keeps up: far from its place (15 m), it walks there even in a fight (its guns aim and fire on their own
                // as it goes); near it, it stops (to fight, or to wait)
                if (off > 15 || (!fight && off > 8))
                {
                    if (!a.Following || _tick - a.LastOrder > 60)   // again every second: the player moves, its own AI may take over
                    {
                        mv.MoveTo(place, useStopDistance: false, allowPartialPath: true, speed: off > 20 ? MoveSpeed.Run : MoveSpeed.Walk, arriveDistance: 2f);
                        if (!a.Following) ModLog.Write($"allies: a '{a.Design}' follows the player ({dist:0} m away, to its place {radius:0} m behind)");
                        a.Following = true; a.LastOrder = _tick;
                    }
                }
                else if (a.Following && (off < 3 || (fight && off < 8)))
                {
                    mv.Stop();
                    a.Following = false;
                }
                else if (!a.Following && !fight && _tick - a.IdleStop > 60)
                {
                    // waiting at its spot: it stands there (its own AI would wander off about the deck)
                    try { mv.Stop(); } catch { }
                    a.IdleStop = _tick;
                }
            }
            catch (Exception e) { ModLog.Error("leading an ally", e); Allies.RemoveAt(i); }
        }
    }

    /// <summary>The prefab to spawn for a type: one of its prefab ids (the first, or one at random). An id from the mod's
    /// Mod SDK content (the grid NPCs' puppet) resolves only when the game has loaded that content.</summary>
    static bool Choose(HumanoidsRow row, bool first, out PrefabDefinition prefab, out string pick)
    {
        var defs = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;
        var ids = row.Prefab.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        pick = first ? ids[0] : ids[Rng.Next(ids.Length)];
        return defs.TryGetDefinition(new Guid(pick), out prefab);
    }

    /// <summary>Is this one of the mod's own Mod SDK prefabs (sdkmod/)?</summary>
    static bool IsSdkPrefab(string id) => id == "a24e0fdf-4a46-4768-a317-d5b2012fa182";

    static void Spawn(NPCSpawnerSessionComponent spawner, HumanoidsRow row, WorldTransform at, string design = null, Guid weaponPick = default)
    {
        try
        {
            var defs = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;
            if (!Choose(row, first: false, out var prefab, out var pick))
            {
                if (NotLoadedLogged.Add(row.Id))
                    ModLog.Write(IsSdkPrefab(pick) ? $"soldiers: {row.Name} needs the mod's game content (SdkMods\\{row.Name}), which is not loaded; none spawned"
                                                    : $"soldiers: no character prefab {pick} in this game version");
                return;
            }
            bool native = IsSdkPrefab(pick);
            BehaviorTreeDefinition tree = null;
            if (!string.IsNullOrWhiteSpace(row.BehaviorTree) && !defs.TryGetDefinition(new Guid(row.BehaviorTree), out tree))
                ModLog.Write($"soldiers: no behaviour tree {row.BehaviorTree}; using the prefab's own");
            PrefabDefinition weapon = null;
            if (!string.IsNullOrWhiteSpace(row.Weapon) && !defs.TryGetDefinition(new Guid(row.Weapon), out weapon))
                ModLog.Write($"soldiers: no weapon {row.Weapon}; spawning unarmed");
            string weaponName = row.WeaponName;
            // an NPC Spawner's "weapon:" (a grid NPC keeps its rifle: its trigger fires its body's guns)
            if (weaponPick != Guid.Empty && row.Id != GridNpc.HumanoidId && defs.TryGetDefinition(weaponPick, out PrefabDefinition picked)) { weapon = picked; weaponName = HandWeapons.NameOf(weaponPick); }

            var npc = spawner.SpawnNPC(prefab, at, hostile: true, tree, "SE2Mod " + row.Name, weapon);
            if (npc.Character == null) { ModLog.Write("soldiers: the game returned no character"); return; }
            Live.Add(new Soldier { Row = row, Npc = npc, Entity = npc.Character });
            Mine[npc.Character] = row.Faction;
            if (row.Id == GridNpc.HumanoidId) GridNpc.Attach(npc.Character, design, armed: true);   // wears a player-built grid, its ammo topped up
            if (LoggedTypes.Add(row.Id))
            {
                ModLog.Write($"soldiers: spawned a {row.Name} ({(native ? "its own game model, " : "")}prefab {pick}, tree {(tree != null ? row.BehaviorTree : "prefab default")}, weapon {(weapon != null ? weaponName : "none")}) at {at.Position}");
            }
        }
        catch (Exception e) { ModLog.Error("spawning a soldier", e); }
    }

}

/// <summary>
/// Factions: the game's NPC perception treats two NPCs with the same owner as friends, so every hostile NPC would be
/// on one side. Humanoid types of different factions (humanoids.faction) are made enemies here, so soldiers and
/// grid NPCs (machines) fight each other too. Everything else (the player, other NPCs) keeps the game's own answer.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(NPCSpawnerSessionComponent), nameof(NPCSpawnerSessionComponent.GetRelationship))]
static class FactionRelationsPatch
{
    static bool _logged;

    static void Postfix(Entity perceiver, Entity target, ref Keen.VRage.AI.Perception.Relationship __result)
    {
        try
        {
            // an ally on passive (the Mech Command Pad) sees no one as an enemy: its own AI never picks a fight
            if (Humanoids.IsPassive(perceiver)) { if (__result == Keen.VRage.AI.Perception.Relationship.Hostile) __result = Keen.VRage.AI.Perception.Relationship.Neutral; return; }
            if (__result == Keen.VRage.AI.Perception.Relationship.Hostile) return;
            var a = Humanoids.FactionOf(perceiver);
            if (a == null) return;
            var b = Humanoids.FactionOf(target);
            if (b == null || a == b) return;
            __result = Keen.VRage.AI.Perception.Relationship.Hostile;
            if (!_logged) { _logged = true; ModLog.Write($"factions: a {a} NPC sees a {b} NPC as an enemy"); }
        }
        catch { }
    }
}
