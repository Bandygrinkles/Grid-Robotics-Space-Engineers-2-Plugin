using System;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;

namespace GridRobotics.Game;

/// <summary>
/// The editor's view flown about with keys, in FK, IK and GK alike. The view still turns about a point and zooms toward it
/// as before; the keys move that point and the view with it, along the view's own axes, and roll the view about its line of
/// sight. The grid, its stage and GK's real copy stay where they are: only the camera moves. The keys are RigHotkeys' (they
/// can be changed); Shift held flies faster. Q and E also twist a part held with the left button in FK and IK: then they do
/// that.
///
/// Later that day; and Orbit Cam: on, the view orbits as before; off, "the same kind of camera movement the spectator mode
/// camera has": a drag turns it where it stands (ViewStay) and the wheel moves it forward and back (ViewDolly).
/// </summary>
sealed partial class RigView
{
    /// <summary>Each refresh while the editor shows (not posing in the world): the view moved and rolled by the keys held.</summary>
    void ViewFly(float dt)
    {
        if (dt <= 0f || !_vOk || _typeId != null) return;   // (a value or a name being typed: its keys are the text's)
        bool shift = GridNpc.RigKeyDown(0x10);
        float fwd = FlyKey("cam_fwd", shift) - FlyKey("cam_back", shift);
        float side = FlyKey("cam_right", shift) - FlyKey("cam_left", shift);
        // (never up while a part is held with the mouse: Space holds or frees it then, GkKeys.)
        float rise = (_drag >= 0 ? 0f : FlyKey("cam_up", shift)) - FlyKey("cam_down", shift);
        // (Q and E twist the part held with the left button in FK and IK, SocketKeys: then the view doesn't roll)
        bool twisting = SocketHeld() > 0;
        float roll = twisting ? 0f : FlyKey("cam_roll_left", shift) - FlyKey("cam_roll_right", shift);
        if (fwd == 0f && side == 0f && rise == 0f && roll == 0f) return;
        float speed = Math.Clamp(_vDist * 0.8f, 1.5f, 400f) * (shift ? 3f : 1f) * RigStageLook.CamSpeed;   // (m/s: nearly as far as the view stands back, each second, at the Camera speed)
        var pan = _pan + (_vEye * -fwd + _vRight * side + _vUp * rise) * (speed * dt);
        // (inside the stage's backdrop, with room for the view's own distance: RigStage.Shell)
        float most = RigStage.Shell * 0.3f;
        if (pan.LengthSquared() > most * most) pan = Vector3.Normalize(pan) * most;
        _pan = pan;
        if (roll != 0f) _roll = WrapPi(_roll + roll * 1.2f * (shift ? 2f : 1f) * MathF.Max(0.2f, RigStageLook.CamSpeed) * dt);
    }

    float _vCx, _vCy;   // where the canvas's middle is on the game's view (-1..1): View

    /// <summary>Orbit Cam off: the view turned where it stands (the place it turns about moved round it instead).</summary>
    void ViewStay(Vector3 was)
    {
        Basis(out var r, out var u, out var e);
        float d = _vDist;
        var now = Centre + _pan + e * d - r * (d * _vCx * _vTan * _vAspect) - u * (d * _vCy * _vTan);
        var pan = _pan + (was - now);
        float most = RigStage.Shell * 0.3f;
        if (pan.LengthSquared() > most * most) pan = Vector3.Normalize(pan) * most;
        _pan = pan;
    }

    /// <summary>Orbit Cam off: the wheel moves the view forward (turned away) or back, a step of an eighth of how far it
    /// stands back, at the Camera speed.</summary>
    void ViewDolly(double notches)
    {
        float n = (float)Math.Clamp(notches, -4, 4);
        float by = MathF.Max(0.25f, _vDist * 0.12f) * n * RigStageLook.CamSpeed;
        var pan = _pan - _vEye * by;
        float most = RigStage.Shell * 0.3f;
        if (pan.LengthSquared() > most * most) pan = Vector3.Normalize(pan) * most;
        _pan = pan;
    }

    /// <summary>The view back on the grid's middle, upright (a view button, another grid picked).</summary>
    void ViewHome() { _pan = Vector3.Zero; _roll = 0f; }

    static readonly string[] ViewKeyIds = { "cam_fwd", "cam_back", "cam_left", "cam_right", "cam_up", "cam_down", "cam_roll_left", "cam_roll_right" };

    /// <summary>Any thread: is one of the view's keys down now (whatever else is held)? The game's screen keys wait
    /// meanwhile, while the editor's tab shows (RigScreenKeyPatch).</summary>
    internal static bool ViewKeyHeld()
    {
        foreach (var id in ViewKeyIds) { var b = RigHotkeys.Get(id); if (b != null && b.Vk > 0 && GridNpc.RigKeyDown(b.Vk)) return true; }
        return false;
    }

    /// <summary>One of the view's keys held: its key, with its Ctrl and Alt as set (Shift free: held, the view flies
    /// faster; a key set with Shift wants it).</summary>
    static float FlyKey(string id, bool shift)
    {
        var b = RigHotkeys.Get(id);
        if (b == null || b.Vk <= 0 || !GridNpc.RigKeyDown(b.Vk)) return 0f;
        bool ctrl = GridNpc.RigKeyDown(0x11), alt = GridNpc.RigKeyDown(0x12);
        return (b.Vk == 0x11 || ctrl == b.Ctrl) && (b.Vk == 0x12 || alt == b.Alt) && (!b.Shift || shift) ? 1f : 0f;
    }
}

/// <summary>
/// The game's own screen keys (G: its build screen, I, K, M, ...) held back while the rig editor's tab shows and one of
/// the editor's view keys is down. Any other time, and any other key, they do as they always do.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch]
static class RigScreenKeyPatch
{
    static System.Reflection.MethodBase TargetMethod()
    {
        var t = HarmonyLib.AccessTools.TypeByName("Keen.Game2.Client.WorldObjects.Shared.PlayerKeybindsInputHandlerComponent");
        return t == null ? null : HarmonyLib.AccessTools.Method(t, "ToggleScreen");
    }

    static bool Prepare() => TargetMethod() != null;

    static bool Prefix() => !(RigUi.TerminalOpen && RigUi.EditorUp && RigView.ViewKeyHeld());
}
