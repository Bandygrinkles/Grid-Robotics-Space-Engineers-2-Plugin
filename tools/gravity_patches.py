"""The plugin's own changes to the Gravity Waves scripts it copies (tools/sync_script_mods.py applies them after each
copy, so a fresh copy of Gravity Waves gets them again). Each is (file, the text it replaces, the new text); a patch
whose text isn't found stops the sync, so a changed Gravity Waves script is noticed.

- The gun: Shift held while it holds a grid turns the grid with the mouse (any way: the view's up and right), the view
  staying still (GravityGun.Hush takes the look; Hold turns by it: LookTurn).
- The Tractor Beam Turret: at its controls, right click held turns what it holds with the mouse (the turret's aim stays)
  and Shift + W/S slide it nearer or farther. Scripts can't read keys at a turret, so the plugin reads them
  (Game/TractorInput.cs) and hands them over in TractorControls; TractorTurret.Steer applies them (TurretControls).
- The Ship Gravity Wave Gun on a grid mech's arm: the Mech Command Pad's Haul Freight and Drop Freight (Game/GridNpcFreight.cs)
  hand it orders in TractorFreight (a file of its own, EXTRA: take this grid, keep it here, let go) and read back what it
  holds; its beam passes through the mech's own body; a powered mech's body isn't taken (GravityLink.Refuses, as the gun's).
"""
from pathlib import Path

LINK_EXTRA = '''
    /// <summary>Shift held while the gun holds a grid (Grid Robotics): the mouse's look since the server last turned the
    /// grid by it (client: GravityGun.Hush adds it; server: GravityGun.LookTurn takes it), and when it last came.</summary>
    public static float LookX, LookY;
    public static long LookAt;

    /// <summary>Why the gun won't take a grid, else null (Grid Robotics: a grid mech's body while it is powered on; powered
    /// down it is an ordinary grid again). Asked for each grid jointed to the one shot.</summary>
    public static Func<Entity, string> Refuses;
'''

CONTROLS = '''

/// <summary>The Tractor Beam Turret's extra controls (Grid Robotics): at a turret's controls a mod's scripts get only its
/// aim, fire, reload and release, so the plugin reads the keys (Game/TractorInput.cs) and hands them over here. One
/// player at a time (single player: both sides in one process).</summary>
public static class TractorControls
{
    public static readonly object Gate = new();

    /// <summary>The turret whose controls they are: where its block stands.</summary>
    public static Vector3D BlockAt;

    /// <summary>Right click held: the mouse's turn since the turret last read it (its aim's yaw and pitch, as the turret
    /// would have turned), for the held grid instead.</summary>
    public static float LookX, LookY;

    /// <summary>Shift + W: +1, Shift + S: -1 (else 0).</summary>
    public static float Slide;

    /// <summary>When the plugin last wrote them (GravityLink.Now).</summary>
    public static long At;

    /// <summary>Does the Tractor Beam Turret whose block stands here hold a grid?</summary>
    public static bool Holds(Vector3D blockAt) => TractorTurret.StateAt(blockAt, out TractorTurret.State s) && s.Holding;
}
'''

FREIGHT = """// Grid Robotics: a grid mech's freight orders for a Ship Gravity Wave Gun on its arm (the plugin's Game/GridNpcFreight.cs gives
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
"""

# files of the plugin's own added to the copied scripts: (file, its text)
EXTRA = [("Simulation/TractorFreight.cs", FREIGHT)]

