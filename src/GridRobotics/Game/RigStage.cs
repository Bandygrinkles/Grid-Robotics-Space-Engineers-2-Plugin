using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's picture of the actual grid.
///
/// Where the stage is: a random place thousands of km from the player, a new one each time the editor comes up, well
/// outside every gravity field (FarSpot). Only the picture is there: the player, their grid and the editor's work stay
/// where they are.
///
/// The game's own projection renderer draws it: one preview host (the block placer's, the one a blueprint is shown with
/// before it is pasted) per sub-grid, each given that grid alone as the game writes it for a blueprint (GridNpc.RigHoloMake,
/// simulation thread), each moved every frame to where the editor's pose has its part. They stand on a stage of their own,
/// out in open space (nothing there to hide them or be in their way), and while the editor's tab shows, the game's
/// camera is put there too, looking at them as the editor's view is turned (RigStageCameraPatch: the transform the renderer
/// is given, nothing else of the game's camera). The editor's panel is see-through where the picture is (RigUi), and its
/// handles are drawn over it with the same view.
///
/// The stage has walls of its own: a shell 2,500 m out, seen from inside, plain black and taking no light (tools/rigstage).
/// It hides the sky and the sun from the stage's view. (The Builders Skybox's globe was on it for a day)
///
/// Nothing of the world's is let onto the stage: the stage is put where no grid or character is within its walls, and
/// looked over a few times a second; anything coming near, the stage is somewhere else at once (it is only this player's
/// picture: its holograms, walls and camera are placed afresh every frame, so the move doesn't show).
///
/// A second copy of the grid can stand on the stage, off to where the editor's small live window is: the real one's
/// parts as they are in the world this moment (Ask.Live), so the player sees what it is doing while they edit.
///
/// The holograms are made, moved and removed on the client's own thread (its session's update, before the frame's jobs);
/// the backdrop, a render entity, in the client's frame (RenderTick). What to show comes from the UI thread as a whole
/// Ask at a time, and lapses by itself a moment after the editor stops asking (its tab hidden, the terminal closed,
/// anything gone wrong): all of it is removed and the camera is the game's again.
/// </summary>
static class RigStage
{
    /// <summary>What the editor wants shown: a subject's parts, each where its pose has it, seen from a view (all in the
    /// subject's pose space).</summary>
    internal sealed class Ask
    {
        public int Id; public Matrix[] Pose; public Vector3 Centre;
        public Vector3 CamAt, Up, Eye;   // the view: where it is, its up, the way back from what it looks at
        public Matrix[] Live;            // the live copy: the real one's parts as they are now (null: none shown)
        public Vector3 LiveShift;        // ... and how far from the picture's middle its own lies
        public bool Real;                // GK: it is built for real on the stage (GridNpcGk.cs): once the client sees those grids, the hologram is taken down
        public bool Gk;                  // GK is on (its copy being built, or there): the stage doesn't move away from it
        public long Until;
    }

    /// <summary>Where the stage is (the editor's own space in the world), for what it shows: GK builds the real one there.</summary>
    internal sealed class StageAt { public int Id; public WorldTransform At; }
    internal static volatile StageAt StageNow;
    internal static volatile bool RealSeen;   // GK: the client sees the real copy on the stage (its hologram is down)
    static long _realCheckAt, _realDiagAt; static bool _realLogged;
    const long Grace = 10000;   // ms past an ask's deadline the stage and its camera stay (a hitch, not the editor closing)
    sealed class Keep { public Vector3D Anchor, Home; public Quaternion Rot; }
    static Keep _gkKeep;   // the stage GK's real copy was built on: kept while GK is on

