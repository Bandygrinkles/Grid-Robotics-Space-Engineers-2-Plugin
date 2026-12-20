// Gravity Waves: the Gravity Wave Gun, a player's side (runs only on players' computers, compiled against the
// simulation scripts). Each frame it hands the server the view the hold follows (the camera's in first person, the gun
// barrel's in third), where the beam leaves the gun, and whether the gun is in hand; while a grid is held, it draws the
// beam from the gun to where it grips the grid, with the game's 3D UI (GravityBeamDraw), in the player's suit colour
// (SkinComponent.SuitColor: the game syncs it to every player's game, so anyone's beam can take its wielder's).
using System;
using Keen.Game2.Client.GameSystems.CameraSystems.Modes;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.OWT;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Gravity;

/// <summary>The Gravity Wave Gun's player side: the view, the muzzle, the beam.</summary>
public static partial class GravityGunClient
{
    /// <summary>Where the beam leaves the gun, in its model's axes (the orb's front: GravityIds, from the forge).</summary>
    private static readonly Vector3 Barrel = new(GravityIds.BarrelX, GravityIds.BarrelY, GravityIds.BarrelZ);

    /// <summary>The gun's beams' glow drawn in towards their neon core (GravityBeamDraw's fade: 0.6 of its spread past the
    /// core, out to 7.8 cm from the middle), so it stays inside the housing. The Tractor Beam Turret's keep theirs.</summary>
    private const float BeamFade = 0.6f;

    private static Entity _heldGrid;   // the client's copy of the held grid
    private static int _heldId = -1;   // the hold (GravityLink.HoldId) it was found for
    private static readonly object Look = new();   // guards the search
    private static bool _looking;   // finding the client's copy of the held grid (FindHeld, each grid, the next frame)
    private static Vector3D _lookAt;   // where the server's held grid's centre is
    private static Entity _best;   // the client's grid nearest to it so far
    private static double _bestDistance;
    private static long _lookedAt;   // when the search started
    private static int _beams;
    private static long _beamSaidAt;
    private static Entity _spinning;   // the gun whose orb spins fast (stage 3)
    private static bool _spinOff;   // (its spin failed once: left at its own speed)
    private static ColorSRGB? _tint;   // the beam's colour this frame: the player's suit's (null: the green)
    private static ColorSRGB _suitSaid, _trimSaid;   // the suit's colours last told in the log
    private static bool _suitTold;
    private static long _suitSaidAt;

    /// <summary>Where 3D UI may be drawn: after its camera update, before it is sent to be rendered (the game's own
    /// drawers' place).</summary>
    [After(typeof(UI3DSessionComponent.UpdateJob))]
    [Before(typeof(UI3DSessionComponent.RenderJob))]
    private class DrawGroup : JobGroup
    {
    }

    /// <summary>After the game has placed everything for the frame.</summary>
    [After(typeof(TransformsFinalized))]
    private class ClientLate : JobGroup
    {
    }