PATCHES = [
    # ---- the gun: a grid mech's body (powered on) isn't taken; one held is let go when it powers on ----
    ("Simulation/GravityGun.cs",
     """            Refuse(at, now, $"won't take '{name}': a player is piloting it ({pilot})");
            return;
        }
""",
     """            Refuse(at, now, $"won't take '{name}': a player is piloting it ({pilot})");
            return;
        }

        foreach (Entity x in joined)
        {
            string no = GravityLink.Refuses?.Invoke(x);
            if (no != null)
            {
                Refuse(at, now, $"won't take '{name}': {no}");
                return;
            }
        }
"""),
    ("Simulation/GravityGun.cs",
     """            LetGo($"a player is at its controls ({pilot})");
            return false;
        }
""",
     """            LetGo($"a player is at its controls ({pilot})");
            return false;
        }

        foreach (Entity x in joined)
        {
            string no = GravityLink.Refuses?.Invoke(x);
            if (no != null)
            {
                LetGo(no);
                return false;
            }
        }
"""),
    # ---- the gun: Shift + mouse turns what it holds ----
    ("Simulation/GravityLink.cs",
     "    public static long KeysAt;\n",
     "    public static long KeysAt;\n" + LINK_EXTRA),
    ("Simulation/GravityGun.cs",
     """            if (held == null && !assisting)
                return;

            if (client)
            {
                if (entity != GravityLink.ClientCharacter || !GravityLink.ClientGunInHand || now - GravityLink.ServerAimedAt >= 150)
                    return;
            }
            else
            {
                Entity tool = entity.TryGet<ToolsComponent>()?.CurrentTool;
                if (!IsGun(tool) || !tool.Get<GunToolComponent>().IsAimingDownSights || (!assisting && entity != held.Wielder))
                    return;
            }
""",
     """            if (held == null && !assisting)
                return;

            // (Grid Robotics: Shift held while the gun holds a grid: the mouse turns the grid, the view stays still)
            bool turning = held != null && entity.Data.TryGet<AdvancedCharacterControlData>(out AdvancedCharacterControlData sprint) && sprint.IsSprinting;
            if (client)
            {
                if (entity != GravityLink.ClientCharacter || !GravityLink.ClientGunInHand
                    || (now - GravityLink.ServerAimedAt >= 150 && !(turning && GravityLink.Holding)))
                    return;
            }
            else
            {
                Entity tool = entity.TryGet<ToolsComponent>()?.CurrentTool;
                if (!IsGun(tool) || (!tool.Get<GunToolComponent>().IsAimingDownSights && !turning) || (!assisting && entity != held.Wielder))
                    return;
            }
"""),
    ("Simulation/GravityGun.cs",
     """            data.Rotation = new Vector3(data.Rotation.X, data.Rotation.Y, 0f);
""",
     """            if (turning)
            {
                if (client)
                {
                    lock (GravityLink.Gate)
                    {
                        GravityLink.LookX += data.Rotation.X;
                        GravityLink.LookY += data.Rotation.Y;
                        GravityLink.LookAt = now;
                    }
                }

                data.Rotation = Vector3.Zero;   // (the view stays still: the mouse turns the grid)
            }
            else
            {
                data.Rotation = new Vector3(data.Rotation.X, data.Rotation.Y, 0f);
            }
"""),
    ("Simulation/GravityGun.cs",
     """            if (steering)
                turn = Steer(held, now, dt, forward, up, right);
""",
     """            if (steering)
                turn = Steer(held, now, dt, forward, up, right);
            turn += LookTurn(now, dt, up, right);   // (Grid Robotics: Shift + mouse)
"""),
    ("Simulation/GravityGun.cs",
     """            turn += forward * (spin * TurnRate);   // E: clockwise as you see it
        return turn;
    }
""",
     """            turn += forward * (spin * TurnRate);   // E: clockwise as you see it
        return turn;
    }

    private const float LookGain = 1f;   // the grid turns as far as the view would have (radians for radians)

    /// <summary>Shift held (Grid Robotics): the mouse turns what the gun holds about the view's up (left and right) and
    /// right (up and down), as far as the view would have turned (its look, taken from the engineer by Hush).</summary>
    private static Vector3 LookTurn(long now, float dt, Vector3 up, Vector3 right)
    {
        float pitch, yaw;
        lock (GravityLink.Gate)
        {
            pitch = GravityLink.LookX;
            yaw = GravityLink.LookY;
            GravityLink.LookX = GravityLink.LookY = 0f;
            if (now - GravityLink.LookAt > 150)
                return Vector3.Zero;
        }

        if (dt <= 0f || (pitch == 0f && yaw == 0f))
            return Vector3.Zero;

        GravityLog.Once("look-turn", "Shift held: the mouse turns what the gun holds");
        return (-up * yaw - right * pitch) * (LookGain / dt);
    }
"""),
    # ---- the Tractor Beam Turret: right click + mouse turns, Shift + W/S slides ----
    ("Simulation/GravityLink.cs",
     "        return space >= 0 ? name[(space + 1)..] : name;\n    }\n}\n",
     "        return space >= 0 ? name[(space + 1)..] : name;\n    }\n}\n" + CONTROLS),
    ("Simulation/TractorTurret.cs",
     "        hold.Turn = now - hold.AssistAt < 200 ? hold.AssistTurn : Vector3.Zero;\n",
     "        if (atControls)\n            TurretControls(hold, in wt, forward, now);   // (Grid Robotics: right click + mouse, Shift + W/S)\n"
     "        hold.Turn = now - hold.AssistAt < 200 ? hold.AssistTurn : Vector3.Zero;\n"),
    ("Simulation/TractorTurret.cs",
     "    private static void Slide(Hold hold, float ahead, float dt)\n",
     """    private const float ControlsTurnGain = 1f;   // the grid turns as far as the turret's aim would have (radians for radians)
    private static long _controlsTickAt;

    /// <summary>At the turret's controls (Grid Robotics' plugin reads the keys: TractorControls): right click held turns what
    /// it holds with the mouse, about the view's up (left and right) and right (up and down), as far as the turret would
    /// have turned (its aim stays: the plugin keeps the mouse from it); Shift + W/S slide it nearer or farther.</summary>
    private static void TurretControls(Hold hold, in WorldTransform wt, Vector3 forward, long now)
    {
        float yaw, pitch, slide;
        Vector3D at;
        long when;
        lock (TractorControls.Gate)
        {
            yaw = TractorControls.LookX;
            pitch = TractorControls.LookY;
            slide = TractorControls.Slide;
            at = TractorControls.BlockAt;
            when = TractorControls.At;
            TractorControls.LookX = TractorControls.LookY = 0f;
        }

        float dt = Math.Clamp((now - _controlsTickAt) / 1000f, 0f, 0.1f);
        _controlsTickAt = now;
        if (now - when > 200 || (at - wt.Position).LengthSquared() > 2.25 || dt <= 0f)
            return;

        Vector3 blockUp = Vector3.Transform(Vector3.Up, wt.Orientation);
        Vector3 right = Vector3.Cross(forward, blockUp);
        if (right.LengthSquared() < 1e-6f)
            right = Vector3.Transform(Vector3.Right, wt.Orientation);
        right = Vector3.Normalize(right);
        Vector3 up = Vector3.Cross(right, forward);
        if (yaw != 0f || pitch != 0f)
        {
            hold.AssistTurn = (-up * yaw + right * pitch) * (ControlsTurnGain / dt);
            hold.AssistAt = now;
            GravityLog.Once("turret-turn", "tractor turret: right click held: the mouse turns what it holds");
        }

        if (slide != 0f)
            Slide(hold, slide, dt);
    }

    private static void Slide(Hold hold, float ahead, float dt)
"""),
    # ---- the Ship Gravity Wave Gun on a grid mech's arm: its freight orders (TractorFreight, EXTRA) ----
    ("Simulation/TractorTurret.cs",
     "        if (hold.Grid != null)\n            Steer(hold, atControls, in wt, lens, eye, forward, now);\n",
     "        if (hold.Fixed)\n            Freight(hold, block, in wt, lens, now);   // (Grid Robotics: a grid mech's freight orders)\n"
     "        if (hold.Grid != null)\n            Steer(hold, atControls, in wt, lens, eye, forward, now);\n"),
    ("Simulation/TractorTurret.cs",
     "            string what = InTheBeam(hold.Block, hold.Group, lens, end, hold.Skip, 0.5f);\n",
     "            string what = InTheBeam(hold.Block, FreightPasses(hold), lens, end, hold.Skip, 0.5f);   // (Grid Robotics: through its mech)\n"),
    ("Simulation/TractorTurret.cs",
     "            if (top != null && (hold.Group.Contains(top) || top.TryGet<CharacterHitReceiverComponent>() != null))\n",
     "            if (top != null && (hold.Group.Contains(top) || FreightPassesThrough(hold, top) || top.TryGet<CharacterHitReceiverComponent>() != null))\n"),
    ("Simulation/TractorTurret.cs",
     "        List<Entity> joined = GravityGrids.AssemblyOf(grid);\n        Entity anchor = GravityGun.StationIn(joined);\n",
     "        List<Entity> joined = GravityGrids.AssemblyOf(grid);\n"
     "        string body = GravityLink.Refuses == null ? null : joined.Select(GravityLink.Refuses).FirstOrDefault(x => x != null);   // (Grid Robotics)\n"
     "        if (body != null)\n        {\n            Refuse(hold, at, now, why = $\"won't take '{name}': {body}\");\n            return why;\n        }\n\n"
     "        Entity anchor = GravityGun.StationIn(joined);\n"),
]


def apply(scripts: Path):
    for rel, text in EXTRA:
        (scripts / rel).write_text(text, encoding="utf-8", newline="")
    n = 0
    for rel, old, new in PATCHES:
        if old == new:
            continue
        p = scripts / rel
        t = p.read_text(encoding="utf-8")
        if old not in t:
            raise SystemExit(f"gravity patch: {rel}: its text isn't there any more (Gravity Waves changed): {old[:80]!r}")
        p.write_text(t.replace(old, new, 1), encoding="utf-8", newline="")
        n += 1
    print(f"gravity patches: {n} applied, {len(EXTRA)} file(s) added")
