// Grid Robotics: a grid mech's freight orders for a Ship Gravity Wave Gun on its arm (the plugin's Game/GridNpcFreight.cs gives
// them through TractorFreight). Written by tools/gravity_patches.py into the plugin's copy of Gravity Waves.
using System.Collections.Generic;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Gravity;

/// <summary>Orders for Ship Gravity Wave Guns from the plugin (a grid mech's Haul Freight and Drop Freight), and what each
/// holds, for the plugin. Keyed by the server's block entity; the plugin writes an order each tick it applies (one left
/// unwritten FreightStale goes stale: a grid its orders took is let go).</summary>
public static class TractorFreight
{
    public static readonly object Gate = new();

    /// <summary>One gun's order.</summary>
    public sealed class Order
    {
        public Entity Take;   // take this grid (once)
        public bool LetGo;   // let go of what it holds (once)
        public Vector3D? Place;   // keep what it holds here, in the world (each frame while set)
        public List<Entity> Passes = new();   // grids its beam passes through (the mech's own body)
        public long At;   // when the plugin wrote it (GravityLink.Now)
    }

    /// <summary>What a gun holds, as of At.</summary>
    public struct Status
    {
        public Entity Grid;   // null: nothing
        public Vector3D Centre;
        public float Radius;   // how far the held grids reach from its centre
        public bool Ordered;   // taken by an order (not by a pilot's fire)
        public string Refused;   // why its last ordered take was refused (null: it wasn't)
        public long At;
    }

    public static readonly Dictionary<Entity, Order> Orders = new();
    public static readonly Dictionary<Entity, Status> Holding = new();

    /// <summary>Is this server block entity a Ship Gravity Wave Gun?</summary>
    public static bool IsShipGun(Entity block) => block?.GetComposition()?.Guid == ShipGunIds.ServerComposition;

    /// <summary>A grid the gun may move (dynamic: not a station)?</summary>
    public static bool Loose(Entity grid) => GravityGun.Loose(grid);
}

public static partial class TractorTurret
{
    private const long FreightStale = 2000;   // ms without its orders: a grid an order took is let go
    private static readonly HashSet<Entity> Freighted = new();   // guns holding what an order took (under TractorFreight.Gate)
    private static readonly Dictionary<Entity, List<Entity>> FreightPassing = new();   // each gun: its beam passes these

    /// <summary>A ship gun's orders this frame (before its hold is steered): let go, take, where to keep what it holds.</summary>
    private static void Freight(Hold hold, Entity block, in WorldTransform wt, Vector3D lens, long now)
    {
        Entity take = null;
        bool letGo = false, fresh = false, ordered;
        Vector3D? place = null;
        lock (TractorFreight.Gate)
        {
            if (TractorFreight.Orders.TryGetValue(block, out TractorFreight.Order o))
            {
                fresh = now - o.At <= FreightStale;
                take = o.Take;
                letGo = o.LetGo;
                place = o.Place;
                o.Take = null;
                o.LetGo = false;
                FreightPassing[block] = o.Passes;
                if (!fresh)
                    TractorFreight.Orders.Remove(block);
            }

            if (hold.Grid == null)
                Freighted.Remove(block);
            ordered = Freighted.Contains(block);
        }

        if (hold.Grid != null && ordered && !fresh)
            LetGo(hold, "its mech's orders stopped");
        else if (fresh && letGo && hold.Grid != null)
            LetGo(hold, "its mech's Drop Freight order");
        string refused = null;
        if (fresh && take != null && hold.Grid == null)
        {
            if (take.Scene == null)
            {
                refused = "it is gone";
            }
            else
            {
                WorldTransform gt = take.Data.GetWorldTransform();
                Vector3D centre = GravityGun.Centre(take, in gt);
                double far = (centre - lens).Length();
                refused = far > hold.Range ? $"it is {far:0} m away (the gun reaches {hold.Range:0} m)" : Grab(hold, block, take, centre, lens, now);
                if (refused == null)
                    hold.ToggledAt = now;
            }
        }

        if (fresh && place.HasValue && hold.Grid != null)
        {
            hold.Kept = true;
            hold.KeptFrom = ToBlock(lens, in wt);
            hold.KeptAt = ToBlock(place.Value, in wt);
        }

        TractorFreight.Status st = default;
        if (hold.Grid != null && hold.Grid.Scene != null)
        {
            WorldTransform ht = hold.Grid.Data.GetWorldTransform();
            st.Grid = hold.Grid;
            st.Centre = GravityGun.Centre(hold.Grid, in ht);
            st.Radius = GravityGrids.ReachRound(hold.Group, st.Centre);
        }

        lock (TractorFreight.Gate)
        {
            if (take != null && refused == null && hold.Grid != null)
                Freighted.Add(block);
            st.Ordered = Freighted.Contains(block);
            st.Refused = take != null ? refused : TractorFreight.Holding.TryGetValue(block, out TractorFreight.Status was) ? was.Refused : null;
            st.At = now;
            TractorFreight.Holding[block] = st;
        }
    }

    /// <summary>The grids a hold's beam passes through: what it holds, and (a mech's gun) the mech's own body.</summary>
    private static List<Entity> FreightPasses(Hold hold)
    {
        lock (TractorFreight.Gate)
        {
            if (!hold.Fixed || !FreightPassing.TryGetValue(hold.Block, out List<Entity> body) || body.Count == 0)
                return hold.Group;
            List<Entity> all = new(hold.Group);
            all.AddRange(body);
            return all;
        }
    }

    /// <summary>Does a hold's beam pass through this grid (a mech's own body)?</summary>
    private static bool FreightPassesThrough(Hold hold, Entity top)
    {
        if (!hold.Fixed)
            return false;
        lock (TractorFreight.Gate)
            return FreightPassing.TryGetValue(hold.Block, out List<Entity> body) && body.Contains(top);
    }
}