    internal const float Shell = 2500f;   // the backdrop's radius (tools/rigstage/faces.py; 200 m: the view couldn't back off from a ship)
    internal const float Clear = 200f;          // how far from the world's things the stage keeps, and how near a real grid counts as on it (the shell's old size)
    internal static volatile Ask Wanted;
    // The world's sun is the stage's light: the stage is turned to it, so it shines on the stage's top from above whatever
    // the time of day where the player is (SunLit), from in front of the subject, or flipped, from behind it. (Before, the
    // stage was level with the player's ground and flipping turned it over: one way up the sun was under its floor.)
    internal static volatile bool FlipSides; static volatile bool _restage; static bool _sunLogged;
    static long _gkSeenAt = -100000;   // (the last moment GK was on: its copy's grids may still be on the stage a while after)
    /// <summary>The stage's frame before it is turned to the sun: level with the player's ground, its front the player's
    /// view (GK turns the wind where the player stands onto the stage with it: GridNpcGkAir.cs).</summary>
    internal sealed class Ground { public Quaternion Rot; }
    internal static volatile Ground GroundNow;
    internal static void Flip() { FlipSides = !FlipSides; _restage = true; }
    internal static volatile int ShownId;       // the subject whose hologram is up (0: none)
    internal static volatile float Fov = 1.2f;  // the game's field of view (up and down, radians), as its camera last gave it
    internal static volatile RigCam RealCam;    // the game's own view (the player's), whatever the stage shows
    internal static volatile string Failed;     // why no hologram can be shown this session (null: it can)

    sealed class CamSet { public WorldTransform At; public long Until; }
    static volatile CamSet _cam;
    static bool _camWas;

    static PreviewHostComponent[] _hosts, _live; static RelativeTransform[] _rootBack;
    static int _hostsId, _hostsVersion, _next, _liveNext;
    static Session _session;
    static bool _staged; static Vector3D _anchor; static Quaternion _rot = Quaternion.Identity;
    static BlockPlacerEntityComponentDefinition _placer;
    static bool _upLogged, _liveLogged;
    static Vector3D _home; static long _clearAt; static int _moves;   // (kept clear of the world's things: Others, Free)
    internal static volatile (Vector3D At, float R)[] Fields;         // the gravity fields the simulation knows (NoteFields)
    static long _fieldsAt;
    internal static volatile bool CamOn;                               // the renderer has the stage's view this frame

    // the backdrop: a model of the mod's own (sdkmod/GridRobotics/Assets/RigStage/RigStage.model)
    static readonly Guid SkyModel = new("10f0f133-77ef-4588-3113-2ea7478e6ecf");
    sealed class SkyAt { public WorldTransform At; }
    static volatile SkyAt _skyWant;
    static SkyAt _skyFor; static RootEntity _skyRoot; static ModelEntity _sky; static bool _skyUp, _skyFailed, _skyLogged;

    static bool Enabled => Tuning.B("rig_hologram", true);