    /// <summary>Once a frame, on the client's session components (the entity with its 3D UI): the view, the muzzle and
    /// the gun in hand for the server's side; the beam while a grid is held.</summary>
    [DrawGroup]
    [MustHave(typeof(UI3DSessionComponent))]
    private static void ClientFrame(Entity entity)
    {
        UI3DSessionComponent ui;
        Vector3D muzzle = default;
        bool ours;
        try
        {
            ui = entity.Get<UI3DSessionComponent>();
            Session session = entity.GetSession();
            if (GravityLink.ClientSession != session)
            {
                GravityLink.ClientSession = session;
                GravityLog.Say("client side running (its 3D UI found: the beam can be drawn)");
            }

            PlayerControllerComponent controller = session.TryGet<ClientPlayersSessionComponent>()?.LocalPlayerController;
            Entity me = controller?.GetBottomControllable()?.Entity;
            Entity tool = me?.TryGet<ToolsComponent>()?.CurrentTool;
            ours = tool != null && tool.GetComposition()?.Guid == GravityIds.GunClientComposition;
            GravityLink.ClientCharacter = me;
            GravityLink.ClientGunInHand = ours;
            _tint = null;
            SkinComponent skin = me?.TryGet<SkinComponent>();
            if (skin != null)
            {
                ColorSRGB suit = skin.SuitColor;
                ColorSRGB trim = skin.SuitSecondaryColor;
                _tint = GravityBeamDraw.SuitTint(skin);   // (its colour; black, its trims')
                if (ours && (!_suitTold || suit.R != _suitSaid.R || suit.G != _suitSaid.G || suit.B != _suitSaid.B
                             || trim.R != _trimSaid.R || trim.G != _trimSaid.G || trim.B != _trimSaid.B)
                    && GravityLink.Now - _suitSaidAt > 1500)   // (not every step while the suit menu is scrolled through)
                {
                    _suitTold = true;
                    _suitSaid = suit;
                    _trimSaid = trim;
                    _suitSaidAt = GravityLink.Now;
                    GravityLog.Say(_tint is ColorSRGB c
                        ? $"beam colour: the suit's (sRGB {suit.R},{suit.G},{suit.B}, trims {trim.R},{trim.G},{trim.B}) at full strength ({c.R},{c.G},{c.B})"
                        : $"beam colour: the suit and its trims are black (sRGB {suit.R},{suit.G},{suit.B}, trims {trim.R},{trim.G},{trim.B}): the gravity generator's green");
                }
            }

            bool assisting = GravityLink.Now - GravityLink.AssistAt < 300;   // (its keys steering what a Tractor Beam Turret holds)
            Spin(ours && (GravityLink.Holding || assisting || GravityLink.Now - GravityLink.FlashAt < 400) ? tool : null);
            if (ours)
                GravityLog.Once("in-hand", $"the Gravity Wave Gun in hand (client): {tool}");

            Entity mode = controller?.CameraSystem?.ActiveCameraController;
            bool firstPerson = mode?.TryGet<FirstPersonCameraComponent>() != null || (mode?.TryGet<ThirdPersonCameraComponent>()?.InFirstPerson ?? false);
            Vector3 way = default;
            if (ours)
            {
                WorldTransform held = tool.Data.GetWorldTransform();
                muzzle = held.Position + (Vector3D)Vector3.Transform(Barrel, held.Orientation);
                way = Vector3.Normalize(Vector3.Transform(Vector3.Forward, held.Orientation));
            }

            Entity camera = controller?.CameraSystem?.RenderCameraEntity;
            if (camera != null)
            {
                Quaternion turn = camera.Data.GetWorldTransform().Orientation;
                bool alongBarrel = ours && !firstPerson;   // (third person: the barrel's way)
                lock (GravityLink.Gate)
                {
                    GravityLink.ViewFrom = alongBarrel ? muzzle : ui.CameraTransform;
                    GravityLink.ViewForward = alongBarrel ? way : Vector3.Transform(Vector3.Forward, turn);
                    GravityLink.ViewUp = Vector3.Transform(Vector3.Up, turn);
                    GravityLink.ViewRight = Vector3.Transform(Vector3.Right, turn);
                    GravityLink.ViewAt = GravityLink.Now;
                    if (ours)
                    {
                        GravityLink.Muzzle = muzzle;
                        GravityLink.MuzzleAt = GravityLink.Now;
                    }
                }
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("ClientFrame (the view)", e);
            return;
        }

        TractorTurretClient.Draw(ui);   // (the Tractor Beam Turrets' beams: in this job too, all the 3D UI drawn one after another)
        if (ours)
            Flash(ui, muzzle);
        if (ours && !GravityLink.Holding && GravityLink.Now - GravityLink.AssistAt < 300)
        {
            // its keys steering what a Tractor Beam Turret holds: its beam to that grid's centre (single player: the server's
            // grid is where the player's is)
            Vector3D to;
            lock (GravityLink.Gate)
                to = GravityLink.AssistTo;
            GravityBeamDraw.Draw(ui, muzzle, to, GravityLink.Now / 1000.0, _tint, 1f, BeamFade);
            GravityLog.Once("assist-beam", "the gun's beam to what a Tractor Beam Turret holds (its keys steer it)");
        }

        if (!GravityLink.Holding || !ours)
            return;

        try
        {
            Entity grid = Found();
            if (!Whole(grid))
                return;

            WorldTransform gridAt = grid.Data.GetWorldTransform();
            Vector3D to = GravityGun.Centre(grid, in gridAt);
            if (GravityLink.GripFound && GravityLink.Now - GravityLink.GripAt < 500)   // (on the grid's outside, where it holds)
                to = gridAt.Position + (Vector3D)Vector3.Transform(GravityLink.GripLocal, gridAt.Orientation);
            GravityBeamDraw.Draw(ui, muzzle, to, GravityLink.Now / 1000.0, _tint, 1f, BeamFade);
            long now = GravityLink.Now;
            if (++_beams == 1 || now - _beamSaidAt > 30000)
            {
                _beamSaidAt = now;
                GravityLog.Say($"beam drawn ({_beams} frames so far): {(to - muzzle).Length():0.0} m long");
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("ClientFrame (the beam)", e);
        }
    }

    /// <summary>The orb spins up while the gun works (holding a grid, a shot's flash) and back down after (the orb's
    /// rotation animation sped up by the game's own animation override, 1 fast, 0 its own speed; the
    /// gun's content sets both speeds and how fast it eases between them).</summary>
    private static void Spin(Entity want)
    {
        if (_spinOff || want == _spinning)
            return;

        try
        {
            Entity was = _spinning;
            _spinning = null;
            if (was != null && was.Scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(was))
                Keen.VRage.Core.Game.GameSystems.RigidAnimations.RigidAnimationEntityExtensions.OverrideAnimations(was, 0f);
            if (want != null && want.Scene != null)
            {
                Keen.VRage.Core.Game.GameSystems.RigidAnimations.RigidAnimationEntityExtensions.OverrideAnimations(want, 1f);
                _spinning = want;
                GravityLog.Once("orb", "the orb spins up while the gun works (the game's animation override)");
            }
        }
        catch (Exception e)
        {
            _spinOff = true;
            _spinning = null;
            GravityLog.Failed("Spin (the orb left at its own speed)", e);
        }
    }

    /// <summary>A shot's flash (stage 2): at nothing, the beam a moment into the air (0.15 s); refused (a station, too
    /// heavy, piloted), the beam red to what it hit, fading (0.35 s).</summary>
    private static void Flash(UI3DSessionComponent ui, Vector3D muzzle)
    {
        try
        {
            int kind = GravityLink.FlashKind;
            if (kind == 0)
                return;

            float age = (GravityLink.Now - GravityLink.FlashAt) / 1000f;
            float last = kind == 2 ? 0.35f : 0.15f;
            if (age < 0f || age >= last)
                return;

            float strength = 1f - age / last;
            Vector3D to = kind == 2 ? GravityLink.FlashTo : muzzle + (Vector3D)(GravityLink.ViewForward * 8f);
            GravityBeamDraw.Flash(ui, muzzle, to, GravityLink.Now / 1000.0, strength, kind == 2, _tint, 1f, BeamFade);
        }
        catch (Exception e)
        {
            GravityLog.Failed("Flash", e);
        }
    }

    /// <summary>An entity whole in the client's scene: in it and constructed (a grid being taken apart stays in the scene a
    /// moment; reading it then throws, and a throw each frame costs the frame).</summary>
    private static bool Whole(Entity e) =>
        e != null && e.Scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e);

    /// <summary>The client's copy of the held grid: the client's grid nearest to where the server's is (single player:
    /// the same world), searched for when the held grid changes and again every second (FindHeld looks at every grid in
    /// the frame after a search starts). Null until found.</summary>
    private static Entity Found()
    {
        long now = GravityLink.Now;
        int id = GravityLink.HoldId;
        lock (Look)
        {
            if (_looking && now - _lookedAt > 30)   // (a frame's FindHeld has looked at every grid: take the nearest)
            {
                _looking = false;
                if (_best != null && _bestDistance < 5.0)
                {
                    if (_best != _heldGrid)
                        GravityLog.Say($"beam: the held grid found in the client's scene ({_best}, {_bestDistance:0.00} m from the server's)");
                    _heldGrid = _best;
                    _heldId = id;
                }
                else
                {
                    GravityLog.Once("not-found", $"beam: no grid in the client's scene within 5 m of the held one (nearest {_bestDistance:0.0} m)");
                }
            }

            if (_heldGrid != null && !Whole(_heldGrid))   // (taken apart or gone: looked for again, not read each frame)
                _heldGrid = null;
            bool stale = _heldGrid == null || id != _heldId || now - _lookedAt > 1000;
            if (stale && !_looking && now - GravityLink.HeldAt < 500)
            {
                _looking = true;
                _lookAt = GravityLink.HeldCentre;
                _best = null;
                _bestDistance = double.MaxValue;
                _lookedAt = now;
            }

            return id == _heldId ? _heldGrid : null;
        }
    }

    /// <summary>While a search is on, each grid in the client's scene: is it the nearest to where the server's held grid
    /// is?</summary>
    [ClientLate]
    [MustHave(typeof(CubeGridComponent))]
    private static void FindHeld(Entity entity)
    {
        try
        {
            if (!_looking || !GravityLink.IsClient(entity))
                return;

            WorldTransform wt = entity.Data.GetWorldTransform();
            lock (Look)
            {
                if (!_looking)
                    return;

                double d = (GravityGun.Centre(entity, in wt) - _lookAt).Length();
                if (d < _bestDistance)
                {
                    _bestDistance = d;
                    _best = entity;
                }
            }
        }
        catch (Exception e)
        {
            GravityLog.Failed("FindHeld", e);
        }
    }
}