    /// <summary>The client's session is about to update (its own thread): the holograms made, moved or removed.</summary>
    internal static void ClientUpdate(Session client)
    {
        try
        {
            long now = Environment.TickCount64;
            if (_restage) { _restage = false; Drop(client); }   // (its sides flipped: staged anew, the other way up)
            var ask = Wanted;
            // (asked for again each frame while the editor shows, with a short deadline; a long hitch (27,000 blocks built
            // for real for GK: 5 s) outlived it, the stage dropped, the camera snapped back to the player, and a fresh
            // stage was picked 11,400 km from the copy, which was never seen from there. Ten seconds' grace: the editor
            // takes the ask away itself when it closes)
            bool on = ask != null && now < ask.Until + Grace && Failed == null && Enabled;
            var holo = on ? GridNpc.RigLink.Holo : null;
            if (holo == null || holo.Id != ask.Id || holo.Parts == null || ask.Pose == null || ask.Pose.Length != holo.Parts.Length) { Drop(client); return; }
            if (_hosts != null && (_hostsId != holo.Id || _hostsVersion != holo.Version || !ReferenceEquals(_session, client)))
            {
                // the same grid read again (its blocks changed, a part broke off): its picture is made anew on the stage
                // as it stands, the view kept; another grid, or another world: the stage goes too
                if (_staged && _hostsId == holo.Id && ReferenceEquals(_session, client)) Swap(client);
                else Drop(client);
            }
            if (!_staged && (ask.Gk || ask.Real) && _gkKeep != null)
            {
                // GK's real copy stands on the last stage: that stage again, never a new place (its copy would be left behind)
                _anchor = _gkKeep.Anchor; _rot = _gkKeep.Rot; _home = _gkKeep.Home;
                GroundNow = new Ground { Rot = _rot };
                _staged = true; _clearAt = now + 250;
                _skyWant = new SkyAt { At = new WorldTransform(_anchor, _rot) };
                ModLog.Write("rig editor: its stage is put back where GK's real copy stands (it had been dropped meanwhile)");
            }
            if (!_staged)
            {
                var real = RealCam;
                if (real == null) return;
                // the stage: out in open space, far from every planet (rig_stage_far=0: high over the player), level to
                // the player's ground
                var up = World.Up.LengthSquared() > 0.5f ? Vector3.Normalize(World.Up) : real.Up;
                var toSun = SunDir(client);
                if (FlipSides && toSun == null) up = -up;   // (no sun known: turned over, as before)
                var fwd = real.Fwd - up * Vector3.Dot(real.Fwd, up);
                if (fwd.LengthSquared() < 0.01f) { fwd = real.Up - up * Vector3.Dot(real.Up, up); }
                if (fwd.LengthSquared() < 0.01f) fwd = Vector3.Cross(up, Vector3.Right);
                _home = real.Pos + (Vector3D)(up * Math.Clamp(Tuning.F("rig_stage_height", 600f), Shell + 20f, 20000f));
                _rot = World.Stand(_home, Vector3.Normalize(fwd), up).Orientation;
                GroundNow = new Ground { Rot = _rot };
                if (toSun is Vector3 sunWay) _rot = SunLit(_rot, sunWay);
                if (Tuning.B("rig_stage_far", true)) _home = FarSpot(client, real.Pos);
                _anchor = Free(Others(client), _home, out string inWay);   // (where nothing of the world's is)
                if (inWay != null) ModLog.Write($"rig editor: its stage stands {(_anchor - _home).Length():0} m aside (clear of {inWay})");
                _staged = true; _clearAt = now + 250;
                _skyWant = new SkyAt { At = new WorldTransform(_anchor, _rot) };   // (its walls: RenderTick)
            }
            // (GK's real copy stands on the stage itself: never a thing to move the stage away from, while it is built,
            // while it stands there, nor for a while after GK is left while its grids are taken away one by one.)
            if (ask.Gk || ask.Real) { _gkSeenAt = now; if (_gkKeep == null || _gkKeep.Anchor != _anchor) _gkKeep = new Keep { Anchor = _anchor, Rot = _rot, Home = _home }; }
            else if (now - _gkSeenAt > 8000) _gkKeep = null;
            if (!(ask.Gk || ask.Real) && now >= _clearAt && now - _gkSeenAt > 8000)
            {
                // something of the world's came near (a ship flown in): the stage is somewhere else at once
                _clearAt = now + 250;
                var others = Others(client);
                string who = Hit(others, _anchor, Clear + 15f);
                if (who != null)
                {
                    var to = Free(others, _home, out _);
                    if ((to - _anchor).LengthSquared() > 1)
                    {
                        if (_moves++ < 5) ModLog.Write($"rig editor: {who} came into its stage: the stage is moved {(to - _anchor).Length():0} m to a clear place (its picture stays as it was)");
                        _anchor = to;
                        _skyWant = new SkyAt { At = new WorldTransform(_anchor, _rot) };
                    }
                }
            }
            // pose space to the world: the subject's middle on the stage's anchor
            var stage = new WorldTransform(_anchor - (Vector3D)Vector3.Transform(ask.Centre, _rot), _rot);
            var known = StageNow;
            if (known == null || known.Id != holo.Id || (known.At.Position - stage.Position).LengthSquared() > 1e-6 || known.At.Orientation != stage.Orientation) StageNow = new StageAt { Id = holo.Id, At = stage };
            int n = holo.Parts.Length;
            // GK: the real one stands there. Does this client see it (grids about the stage's middle)? Then the hologram
            // comes down and the view stays; else (not told of grids that far off) the hologram goes on, moved as the real
            // one moves
            if (ask.Real)
            {
                if (now >= _realCheckAt)
                {
                    _realCheckAt = now + 300;
                    bool seen = false;
                    foreach (var o in Others(client)) if (o.Name != "an asteroid" && (o.At - _anchor).LengthSquared() < (double)Clear * Clear * 0.6) { seen = true; break; }
                    if (seen != RealSeen || !_realLogged)
                    {
                        _realLogged = true;
                        ModLog.Write(seen ? "rig editor (GK): the real copy is seen on the stage: its hologram is taken down" : "rig editor (GK): no real grids are seen on the stage from here: its hologram stays up, moved as the real one moves");
                    }
                    RealSeen = seen;
                    // (not seen: what of the copy this client does have, every 5 s, so the log says whether a big copy is
                    // arriving at all. A 27,157-block ship and its 4,096-cube floor never showed in 100 s, a 153-block
                    // mech in a second)
                    if (!seen && now >= _realDiagAt)
                    {
                        _realDiagAt = now + 5000;
                        try
                        {
                            int all = 0; var have = new List<string>();
                            foreach (var g in client.GetEntitiesOfType<CubeGridComponent>())
                            {
                                if (g == null || g.Scene == null) continue;
                                all++;
                                string nm = g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "";
                                if (!nm.EndsWith(" (GK copy)", StringComparison.Ordinal)) continue;
                                int blocks = 0; try { blocks = GridNpc.GridBlocks(g).Count; } catch { }
                                have.Add($"'{nm}' ({blocks} block(s), {(g.Data.GetWorldTransform().Position - _anchor).Length():0} m from the stage's middle)");
                            }
                            ModLog.Write($"rig editor (GK): this client has {all} grid(s); of the copy: {(have.Count == 0 ? "none yet" : string.Join(", ", have))}");
                        }
                        catch { }
                    }
                }
            }
            else { RealSeen = false; _realLogged = false; }
            if (ask.Real && RealSeen)
            {
                if (_hosts != null || _live != null) Swap(client);
                var eye = new RelativeTransform(ask.CamAt, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, -ask.Eye, ask.Up))));
                _cam = new CamSet { At = eye * stage, Until = ask.Until };
                ShownId = holo.Id;
                return;
            }
            if (_hosts == null)
            {
                _hosts = new PreviewHostComponent[n]; _rootBack = new RelativeTransform[n];
                _hostsId = holo.Id; _hostsVersion = holo.Version; _next = 0; _liveNext = 0; _live = null; _session = client;
                for (int i = 0; i < n; i++)
                    if (holo.Parts[i] != null) _rootBack[i] = RelativeTransform.Inverse(holo.Parts[i].GetRelativeTransform(0));   // (its grid sits in its host where the bundle has it from its pivot)
            }
            // (a few grids a frame: a big body's blocks all at once would stall it)
            int budget = 1200;
            while (_next < n && budget > 0)
            {
                int i = _next++;
                if (holo.Parts[i] == null) continue;
                _hosts[i] = Spawn(client, holo.Parts[i], _rootBack[i] * (GridNpc.RigRel(ask.Pose[i]) * stage));
                if (_hosts[i] == null) { Drop(client); return; }
                budget -= Math.Max(50, holo.Counts[i]);
            }
            Move(_hosts, _next, ask.Pose, stage);

            // the live copy: the real one's parts as they are now, off where the editor's live window is
            if (ask.Live != null && ask.Live.Length == n)
            {
                var beside = new WorldTransform(stage.Position + (Vector3D)Vector3.Transform(ask.LiveShift, _rot), _rot);
                _live ??= new PreviewHostComponent[n];
                while (_next >= n && _liveNext < n && budget > 0)
                {
                    int i = _liveNext++;
                    if (holo.Parts[i] == null) continue;
                    _live[i] = Spawn(client, holo.Parts[i], _rootBack[i] * (GridNpc.RigRel(ask.Live[i]) * beside));
                    if (_live[i] == null) { Drop(client); return; }
                    budget -= Math.Max(50, holo.Counts[i]);
                }
                Move(_live, _liveNext, ask.Live, beside);
                if (!_liveLogged && _liveNext >= n) { _liveLogged = true; ModLog.Write("rig editor: a live copy of the grid stands beside the picture (the real one's parts as they are in the world)"); }
            }
            else if (_live != null) { Remove(client, _live); _live = null; _liveNext = 0; }

            var view = new RelativeTransform(ask.CamAt, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, -ask.Eye, ask.Up))));
            _cam = new CamSet { At = view * stage, Until = ask.Until };
            ShownId = holo.Id;
            if (!_upLogged) { _upLogged = true; ModLog.Write($"rig editor: the actual grid is shown as a projection ({holo.Parts.Count(p => p != null)} grid(s), {holo.Blocks} block(s)), on a stage {(_anchor - RealCam.Pos).Length() / 1000:0.0} km from the player; the camera looks at it while the editor's tab shows"); }
        }
        catch (Exception e)
        {
            Fail("it failed (see the log)");
            ModLog.Error("rig editor: its hologram", e);
            try { Drop(client); } catch { }
        }
    }

    /// <summary>The way to the world's sun from anywhere (its light is the same everywhere); null: not known.</summary>
    static Vector3? SunDir(Session client)
    {
        try
        {
            Keen.VRage.Core.Game.GameSystems.Sun.ISun sun = client.TryGet<Keen.VRage.Core.Game.GameSystems.Sun.ISun>();
            if (sun == null) try { sun = client.SessionComponents.Single<Keen.VRage.Core.Game.GameSystems.Sun.ISun>(); } catch { }
            if (sun == null) return null;
            var n = sun.GetSunNormal();   // (the way its light goes: SolarGeneratorComponent's DirectionToSun is its opposite)
            if (!(n.LengthSquared() > 0.25f)) return null;
            return -Vector3.Normalize(n);
        }
        catch (Exception e) { if (!_sunLogged) { _sunLogged = true; ModLog.Error("rig editor: the sun's direction (its stage stays level with the player's ground)", e); } return null; }
    }

    /// <summary>The stage turned the least it takes for the sun to shine on it from where its light should come from: above
    /// its top, in front of the subject and to its right (its front is -Z, the way a mech faces); flipped, above, behind it
    /// and to its left.</summary>
    static Quaternion SunLit(Quaternion rot, Vector3 toSun)
    {
        var local = Vector3.Normalize(FlipSides ? new Vector3(-0.55f, 1.25f, 1.0f) : new Vector3(0.55f, 1.25f, -1.0f));
        var now = Vector3.Normalize(Vector3.Transform(local, rot));
        var axis = Vector3.Cross(now, toSun);
        float s = axis.Length(), c = Vector3.Dot(now, toSun);
        Quaternion turn;
        if (s > 1e-5f) turn = Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, c));
        else if (c > 0f) return rot;
        else turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(now, MathF.Abs(now.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)), MathF.PI);
        // (the turn after the stage's own: of the two ways round a product of turns can be read, the one that brings the
        // light's way onto the sun's)
        var one = Quaternion.Normalize(turn * rot); var two = Quaternion.Normalize(rot * turn);
        float d1 = Vector3.Dot(Vector3.Transform(local, one), toSun), d2 = Vector3.Dot(Vector3.Transform(local, two), toSun);
        var pick = d1 >= d2 ? one : two;
        if (!_sunLogged)
        {
            _sunLogged = true;
            ModLog.Write($"rig editor: its stage is turned to the world's sun: it shines on the stage's top from {MathF.Asin(Math.Clamp(Vector3.Dot(Vector3.Transform(Vector3.Up, pick), toSun), -1f, 1f)) * 180f / MathF.PI:0} deg up, {(FlipSides ? "behind" : "in front of")} the subject (whatever the time of day where the player is)");
        }
        return pick;
    }

    /// <summary>The simulation's frame, while the editor is open: the world's gravity fields noted for the stage's place
    /// (the client may not have the far ones).</summary>
    internal static void NoteFields(Session server)
    {
        long now = Environment.TickCount64;
        if (Fields != null && now < _fieldsAt) return;
        _fieldsAt = now + 5000;
        try { Fields = FieldsOf(server); } catch { }
    }

    static (Vector3D At, float R)[] FieldsOf(Session session)
    {
        var list = new List<(Vector3D, float)>();
        foreach (var e in session.GetEntitiesOfType<GravityGeneratorComponent>())
        {
            var g = e?.TryGet<GravityGeneratorComponent>();
            if (g == null || e.Scene == null) continue;
            float r = g.AffectDistance;
            list.Add((e.Data.GetWorldTransform().Position, r > 0 && r < 1e9f ? r : 0f));
        }
        return list.ToArray();
    }

    /// <summary>A random place in open space for the stage: 5,000 to 20,000 km from the player in any direction, and no
    /// nearer a gravity field's middle than three times its reach plus 200 km (planets, moons; further out if a pick
    /// lands near one).</summary>
    static Vector3D FarSpot(Session client, Vector3D from)
    {
        var fields = new List<(Vector3D At, float R)>();
        try { fields.AddRange(FieldsOf(client)); } catch { }
        var sim = Fields;
        if (sim != null) fields.AddRange(sim);
        var rng = new Random();
        double reach = 5e6 + rng.NextDouble() * 1.5e7;
        Vector3D at = from; double nearest = double.MaxValue;
        for (int i = 0; i < 64; i++, reach *= 1.25)
        {
            double z = 2 * rng.NextDouble() - 1, a = 2 * Math.PI * rng.NextDouble(), r = Math.Sqrt(Math.Max(0, 1 - z * z));
            at = from + new Vector3D(r * Math.Cos(a), r * Math.Sin(a), z) * reach;
            bool clear = true; nearest = double.MaxValue;
            foreach (var f in fields)
            {
                double d = (at - f.At).Length();
                nearest = Math.Min(nearest, d);
                if (d < 3.0 * f.R + 200000.0) { clear = false; break; }
            }
            if (clear) break;
        }
        ModLog.Write($"rig editor: its stage is out in open space, {(at - from).Length() / 1000:0} km from the player"
                     + (fields.Count > 0 ? $", {nearest / 1000:0} km from the nearest of {fields.Count} gravity field(s)" : " (no gravity fields known)")
                     + "; a new random place each time the editor comes up");
        return at;
    }

    /// <summary>The world's things that could show on a stage: its grids (each as a ball round its box) and characters.
    /// The holograms' own grids aren't among them (they hang under their hosts).</summary>
    static List<(Vector3D At, float R, string Name)> Others(Session client)
    {
        var list = new List<(Vector3D, float, string)>();
        try
        {
            var mine = new HashSet<Entity>();
            foreach (var hosts in new[] { _hosts, _live })
                if (hosts != null) foreach (var h in hosts) { var he = h?.Entity; if (he != null) mine.Add(he); }
            foreach (var g in client.GetEntitiesOfType<CubeGridComponent>())
            {
                if (g == null || g.Scene == null) continue;
                bool own = false;
                for (var e = g; e != null && !own; e = e.TryGet<HierarchyComponent>()?.Parent) own = mine.Contains(e);
                if (own) continue;
                var wt = g.Data.GetWorldTransform();
                Vector3D at = wt.Position; float r = 30f;
                if (g.Data.TryGet<BoundingBoxData>(out var bb))
                {
                    var box = bb.BoundingBox;
                    float half = 0.5f * (box.Max - box.Min).Length();
                    if (half > 0 && half < 50000f) { r = half; at += (Vector3D)Vector3.Transform(0.5f * (box.Max + box.Min), wt.Orientation); }
                }
                list.Add((at, r, $"'{g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "a grid"}'"));
            }
            foreach (var c in client.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>())
                if (c != null && c.Scene != null) list.Add((c.Data.GetWorldTransform().Position, 3f, "a character"));
            // asteroids: each as a ball round its box and 5 km more, so the stage is put where none shows near it (planets
            // have their own reach: FarSpot keeps far from them)
            foreach (var v in client.GetEntitiesOfType<Keen.VRage.Voxels.Components.VoxelPhysicsComponent>())
            {
                if (v == null || v.Scene == null || v.TryGet<Keen.VRage.Voxels.Components.VoxelPlanetComponent>() != null) continue;
                var wt = v.Data.GetWorldTransform();
                Vector3D at = wt.Position; float r = 500f;
                if (v.Data.TryGet<BoundingBoxData>(out var bb))
                {
                    var box = bb.BoundingBox;
                    float half = 0.5f * (box.Max - box.Min).Length();
                    if (half > 0 && half < 50000f) { r = half; at += (Vector3D)Vector3.Transform(0.5f * (box.Max + box.Min), wt.Orientation); }
                }
                list.Add((at, r + 5000f, "an asteroid"));
            }
        }
        catch (Exception e) { if (!_othersLogged) { _othersLogged = true; ModLog.Error("rig editor: looking for what is near its stage", e); } }
        return list;
    }
    static bool _othersLogged;

    /// <summary>What reaches within r of a place (null: nothing).</summary>
    static string Hit(List<(Vector3D At, float R, string Name)> others, Vector3D at, float r)
    {
        foreach (var o in others)
        {
            double d = r + o.R;
            if ((o.At - at).LengthSquared() < d * d) return o.Name;
        }
        return null;
    }

    /// <summary>A place for the stage with nothing of the world's in or near it: its home (over the player) if that is
    /// clear, else the nearest clear one round it (out to the sides and up, 450 m a step). inWay: what was at its home.</summary>
    static Vector3D Free(List<(Vector3D At, float R, string Name)> others, Vector3D home, out string inWay)
    {
        const float room = Clear + 150f;   // (well clear: a ship flying by doesn't move it again at once)
        inWay = Hit(others, home, room);
        if (inWay == null) return home;
        var up = Vector3.Transform(Vector3.Up, _rot); var fwd = Vector3.Transform(Vector3.Forward, _rot); var right = Vector3.Transform(Vector3.Right, _rot);
        for (int ring = 1; ring <= 40; ring++)
        {
            float d = ring * 450f;
            var straight = home + (Vector3D)(up * d);
            if (Hit(others, straight, room) == null) return straight;
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.PI / 4;
                var side = fwd * MathF.Cos(a) + right * MathF.Sin(a);
                var level = home + (Vector3D)(side * d);
                if (Hit(others, level, room) == null) return level;
                var over = home + (Vector3D)((side + up) * (d * 0.7071f));
                if (Hit(others, over, room) == null) return over;
            }
        }
        return home + (Vector3D)(up * 20000f);
    }

    static PreviewHostComponent Spawn(Session client, EntityBundle bundle, WorldTransform at)
    {
        var spawner = client.TryGet<IEntitySpawner>();
        _placer ??= Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<BlockPlacerEntityComponentDefinition>().FirstOrDefault(d => d.PreviewerPrefab != null);
        if (spawner == null || _placer == null) { Fail("the game's projection renderer wasn't found"); return null; }
        var ob = _placer.PreviewerPrefab.Get();
        ob.OB<WorldTransformComponent, WorldTransformComponentObjectBuilder>().Transform = at;
        var host = spawner.SpawnEntity(ob).Get<PreviewHostComponent>();
        host.Entity.Get<ProjectionSourceComponent>().ProjectionData = bundle;
        host.Show();
        return host;
    }

    static void Move(PreviewHostComponent[] hosts, int upTo, Matrix[] pose, WorldTransform stage)
    {
        for (int i = 0; i < upTo && i < hosts.Length; i++)
        {
            var h = hosts[i];
            if (h == null) continue;
            var e = h.Entity;
            if (e == null || e.Scene == null) { hosts[i] = null; continue; }
            var w = _rootBack[i] * (GridNpc.RigRel(pose[i]) * stage);
            e.Data.SetWorldTransform(in w);
        }
    }

    static void Fail(string why)
    {
        if (Failed != null) return;
        Failed = why;
        ModLog.Write($"rig editor: no hologram this session: {why}; the editor shows its joints alone");
    }

    static void Remove(Session client, PreviewHostComponent[] hosts)
    {
        if (hosts == null) return;
        var spawner = client.TryGet<IEntitySpawner>();
        foreach (var h in hosts)
        {
            try { var e = h?.Entity; if (e != null && e.Scene != null) spawner?.DeleteEntity(e); }
            catch (Exception ex) { ModLog.Error("rig editor: removing its hologram", ex); }
        }
    }

    static void Drop(Session client)
    {
        _cam = null; ShownId = 0; _staged = false; _skyWant = null; StageNow = null; RealSeen = false;
        var hosts = _hosts; var live = _live;
        if (hosts == null && live == null) return;
        _hosts = null; _live = null; _rootBack = null; _next = 0; _liveNext = 0;
        var session = _session; _session = null;
        if (!ReferenceEquals(session, client)) return;   // (another world's: gone with it)
        Remove(client, hosts); Remove(client, live);
    }

    /// <summary>The holograms taken down, the stage, its backdrop and the view kept: the same grid's picture is put up
    /// again from its grids as they are now.</summary>
    static void Swap(Session client)
    {
        var hosts = _hosts; var live = _live;
        _hosts = null; _live = null; _rootBack = null; _next = 0; _liveNext = 0;
        Remove(client, hosts); Remove(client, live);
    }

    /// <summary>Client frame: the game's terminal opened on one of its screens by its id (as its missions open one), on the
    /// player's own character. False: no terminal controller or no character to open it on.</summary>
    internal static bool OpenTerminal(string screenId)
    {
        var client = World.Client;
        var tc = client?.TryGet<Keen.Game2.Client.GameSystems.Interaction.TerminalControllerSessionComponent>();
        var who = client?.TryGet<Keen.Game2.Client.GameSystems.PlayerControl.ClientPlayersSessionComponent>()?.LocalPlayerController?
            .GetTopControllable<Keen.Game2.Client.WorldObjects.Character.CharacterControllableComponent>()?.Entity;
        if (tc == null || who == null) return false;
        var sel = new Keen.Game2.Client.WorldObjects.Shared.PlayerKeybindsInputHandlerDefinition.TerminalScreenIdSelection(new Keen.Game2.Client.UI.TerminalScreen.TerminalScreenId(screenId));
        _ = tc.OpenTerminal(sel, who, who);
        return true;
    }

    /// <summary>The world closed: its holograms and the backdrop went with it.</summary>
    internal static void Forget()
    {
        RigStageLook.Forget();   // (the game's own light settings back; the ground's lines down)
        _hosts = null; _live = null; _rootBack = null; _next = 0; _liveNext = 0; _session = null; _cam = null; ShownId = 0; _staged = false; Wanted = null; _placer = null;
        _skyWant = null; _skyFor = null; _skyUp = false; CamOn = false; _moves = 0;
        RigUi.PickOn = false; RigUi.PickEsc = false;   // (a picking under way ends with the world: Escape is the game's again)
        StageNow = null; RealSeen = false;
    }

    /// <summary>The client's frame (the game's own drawing calls are made from it): the stage's backdrop put up round it,
    /// and taken down with it.</summary>
    internal static void RenderTick()
    {
        if (_skyFailed) return;
        try
        {
            var want = Tuning.B("rig_backdrop", true) && RigStageLook.BackOn ? _skyWant : null;   // (Background off: the world's own sky)
            if (want == null)
            {
                if (_skyUp) { _skyUp = false; _skyFor = null; _sky.Dispose(); _skyRoot.Dispose(); }
                return;
            }
            if (World.Render == null) return;
            if (!_skyUp)
            {
                var at = want.At; var model = SkyModel;
                _skyRoot = World.Render.CreateRootEntity("Grid Robotics rig stage", in at);
                _sky = World.Render.CreateModelEntity("Grid Robotics rig stage backdrop", new ResourceHandle(in model), RelativeTransform.Identity, _skyRoot,
                                                      RenderFlags.Visible | RenderFlags.SkipCulling | RenderFlags.SkipFarPlaneCulling);
                _skyUp = true; _skyFor = want;
                if (!_skyLogged) { _skyLogged = true; ModLog.Write($"rig editor: its stage has its backdrop (a plain black shell {Shell:0} m out: the sky and the sun don't show)"); }
            }
            else if (!ReferenceEquals(_skyFor, want)) { _skyFor = want; _skyRoot.UpdateTransform(want.At); }
        }
        catch (Exception e)
        {
            _skyFailed = true; _skyUp = false;
            ModLog.Error("rig editor: its stage's backdrop (the world's sky shows instead)", e);
        }
    }

    /// <summary>The renderer is given the camera (each frame): the game's own view is noted, and while the stage shows, the
    /// stage's view takes its place (a cut, not a move, as it comes and goes).</summary>
    internal static void Camera(ref WorldTransform at, ref float fov, ref bool smooth)
    {
        var q = at.Orientation;
        RealCam = new RigCam(at.Position, Vector3.Transform(Vector3.Forward, q), Vector3.Transform(Vector3.Up, q), Vector3.Transform(Vector3.Right, q));
        if (fov > 0.01f) Fov = fov;
        var c = _cam;
        bool on = c != null && Wanted != null && Environment.TickCount64 < c.Until + Grace;   // (not asked for any more: the game's own at once; a hitch past the deadline: still the stage's)
        if (on) at = c.At;
        CamOn = on;
        if (on != _camWas) { _camWas = on; smooth = false; }
    }
}

/// <summary>The camera the renderer draws the world from: the rig editor's stage while its picture shows (RigStage).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(RenderSettings), nameof(RenderSettings.SetCameraParameters))]
static class RigStageCameraPatch
{
    static bool _errLogged;

    static void Prefix(ref WorldTransform cameraTransform, ref float fov, ref bool smooth)
    {
        try { RigStage.Camera(ref cameraTransform, ref fov, ref smooth); }
        catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("rig editor: its stage's camera", e); } }
    }
}

/// <summary>The HUD's markers (GPS, antennas, ore): not drawn over the rig editor's stage (they point at the world's
/// places, which its view doesn't show).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(Keen.Game2.Client.GameSystems.GPS.GPSMarkerRenderSessionComponent), "DrawHUDMarkers")]
static class RigStageMarkersPatch
{
    static bool Prefix() => !RigStage.CamOn;
}
