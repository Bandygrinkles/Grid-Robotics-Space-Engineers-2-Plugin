using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HarmonyLib;
using Keen.Game2.Client.UI.TerminalScreen;
using Keen.VRage.Library.Localization;
using GridRobotics.Core;
using GridRobotics.Render;
using ColorSRGB = Keen.VRage.Library.Mathematics.ColorSRGB;
using Quaternion = Keen.VRage.Library.Mathematics.Quaternion;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using Vector3D = Keen.VRage.Library.Mathematics.Vector3D;
using VMatrix = Keen.VRage.Library.Mathematics.Matrix;
using Rig = GridRobotics.Game.GridNpc.Rig;
using RigClip = GridRobotics.Game.GridNpc.RigClip;
using RigMechView = GridRobotics.Game.GridNpc.RigMechView;
using RigSnapshot = GridRobotics.Game.GridNpc.RigSnapshot;
using RigSubKey = GridRobotics.Game.GridNpc.RigSubKey;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor: a "Robotics" category in the game's terminal (any terminal, or the inventory screen), its one tab "Grid
/// Rigging".
///
/// Left: the player's mechs and robots (and saved designs), and the picked one's parts as the mod reads them (what each is
/// to the invisible puppet: body, head, an arm's or leg's segment, a twist, something riding along), each marked dynamic or
/// custom for the clip being edited. Middle: the body in 3D as it is posed now: the actual grid as a projection hologram
/// (the game's own, on a stage of its own the camera looks at through the see-through middle of the panel: RigStage), or,
/// where that can't be had (a saved design, too many blocks), each part as its blocks' box; dragged on empty space the view
/// orbits, the wheel zooms: live (as it stands, walks, or plays a state in place) or the clip's
/// pose at the time picked; a part is dragged by its handle to turn its joint (IK: the joints above it in its limb turn
/// too), or turned with the angle bar. Right: the states (idle, walk, run, ...), each dynamic or with a clip of the
/// player's own, and the clip's keys in time.
///
/// Posing it in the world: the terminal closes and the mech itself is the picture. The player walks or flies round it as
/// they like; each part's handle is drawn on it; the handle under the crosshair is grabbed with the left button and follows
/// the crosshair (Shift: its whole limb, IK); keys step through the clip (WorldTick).
///
/// Built from plain panels, borders and text (no templated controls: the game's theme styles those its own way) and two
/// drawn controls. It never touches game state: commands go to the simulation thread (RoboBrain.ServerQueue ->
/// GridNpc.Rig*), what it shows comes back as snapshots (GridNpc.RigLink.Latest). The rig it edits is its own copy; every
/// change is sent whole and saved (GridNpc.RigStore).
/// </summary>
static class RigUi
{
    static RigView _view;   // the one editor view (made on the UI thread the first time its tab is opened), shown by each terminal in turn
    static ProgTab _prog;   // the one Grid Programming view (RigProgUi.cs)
    static HotkeysTab _keysTab;   // the one Hotkeys view (RigHotkeys.cs)
    static InfoTab _infoTab;      // the one Info view (RigInfoTab.cs)
    static CustomTab _customTab;  // the one Custom States view (RigCustomUi.cs)
    static long _lastCustomPost; static bool _customErrLogged;
    static long _lastKeysPost; static bool _keysErrLogged;

    /// <summary>UI thread: a place (or places) picked in the world for a mech's program: the terminal closes, the left
    /// button picks where the player looks, Escape ends it (the rig editor's own picking: RigView.EnterPick).</summary>
    internal static void PickPlace(string what, int id, TopLevel top)
    {
        _view ??= new RigView();
        _view.EnterPick(what, id, top);
    }
    static WeakReference<TerminalScreenViewModel> _terminal;
    static long _lastPost, _lastProgPost; static bool _progErrLogged;
    static bool _errLogged, _tabLogged, _drawErrLogged;

    internal static volatile bool TerminalOpen;   // a terminal screen is up (its cursor is the game's)
    internal static volatile bool EditorUp;       // the rig editor's tab shows: the game's screen keys wait while its view's keys are down (RigScreenKeyPatch)
    internal static long ClosedAt;                // when a terminal last closed (the picture's stage isn't asked for again as it fades)
    internal static volatile bool WorldOn;        // posing in the world is on
    internal static volatile bool WorldCursor;    // ... with the mouse cursor out, for the editor's panels over the view (RigCursor)
    internal static int WorldWheel;               // ... the wheel's notches turned with Shift held (RigWorldWheelPatch), not yet used
    internal static volatile bool WorldPosing;    // ... and takes the left button now (RigWorldClickPatch)
    internal static volatile bool PickOn;         // a grid (or a place) is being picked in the world: the left button picks, Escape ends it (RigPickEscPatch)
    internal static volatile bool PickEsc;        // ... Escape was pressed (the game's menu held back)
    static volatile bool _reopen, _selectTab, _reopened;     // the terminal is opened again on the editor's tab (picking in the world is over)
    static string _reopenTab = "Robotics/Rigging";
    internal static volatile RigCam Cam;          // the view, each client frame while the editor is about
    internal static volatile RigSpot TerminalAt;  // where the grid whose terminal is open is (null: none known)
    static Keen.VRage.DCS.Components.Entity _interacted; static bool _interactedAsked;
    internal static volatile RigGizmos Gizmos;    // what is drawn on the mech in the world (made on the UI thread, drawn each client frame)

    /// <summary>UI thread (the terminal's view model was just made): the Robotics category and its tab.</summary>
    internal static void AddTab(TerminalScreenViewModel vm)
    {
        var cat = new TerminalCategoryTab(new TerminalCategoryId("Robotics"), LocKey.FromString("Robotics"), true);
        var sub = new TerminalSubScreen(cat, new TerminalScreenId("Robotics/Rigging"), LocKey.FromString("Grid Rigging"), true, typeof(RigView), _ =>
        {
            try
            {
                // (the terminal adds a tab's control to its own content host and only hides it when it closes: the one
                // view is taken out of the host it was last shown in, so each terminal opened doesn't leave another behind)
                _view ??= new RigView();
                if (_view.Parent is Panel old) old.Children.Remove(_view);
                return _view;
            }
            catch (Exception e) { ModLog.Error("rig editor: building its view", e); return null; }
        });
        // its second tab: each mech's and robot's jobs
        var sub2 = new TerminalSubScreen(cat, new TerminalScreenId("Robotics/Programming"), LocKey.FromString("Grid Programming"), true, typeof(ProgTab), _ =>
        {
            try
            {
                _prog ??= new ProgTab();
                if (_prog.Parent is Panel old) old.Children.Remove(_prog);
                return _prog;
            }
            catch (Exception e) { ModLog.Error("grid programming: building its view", e); return null; }
        });
        AccessTools.Property(typeof(TerminalScreenViewModel), "Categories").SetValue(vm, vm.Categories.Append(cat).ToArray());
        // its third tab: the editor's hotkeys, and how it is used
        var sub3 = new TerminalSubScreen(cat, new TerminalScreenId("Robotics/Hotkeys"), LocKey.FromString("Hotkeys"), true, typeof(HotkeysTab), _ =>
        {
            try
            {
                _keysTab ??= new HotkeysTab();
                if (_keysTab.Parent is Panel old) old.Children.Remove(_keysTab);
                return _keysTab;
            }
            catch (Exception e) { ModLog.Error("rig hotkeys: building its view", e); return null; }
        });
        // its fourth tab: how the editor is used, a topic at a time
        var sub4 = new TerminalSubScreen(cat, new TerminalScreenId("Robotics/Info"), LocKey.FromString("Info"), true, typeof(InfoTab), _ =>
        {
            try
            {
                _infoTab ??= new InfoTab();
                if (_infoTab.Parent is Panel old) old.Children.Remove(_infoTab);
                return _infoTab;
            }
            catch (Exception e) { ModLog.Error("rig info: building its view", e); return null; }
        });
        // its fifth tab: each mech's own states, their clips, when they play and their jobs (RigCustomUi.cs)
        var sub5 = new TerminalSubScreen(cat, new TerminalScreenId("Robotics/CustomStates"), LocKey.FromString("Custom States"), true, typeof(CustomTab), _ =>
        {
            try
            {
                _customTab ??= new CustomTab();
                if (_customTab.Parent is Panel old) old.Children.Remove(_customTab);
                return _customTab;
            }
            catch (Exception e) { ModLog.Error("custom states: building its view", e); return null; }
        });
        // (Grid Programming first: the one the category opens on, so the editor (and a grid to load) waits until its tab is
        // picked.)
        AccessTools.Property(typeof(TerminalScreenViewModel), "SubScreens").SetValue(vm, vm.SubScreens.Append(sub2).Append(sub5).Append(sub).Append(sub3).Append(sub4).ToArray());
        _terminal = new WeakReference<TerminalScreenViewModel>(vm);
        TerminalOpen = true; System.Threading.Volatile.Write(ref ClosedAt, 0);
        try { _interacted = vm.Interacted; _interactedAsked = true; TerminalAt = null; } catch { _interacted = null; }
        if (!_tabLogged) { _tabLogged = true; ModLog.Write("rig editor: the terminal has a Robotics category (Grid Programming, Custom States, Grid Rigging, Hotkeys, Info)"); }
        _reopened = _selectTab;
        if (_selectTab)
        {
            // (opened again after picking in the world: on the tab it was left from)
            _selectTab = false; string tab = _reopenTab;
            Dispatcher.UIThread.Post(() => { try { vm.TrySelect(new TerminalScreenId(tab)); } catch { } }, DispatcherPriority.Background);
        }
    }

    /// <summary>Any thread: the terminal is opened again on one of the Robotics tabs (picking in the world is
    /// over).</summary>
    internal static void ReopenTerminal(string tab) { _reopenTab = tab; _reopen = true; }

    /// <summary>Client frame: the terminal opened the way the game opens one on a screen by its id (its missions do), on the
    /// player's own character.</summary>
    static void Reopen()
    {
        try
        {
            _selectTab = true;
            if (!RigStage.OpenTerminal(_reopenTab)) { _selectTab = false; ModLog.Write("rig editor: the terminal couldn't be opened again (open it yourself: what was picked is in the editor)"); }
        }
        catch (Exception e) { _selectTab = false; ModLog.Error("rig editor: opening the terminal again", e); }
    }

    /// <summary>The terminal showing the editor closes (posing in the world starts).</summary>
    internal static void CloseTerminal()
    {
        if (_terminal == null || !_terminal.TryGetTarget(out var vm)) return;
        Dispatcher.UIThread.Post(() =>
        {
            try { RigStage.Wanted = null; vm.Close(); }
            catch (Exception e) { ModLog.Error("rig editor: closing the terminal", e); }
        });
    }

    /// <summary>Client frame: the open editor refreshes (about thirty times a second, on the UI thread); posing in the
    /// world, the view is noted for it and its marks are drawn on the mech.</summary>
    internal static void ClientTick()
    {
        // where the grid whose terminal was opened is (read here, on the client's own thread, once)
        if (_interactedAsked)
        {
            _interactedAsked = false;
            try { var at = GridNpc.RigWhere(_interacted); if (at.HasValue) TerminalAt = new RigSpot(at.Value) { OfGrid = GridNpc.RigOfGrid(_interacted), Reopened = _reopened }; } catch { }
        }
        RigStage.RenderTick();   // (its stage's backdrop: put up and taken down in the client's frame)
        RigStageLook.RenderTick();   // (its light while its view is up, the game's own back after; its ground's lines: RigStageLook.cs)
        if (_reopen) { _reopen = false; Reopen(); }
        var pv = _prog;
        if (pv != null)
        {
            long nowP = Environment.TickCount64;
            if (nowP - _lastProgPost >= 100)
            {
                _lastProgPost = nowP;
                Dispatcher.UIThread.Post(() =>
                {
                    try { pv.Refresh(); }
                    catch (Exception e) { if (!_progErrLogged) { _progErrLogged = true; ModLog.Error("grid programming: refreshing", e); } }
                });
            }
        }
        var ct = _customTab;
        if (ct != null)
        {
            long nowC = Environment.TickCount64;
            if (nowC - _lastCustomPost >= 100)
            {
                _lastCustomPost = nowC;
                Dispatcher.UIThread.Post(() =>
                {
                    try { ct.Refresh(); }
                    catch (Exception e) { if (!_customErrLogged) { _customErrLogged = true; ModLog.Error("custom states: refreshing", e); } }
                });
            }
        }
        var kt = _keysTab;
        if (kt != null)
        {
            long nowK = Environment.TickCount64;
            if (nowK - _lastKeysPost >= (kt.Taking ? 30 : 150))
            {
                _lastKeysPost = nowK;
                Dispatcher.UIThread.Post(() =>
                {
                    try { kt.Refresh(); }
                    catch (Exception e) { if (!_keysErrLogged) { _keysErrLogged = true; ModLog.Error("rig hotkeys: refreshing", e); } }
                });
            }
        }
        var v = _view;
        if (v == null) return;
        // (the player's own view: while the editor's stage shows, the renderer's camera is the stage's)
        Cam = RigStage.RealCam ?? (World.HasCamera ? new RigCam(World.CameraPos, World.CameraForward, World.CameraUp, World.CameraRight) : null);
        if (WorldOn)
        {
            var g = Gizmos;
            if (g != null && World.HasCamera)
            {
                try
                {
                    foreach (var (a, b, c, px) in g.Lines) Fx.ScreenLine(a, b, c, px, throughWalls: true);
                    foreach (var (at, text, c, scale) in g.Texts) Fx.Text(at, text, c, scale);
                }
                catch (Exception e) { if (!_drawErrLogged) { _drawErrLogged = true; ModLog.Error("rig editor: drawing on the mech", e); } }
            }
        }
        long now = Environment.TickCount64;
        if (now - _lastPost < 33) return;
        _lastPost = now;
        Dispatcher.UIThread.Post(() =>
        {
            try { v.Refresh(); }
            catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("rig editor: refreshing", e); } }
        });
    }
}

/// <summary>The view as the game draws it (posing in the world).</summary>
sealed class RigCam
{
    public readonly Vector3D Pos; public readonly Vector3 Fwd, Up, Right;
    public RigCam(Vector3D pos, Vector3 fwd, Vector3 up, Vector3 right) { Pos = pos; Fwd = fwd; Up = up; Right = right; }
}

/// <summary>A place in the world (kept whole, read from another thread).</summary>
sealed class RigSpot
{
    public readonly Vector3D At;
    public bool OfGrid, Reopened;   // the terminal is a grid's own (opened on one of its blocks); opened again by the editor itself (after a pick in the world)
    public RigSpot(Vector3D at) { At = at; }
}

/// <summary>What the editor draws on the mech in the world: lines (a width in pixels) and words.</summary>
sealed class RigGizmos
{
    public (Vector3D A, Vector3D B, ColorSRGB C, float Px)[] Lines = Array.Empty<(Vector3D, Vector3D, ColorSRGB, float)>();
    public (Vector3D At, string Text, ColorSRGB C, float Scale)[] Texts = Array.Empty<(Vector3D, string, ColorSRGB, float)>();
}

[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch]
static class RigTabPatch
{
    static System.Reflection.MethodBase TargetMethod() => AccessTools.GetDeclaredConstructors(typeof(TerminalScreenViewModel)).First(c => !c.IsStatic);

    static void Postfix(TerminalScreenViewModel __instance)
    {
        try { RigUi.AddTab(__instance); }
        catch (Exception e) { ModLog.Error("rig editor: its terminal tab", e); }
    }
}

[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(TerminalScreenViewModel), nameof(TerminalScreenViewModel.OnClose))]
static class RigTerminalClosePatch
{
    static void Postfix()
    {
        RigUi.TerminalOpen = false; RigUi.EditorUp = false;
        System.Threading.Volatile.Write(ref RigUi.ClosedAt, Environment.TickCount64);
        RigStage.Wanted = null;   // (the game's camera is the player's again at once)
    }
}

/// <summary>Posing a mech in the world, the left button grabs its limbs: whatever is in the hand (a tool, a gun, a block
/// to place) doesn't start working on a press. (Releases pass: a tool already running still stops.)</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch]
static class RigWorldClickPatch
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        const string ns = "Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.";
        foreach (var name in new[] { "DeformationToolInputHandlerComponent", "DrillToolInputHandlerComponent", "GunToolInputHandlerComponent", "IntegrityToolInputHandlerComponent",
                                     "PaintToolInputHandlerComponent", "ThrowableToolInputHandlerComponent", "BlockTools.BlockToolInputHandlerBaseComponent" })
        {
            var t = AccessTools.TypeByName(ns + name);
            var m = t == null ? null : AccessTools.Method(t, "PrimaryAction");
            if (m != null) yield return m;
        }
    }

    [HarmonyPriority(Priority.First)]
    static bool Prefix(bool value) => !(value && (RigUi.WorldPosing || RigUi.WorldCursor || RigUi.PickOn));
}

/// <summary>Picking a grid or a place in the world for the editor, Escape ends the picking: the game's own menu doesn't
/// come up on that press.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch(typeof(Keen.Game2.Client.UI.InGame.SessionInGameUISessionComponent), nameof(Keen.Game2.Client.UI.InGame.SessionInGameUISessionComponent.CreateInGameMenuScreen))]
static class RigPickEscPatch
{
    static bool Prefix(ref Keen.VRage.Library.Utils.IObservableDisposable __result)
    {
        if (!RigUi.PickOn) return true;
        RigUi.PickEsc = true;
        __result = null;
        return false;
    }
}

/// <summary>A bar dragged to pick a value (a time, an angle), with marks on it (a clip's keys).</summary>
sealed class RigBar : Control
{
    public double Min, Max = 1, Value;
    public List<double> Marks;
    public Action<double> Changed;
    public Action RightClick;   // (right clicked: its value is typed instead, where it has one to type)
    public Action CtrlClick;    // (clicked with Ctrl held: the same)
    public IBrush Track, Fill, Thumb, Mark;
    bool _down;
    /// <summary>Being dragged now (a clip playing takes what it is set to as it goes round: RigView.OverOn).</summary>
    public bool Down => _down;

    public RigBar() { Height = 22; Margin = new Thickness(2); }

    public override void Render(DrawingContext c)
    {
        try
        {
            double w = Bounds.Width, h = Bounds.Height;
            if (w < 1 || h < 1 || Track == null) return;
            c.FillRectangle(Track, new Rect(0, 0, w, h));
            double span = Math.Max(1e-9, Max - Min), x = Math.Clamp((Value - Min) / span, 0, 1) * w;
            c.FillRectangle(Fill, new Rect(0, h * 0.35, x, h * 0.3));
            var marks = Marks;
            if (marks != null)
                foreach (double m in marks.Take(40))
                    c.FillRectangle(Mark, new Rect(Math.Clamp((m - Min) / span, 0, 1) * w - 1.5, 2, 3, h - 4));
            c.FillRectangle(Thumb, new Rect(x - 3, 0, 6, h));
        }
        catch { }   // (never out of a render pass: the game doesn't survive that)
    }

    void Set(double px)
    {
        Value = Min + Math.Clamp(px / Math.Max(1, Bounds.Width), 0, 1) * (Max - Min);
        InvalidateVisual();
        try { Changed?.Invoke(Value); } catch (Exception e) { ModLog.Error("rig editor: a bar", e); }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        e.Handled = true;
        if (RightClick != null && e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            try { RightClick(); } catch (Exception ex) { ModLog.Error("rig editor: a bar's value typed", ex); }
            return;
        }
        if (CtrlClick != null && (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            try { CtrlClick(); } catch (Exception ex) { ModLog.Error("rig editor: a bar's value typed", ex); }
            return;
        }
        _down = true; e.Pointer.Capture(this); Set(e.GetPosition(this).X);
    }
    protected override void OnPointerMoved(PointerEventArgs e) { if (_down) Set(e.GetPosition(this).X); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _down = false; e.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { _down = false; base.OnPointerCaptureLost(e); }
}

/// <summary>The body as it is posed, drawn in 3D; its parts' handles dragged, the view orbited and zoomed.</summary>
sealed class RigCanvas : Control
{
    public RigView V;
    bool _down;

    public override void Render(DrawingContext c)
    {
        try { V?.Draw(c, Bounds.Size); }
        catch (Exception e) { V?.DrawFailed(e); }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        e.Handled = true;
        // (a second button pressed while a limb is dragged: Shift + right click drops a key, the drag goes on)
        if (_down && V != null && V.Dragging) { try { V.KeyOnTheFly(); } catch (Exception ex) { ModLog.Error("rig editor: a key on the fly", ex); } return; }
        _down = true; e.Pointer.Capture(this);
        try { V?.CanvasDown(e.GetPosition(this), Bounds.Size, e.GetCurrentPoint(this).Properties.IsRightButtonPressed); }
        catch (Exception ex) { ModLog.Error("rig editor: picking a part", ex); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        try { if (_down) V?.CanvasDrag(e.GetPosition(this), Bounds.Size); else V?.CanvasHover(e.GetPosition(this)); }
        catch (Exception ex) { V?.DrawFailed(ex); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        try { V?.CanvasHover(new Point(-10000, -10000)); } catch { }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _down = false; e.Pointer.Capture(null); V?.CanvasUp(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        try
        {
            // (Shift, or Ctrl: the part held, or picked, is pushed away or pulled nearer; in GK Ctrl moves what is held;
            // else the view zooms)
            double n = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            if (V != null && !(GridNpc.RigKeyDown(0x11) && V.GkPush(n)) && !V.CanvasPush(n)) V.CanvasZoom(e.Delta.Y);
            e.Handled = true;
        }
        catch (Exception ex) { V?.DrawFailed(ex); }
    }
}

sealed partial class RigView : Border
{
    // ---- brushes (made here, on the UI thread) ----
    readonly IBrush _bg = B(0xF0, 14, 18, 24), _canvasBg = B(0xFF, 10, 13, 18), _fg = B(0xFF, 222, 228, 235), _dim = B(0xFF, 140, 150, 162),
        _btn = B(0xFF, 44, 56, 70), _btnOn = B(0xFF, 30, 120, 170), _row = B(0x00, 0, 0, 0), _rowSel = B(0xFF, 36, 70, 100), _warn = B(0xFF, 255, 120, 90),
        _custom = B(0xFF, 90, 200, 120), _dyn = B(0xFF, 110, 120, 135), _track = B(0xFF, 30, 38, 48), _fill = B(0xFF, 60, 140, 190), _thumb = B(0xFF, 235, 240, 245), _mark = B(0xFF, 240, 190, 70),
        _ground = B(0xFF, 60, 70, 82), _bone = B(0xFF, 230, 235, 240), _hudBg = B(0xB4, 8, 10, 14),
        _clear = B(0x01, 0, 0, 0),   // (all but see-through: the picture's area still takes the mouse)
        _tint = B(5, 100, 130, 180);   // (now barely there)
    // what a part is: body, head, arm, leg, rides along; picked; running into another. Each in four shades (a box's faces)
    static readonly (byte r, byte g, byte b)[] KindRgb = { (128, 138, 152), (90, 190, 120), (235, 150, 60), (80, 150, 235), (150, 120, 180), (250, 235, 120), (230, 60, 50) };
    readonly Pen _bonePen, _groundPen, _selPen, _selBoxPen, _clashPen, _ringPen, _ringHotPen, _ringSelPen;
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));

    // ---- what it shows ----
    RigSnapshot _snap; RigMechView _mech; int _selId; string _mechName = "";
    Rig _rig = new(); string _state = "idle";
    float _time; bool _playing, _demo, _ik; int _selPart = -1; int _partScroll;
    float _yaw = -0.6f, _pitch = 0.35f, _zoom = 1f;   // the 3D view: turned about the body's vertical, raised, zoomed
    // ... flown from there (RigViewFly.cs): the point it turns about moved off the body's middle (design space), and rolled
    // about its line of sight; _vDist: how far the view stands from that point (its keys' speed)
    Vector3 _pan; float _roll, _vDist = 10f;
    VMatrix[] _pose, _delta; float _fit = 1f;
    Dictionary<string, float> _copied; Dictionary<string, float> _lastSent; long _lastSentAt, _lastPing, _lastTick, _dirtyAt; bool _dirty;
    int _captureTicket = -1; string _captureFor, _captureTo;
    int _pickTicket = -1, _noteTicket = -1; string _note; long _noteUntil, _demoAt; bool _demoLoop;
    bool _touched;   // a regular grid's clip has been moved in or posed since it was picked: only then is the grid itself sent there
    // the picture's view: the game camera's own kind (its field of view, the whole window its frame), so the hologram the
    // game draws and the handles drawn here over it are one picture
    Vector3 _vRight, _vUp, _vEye, _vCam; float _vTan = 0.7f, _vAspect = 1.78f; double _vW = 1, _vH = 1, _vX0, _vY0; bool _vOk;
    bool _holoAsk, _holoKeep; int _holoSaid = -1, _shape; bool _holoFailSaid;
    IDisposable _backdropOff;
    bool HoloUp => _selId != 0 && RigStage.ShownId == _selId;
    string _listsSig = "";
    bool _drawErr;

    // ---- controls ----
    readonly TextBlock _mechText, _kindText, _status, _angleText, _timeText, _lenText, _hint, _statesHead, _statesHint;
    readonly StackPanel _partsPanel, _statesPanel;
    readonly RigCanvas _canvas; readonly RigBar _angleBar; readonly RigTimeline _timeline;
    readonly Border _fkBtn, _ikBtn, _gkBtn, _freeBtn, _bpToggle, _bpBtn, _worldGridsBtn, _playBtn, _demoBtn, _loopBtn, _worldBtn, _customABtn, _customBBtn, _backBtn, _loopPlayBtn;
    readonly Border[] _kindBtns = new Border[3];
    readonly Border _leftBack, _topBack, _lowBack, _rightBack;   // (the four panels: laid out over the game's view while posing in the world, RigViewWorld.cs)
    bool IsMachine => _mech != null && _mech.Machine;

    // (a mech's or robot's state names its clip; a regular grid's clips are picked by their own names)
    // (one of a state's further clips, made the one shown from its State Menu: RigViewState.cs)
    RigClip Clip => IsMachine ? (_state != null && _rig.Clips.TryGetValue(_state, out var mc) ? mc : null)
                  : _ruleClip != null && _rig.Clips.TryGetValue(_ruleClip, out var rc) ? rc
                  : _rig.States.TryGetValue(_state, out var n) && n != null && _rig.Clips.TryGetValue(n, out var c) ? c : null;
    bool Editing => Clip != null && !_demo;

    public RigView()
    {
        _bonePen = new Pen(_bone, 1.5); _groundPen = new Pen(_ground, 1); _selPen = new Pen(_mark, 2.5);
        _selBoxPen = new Pen(_mark, 1.2); _clashPen = new Pen(_warn, 1.5);
        _ringPen = new Pen(B(0xD8, 255, 255, 255), 1.1); _ringHotPen = new Pen(B(0xFF, 255, 255, 255), 2.4); _ringSelPen = new Pen(_mark, 1.8);
        HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*,360") };

        // left: mechs and parts
        var left = new StackPanel();
        left.Children.Add(Txt("MECHS AND ROBOTS", 14, bold: true));
        _mechText = Txt("(none yet)", 14);
        left.Children.Add(_mechText);
        _bpBtn = Btn("Blueprints", () => ToggleGridList(false));
        _worldGridsBtn = Btn("Grids in the world", () => ToggleGridList(true));
        left.Children.Add(Row(_bpBtn, _worldGridsBtn));
        _kindText = Txt("", 12, _dim); left.Children.Add(_kindText);
        string[] kinds = { "mech", "robot", "regular" }, kindNames = { "Mech", "Robot", "Regular grid" };
        for (int i = 0; i < 3; i++) { string k = kinds[i]; _kindBtns[i] = Btn(kindNames[i], () => Designate(k)); }
        left.Children.Add(Row(Txt("It is a", 12, _dim), _kindBtns[0], _kindBtns[1], _kindBtns[2]));
        left.Children.Add(Row(Btn("Add the grid I look at", () => PickGrid(true))));
        left.Children.Add(Row(Btn("Add this terminal's grid", () => PickGrid(false))));
        left.Children.Add(Txt("PARTS", 14, bold: true, top: 10));
        left.Children.Add(_partsHint = Txt("Click a part to pick it; right click: its Limb Menu. Tags: custom or dynamic, g its group, H a hand or foot, C the C.O.M. More in the Info tab.", 11, _dim, wrap: true));
        left.Children.Add(BuildPickBar());   // (the parts picked with Ctrl + click: into a group, the C.O.M, a hand: RigViewPick.cs)
        _partsPanel = new StackPanel(); left.Children.Add(_partsPanel);
        left.Children.Add(Row(Btn("up", () => PartStep(-1)), Btn("down", () => PartStep(1)), Txt("the part above / below", 11, _dim)));
        left.Children.Add(BuildGkBlocks());   // (GK: blocks to build on its floor, RigViewBlocks.cs)
        var leftBack = _leftBack = new Border { Background = _bg, Padding = new Thickness(10), Child = left };
        Grid.SetColumn(leftBack, 0); grid.Children.Add(leftBack);

        // middle: the body
        var mid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        // FK: the joint grabbed turns alone (a shoulder, then its elbow); IK: its limb's joints above it turn with it, so
        // the part grabbed goes where it is pulled GK: the body under gravity in the picture, dragged, dropped and thrown
        // (RigViewGk.cs)
        _fkBtn = Btn("FK", () => SetMode(0)); _ikBtn = Btn("IK", () => SetMode(1)); _gkBtn = Btn("GK", () => SetMode(2));
        _freeBtn = Btn("Constraints: on", ToggleFree);
        _worldBtn = Btn("Pose it in the world", EnterWorld);
        // (each puts a view flown off back on the grid, upright: ViewHome)
        var top = new Control[] { Btn("3D", () => { _yaw = -0.6f; _pitch = 0.35f; _zoom = 1f; ViewHome(); }), Btn("Back", () => { _yaw = 0; _pitch = 0; ViewHome(); }), Btn("Side", () => { _yaw = MathF.PI / 2; _pitch = 0; ViewHome(); }),
                      Btn("Top", () => { _yaw = 0; _pitch = MathF.PI / 2 - 0.01f; ViewHome(); }), Btn("Zero this pose", ZeroPose), Btn("Zero part", () => SetAngle(_selPart, 0)), _fkBtn, _ikBtn, _gkBtn, _freeBtn,
                      _headBtn = Btn("Head: dynamic", ToggleHead), _aimBtn = Btn("Aim: custom", ToggleAim),
                      BuildRec(), _subKeyBtn = Btn("Sub-Key: off", ToggleSubKeyMode), BuildOrbitBtn(), BuildGkDamp(), BuildAutoReset(), BuildBrightness(), BuildBackgroundBtn(), BuildFloorBtn(), BuildCamSpeed() };   // (Brightness and Background, every mode; Floor, GK; the view's Camera speed and Orbit Cam: RigViewLook.cs)   // (Auto reset beside the Dampener: RigViewGk2.cs)   // (DDK: a limb at a time, in its Limb Menu)
        _holdBtn = Btn("In world: on", () => { _hold = !_hold; _lastSent = null; _lastSentAt = 0; if (!_hold) EndDemo(); Say(_hold ? "In world: on. The real one is held in the pose you edit, and Play on mech plays on it." : "In world: off. What you edit and play shows in the editor only; the real one carries on by itself (see the live window)."); });
        _bpToggle = Btn("BP: on", ToggleOwn);
        _liveBtn = Btn("Live window: on", () => { _liveOn = !_liveOn; });
        var flipBtn = Btn("Flip sides", () =>
        {
            RigStage.Flip();
            if (_gkOn && _gkRealOn) GkRealEnd();   // (its real copy is built again on the stage's other side)
            Say(RigStage.FlipSides ? "The light comes from behind it now, from above. Flip sides again for the light from in front."
                                   : "The light comes from in front of it again, from above.");
        });
        var top2 = new Control[] { _worldBtn, _holdBtn, _liveBtn, _bpToggle, flipBtn, BuildAllSpeed(), BuildSpeedLimit(), BuildSwim() };   // (every joint's drag speed at once: RigViewKeys.cs; the speed limit, and GK's Swim beside it: RigViewGk2.cs)
        // (its rows: each group from a row of its own, a control that doesn't fit on its row put in the room left on a row above
        // before a new row is made, and nothing runs under the states panel: RigRows.cs)
        var topBars = new RigRows(); topBars.AddGroup(top); topBars.AddGroup(top2); topBars.AddGroup(BuildGk());
        var topBack = _topBack = new Border { Background = _bg, Padding = new Thickness(6, 8, 6, 4), Child = topBars };
        Grid.SetRow(topBack, 0); mid.Children.Add(topBack);
        _canvas = new RigCanvas { V = this, MinHeight = 320 };
        Grid.SetRow(_canvas, 1); mid.Children.Add(_canvas);
        mid.Children.Add(BuildLive());   // (_livePanel)
        _angleBar = NewBar(); _angleBar.Min = -180; _angleBar.Max = 180; _angleBar.Changed = v => SetAngle(_selPart, (float)v);
        _angleBar.CtrlClick = _angleBar.RightClick = () => NumBegin("the picked part's value", (float)_angleBar.Min, (float)_angleBar.Max, "0.##", "", v => { _angleBar.Value = v; _angleBar.InvalidateVisual(); SetAngle(_selPart, v); });
        _angleText = Txt("pick a part", 13);
        var ang = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*") };
        ang.Children.Add(_angleText); Grid.SetColumn(_angleBar, 1); ang.Children.Add(_angleBar);
        _status = Txt("", 12, _dim, wrap: true);
        // (its right end: GK's Drag strength, RigViewGk2.cs; where)
        var statusRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        statusRow.Children.Add(_status);
        var strength = BuildGkStrength(); Grid.SetColumn(strength, 1); statusRow.Children.Add(strength);
        var lowBars = new StackPanel(); lowBars.Children.Add(ang); lowBars.Children.Add(statusRow);
        var lowBack = _lowBack = new Border { Background = _bg, Padding = new Thickness(6, 4, 6, 8), Child = lowBars };
        Grid.SetRow(lowBack, 2); mid.Children.Add(lowBack);
        Grid.SetColumn(mid, 1); grid.Children.Add(mid);

        // right: states and the clip
        var right = new StackPanel();
        _statesHead = Txt("STATES", 14, bold: true); right.Children.Add(_statesHead);
        _statesHint = Txt("each is dynamic (the mod's own animation) or a clip of your own; right click one for its menu", 11, _dim, wrap: true); right.Children.Add(_statesHint);
        _statesPanel = new StackPanel(); right.Children.Add(_statesPanel);
        WireStates();   // (the wheel scrolls the list; a right click on its heading: Add State, Paste State, Saved states)
        _demoBtn = Btn("Play on mech", () => ToggleDemo(false));
        _loopPlayBtn = Btn("Loop on the grid", () => ToggleDemo(true));
        _loopPlayBtn.IsVisible = false;
        right.Children.Add(_demoRow = Row(_demoBtn, _loopPlayBtn));
        _customABtn = Btn("Custom: from dynamic", () => { if (IsMachine) NewClip(); else MakeCustom(true); });
        _customBBtn = Btn("Custom: blank", () => { if (IsMachine) RenameClip(); else MakeCustom(false); });
        right.Children.Add(_customRow = Row(_customABtn, _customBBtn));
        _backBtn = Btn("Back to dynamic", BackToDynamic);
        right.Children.Add(_backRow = Row(_backBtn));
        right.Children.Add(Txt("CLIP", 14, bold: true, top: 10));
        _timeText = Txt("", 12, _dim); right.Children.Add(_timeText);
        _timeline = new RigTimeline(); WireTimeline();
        right.Children.Add(_timeline);
        _playBtn = Btn("Play", () => { _playing = !_playing; if (_playing) { EndDemo(); _touched = true; } MarkPlay(); });
        _subLoopBtn = Btn("Subs only: off", ToggleSubLoop);
        right.Children.Add(Row(Btn("< key", () => StepKey(-1)), Btn("key >", () => StepKey(1)), Btn("+ key", AddKey), Btn("- key", RemoveKey), _playBtn, _subLoopBtn));
        _undoBtn = Btn("Undo", Undo); _redoBtn = Btn("Redo", Redo);
        _keyPlayBtn = Btn("Key while playing: on", () =>
        {
            _liveKey = !_liveKey; _over.Clear(); _smoothTouched.Clear();
            Say(_liveKey ? "What you drag while the clip plays goes into its keys (the key the play head is nearest), as before."
                         : "What you drag while the clip plays only moves for the moment: let go and the clip has it back. Nothing is keyed until this is on again.");
        });
        right.Children.Add(Row(_undoBtn, _redoBtn, _keyPlayBtn));
        _lenText = Txt("", 13);
        _loopBtn = Btn("Loop: on", () => { var c = Clip; if (c == null) return; c.Loop = !c.Loop; Changed(); });
        Action<float> lenSet = v => { var lc = Clip; if (lc != null) Lengthen(v - lc.Length); };
        TypeOn(_lenText, "the clip's length", 0.2f, 30f, "0.0#", "s", lenSet);
        right.Children.Add(Row(Txt("Length", 13), Btn("-", Typed(() => Lengthen(-0.1f), "the clip's length", 0.2f, 30f, "0.0#", "s", lenSet)), _lenText,
                               Btn("+", Typed(() => Lengthen(0.1f), "the clip's length", 0.2f, 30f, "0.0#", "s", lenSet)), _loopBtn));
        _smoothBtn = Btn("Smoothing: off", () =>
        {
            _smoothKeys = !_smoothKeys; _smoothTouched.Clear();
            Say(_smoothKeys ? "Keys set by a drag while the clip plays are evened out over time once you let go (the strength slider: how far and how hard). Smooth clip evens out the whole clip at once."
                            : "Keys set by a drag while the clip plays stay exactly as dragged.");
        });
        _smoothText = Txt("1.0x", 12, _dim);
        // (to 3x)
        _smoothBar = NewBar(); _smoothBar.Min = 0.2; _smoothBar.Max = 3; _smoothBar.Value = 1; _smoothBar.Width = 110;
        _smoothBar.Changed = v => { _smoothStrength = (float)v; _smoothText.Text = $"{v:0.0}x"; };
        _smoothBar.CtrlClick = _smoothBar.RightClick = () => NumBegin("the smoothing strength", 0.2f, 3f, "0.0", "x", v => { _smoothBar.Value = v; _smoothBar.InvalidateVisual(); _smoothStrength = v; _smoothText.Text = $"{v:0.0}x"; });
        _smoothLabel = Txt("strength", 11, _dim);
        _smoothNowBtn = Btn("Smooth clip", SmoothAll);
        _smoothBar.IsVisible = _smoothText.IsVisible = _smoothLabel.IsVisible = _smoothNowBtn.IsVisible = false;   // (shown while Smoothing is on)
        right.Children.Add(WrapRow(Btn("Copy pose", CopyPose), Btn("Paste pose", PastePose), _smoothBtn, _smoothLabel, _smoothBar, _smoothText, _smoothNowBtn));   // (the slider wraps under: it was cut off)
        right.Children.Add(Row(Btn("Mirror left to right", () => Mirror(false)), Btn("Left to right, half a cycle on", () => Mirror(true))));
        right.Children.Add(Txt("SAVED CLIPS", 14, bold: true, top: 10));
        _libBtn = Btn("Saved clips", ToggleLibrary);
        right.Children.Add(Row(Btn("Save clip", () => SaveClip(false)), Btn("Save as new", () => SaveClip(true)), _libBtn));
        right.Children.Add(BuildMachineClips());   // (a regular grid's clips, under its states and its clip: RigViewMStates.cs)
        _hint = Txt("How the editor is used: the Info tab. Its hotkeys: the Hotkeys tab.", 11, _dim, wrap: true, top: 8);
        right.Children.Add(_hint);
        var rightBack = _rightBack = new Border { Background = _bg, Padding = new Thickness(10), Child = right };
        Grid.SetColumn(rightBack, 2); grid.Children.Add(rightBack);

        // the editor's own menus and the saved clips' list lie over it all
        _overlay = new Canvas();
        var all = new Panel();
        all.Children.Add(grid); all.Children.Add(_overlay);
        Child = all;
        AddHandler(InputElement.PointerPressedEvent, OnAnyPress, RoutingStrategies.Tunnel);
    }

    // ---- small builders ----
    TextBlock Txt(string s, double size = 13, IBrush fg = null, bool bold = false, bool wrap = false, double top = 0) => new()
    {
        Text = s, FontSize = size, Foreground = fg ?? _fg, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2 + top, 6, 2),
    };

    Border Btn(string text, Action click)
    {
        var b = new Border
        {
            Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2),
            Child = new TextBlock { Text = text, Foreground = _fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            try { click(); } catch (Exception ex) { ModLog.Error($"rig editor: '{text}'", ex); }
        };
        return b;
    }

    static StackPanel Row(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    /// <summary>A row of buttons that goes on to a second line where it would be cut off.</summary>
    static WrapPanel WrapRow(params Control[] items)
    {
        var p = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    RigBar NewBar() => new() { Track = _track, Fill = _fill, Thumb = _thumb, Mark = _mark };

    void MarkPlay() { ((TextBlock)_playBtn.Child).Text = _playing ? "Stop" : "Play"; _playBtn.Background = _playing ? _btnOn : _btn; }

    // ---- commands to the simulation ----
    static void Send(Action a) => RoboBrain.ServerQueue.Enqueue(_ => { try { a(); } catch (Exception e) { ModLog.Error("rig editor: a command", e); } });

    void Changed()
    {
        UndoNote();
        SubsTidy(Clip);   // (a key that is gone takes its sub-keys with it)
        _dirty = true; _dirtyAt = Environment.TickCount64; _listsSig = ""; _touched = true;
        EndDemo();
    }

    void EndDemo()
    {
        if (!_demo) return;
        _demo = false; int id = _selId;
        _lastSent = null; _lastSentAt = 0; _worldHold = false;   // (the pose being edited, or its standing in the world, is held again at once)
        if (IsMachine) Send(() => GridNpc.RigMachinePlay(id, null, false)); else Send(() => GridNpc.RigSetDemo(id, null));
        _demoBtn.Background = _btn; _loopPlayBtn.Background = _btn;
    }

    void ToggleDemo() => ToggleDemo(false);

    void ToggleDemo(bool loop)
    {
        if (_mech == null || !_mech.Live) { Say("A saved design isn't in the world: its clips play once one is built or spawned."); return; }
        if (_demo) { EndDemo(); return; }
        if (!_hold) { Say("In world is off: it plays in the editor only (Play). Turn In world on to play it on the real one."); return; }
        if (IsMachine && Clip == null) { Say("Make a clip first (New clip)."); return; }
        _demo = true; _playing = false; MarkPlay(); _demoAt = Environment.TickCount64; _demoLoop = loop && IsMachine;
        FlushSave();
        int id = _selId; string st = _state;
        if (IsMachine) Send(() => GridNpc.RigMachinePlay(id, st, loop)); else Send(() => GridNpc.RigSetDemo(id, st));
        (_demoLoop ? _loopPlayBtn : _demoBtn).Background = _btnOn;
    }

    /// <summary>Something told in the status line for a few seconds.</summary>
    void Say(string text) { _note = text; _noteUntil = Environment.TickCount64 + 6000; }

    void Designate(string kind)
    {
        if (_mech == null || _selId == 0) return;
        string now = IsMachine ? "regular" : _mech.Kind.StartsWith("robot", StringComparison.Ordinal) ? "robot" : "mech";
        if (kind == now) { Say($"It already is a {(kind == "regular" ? "regular grid" : kind)}."); return; }
        // (one click, and it takes effect at once: a mech or robot in the world powers down and stands up again as the new
        // one by itself.)
        if (!IsMachine && _mech.Live && _mech.Flying) { Say("It is flying: land it first, then click again."); return; }   // (as the server would say: RigDesignate)
        int id = _selId;
        FlushSave(); EndDemo();
        Say(kind == "regular" ? "Made a regular grid: powered down for good, its joints animated by hand."
          : IsMachine ? $"Made a {kind}: named \"NPC: {_mechName}\" and switched on, it stands up as one (its batteries must work)."
          : !_mech.Live ? $"It is a {kind} now: the next one built or spawned from it is one."
          : $"Made a {kind}: it powers down and stands up again as one in a few seconds.");
        RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.RigDesignate(server, id, kind); } catch (Exception e) { ModLog.Error("rig editor: designating", e); } });
    }

    /// <summary>A grid taken to animate: the one the view looks at, or the one whose terminal this is.</summary>
    void PickGrid(bool looked)
    {
        var cam = RigUi.Cam; var at = RigUi.TerminalAt;
        if (looked) EnterPick("grid", 0, null);   // (out to the player's own view: the grid looked at is clicked there)
        else
        {
            if (at == null) { Say("This terminal isn't a grid's (open one on a block of the grid), or look at the grid and add it."); return; }
            var pos = at.At;
            RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.RigPickMachine(server, pos, Vector3.Zero); } catch (Exception e) { ModLog.Error("rig editor: picking a grid", e); } });
        }
    }

    void FlushSave()
    {
        if (!_dirty || string.IsNullOrEmpty(_mechName)) return;
        _dirty = false;
        string name = string.IsNullOrEmpty(_rigName) ? _mechName : _rigName; var copy = _rig.Clone(); int id = _selId;
        if (IsMachine) Send(() => GridNpc.RigMachineStore(id, copy)); else Send(() => GridNpc.RigStoreFromEditor(name, copy));
    }

    /// <summary>The editor is on screen: in a terminal's tab that shows, or over the game's view. (A view in no window at
    /// all still reads as visible: taken off the game's view when posing in the world ended, it took the camera to its
    /// stage with no terminal up)</summary>
    bool ShownNow => IsEffectivelyVisible && TopLevel.GetTopLevel(this) != null;

    // ---- the refresh (UI thread, ~30 a second) ----
    internal void Refresh()
    {
        // (posing in the world, its panels lie over the game's view; taken into a terminal's Robotics tab again, the editor is back)
        if (_world && _worldHosted && !ReferenceEquals(Parent, _worldHost)) LeaveWorld(null);
        bool shown = ShownNow;
        RigUi.EditorUp = shown && !_world;
        if (!shown) { BigTlOff(); RigStage.Wanted = null; Backdrop(false); CloseMenu(); if (_libPanel != null) CloseLibrary(); if (_blockPanel != null) CloseBlock(); CloseLimb(); CloseState(); CloseKey(); CloseGridList(); }   // (the picture's stage goes with the tab: the camera is the game's again)
        // (the tab gone with a change not yet sent to the mech: sent now.)
        if (!shown && !_world && !_pick) { if (_dirty) FlushSave(); if (_gkRealOn) GkRealEnd(); _lastTick = 0; return; }   // (GK's real copy goes with the tab)
        long now = Environment.TickCount64;
        if (_lastTick == 0) { _lastSent = null; _lastSentAt = 0; _lastPing = 0; _holoAsk = true; RigStage.Failed = null; _holoFailSaid = false; }   // (shown again: what it holds on the mech is sent again at once; its grids are read again for the hologram)
        float dt = _lastTick == 0 ? 0f : Math.Clamp((now - _lastTick) / 1000f, 0f, 0.1f);
        _lastTick = now;
        UndoSettle(now);
        if (shown && !_world) { EditKeys(); GkKeys(); ViewFly(dt); }   // (the view flown: RigViewFly.cs)   // (Ctrl+Z, Ctrl+Y; Shift + right click while a limb is dragged)
        _snap = GridNpc.RigLink.Latest;
        var mechs = _snap.Mechs;
        // opened from a grid's own terminal: that grid is the one shown (added if it wasn't yet), once for each terminal
        // opened
        var ta = RigUi.TerminalAt;
        if (shown && ta != null && !ReferenceEquals(ta, _autoFor))
        {
            _autoFor = ta;
            if (ta.OfGrid && !ta.Reopened)
            {
                var pos = ta.At;
                RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.RigPickMachine(server, pos, Vector3.Zero, quiet: true); } catch (Exception e) { ModLog.Error("rig editor: showing the terminal's grid", e); } });
            }
        }
        if (_selId == 0 && mechs.Length > 0) Select(mechs[0].Id);
        else if (_selId != 0 && mechs.Length > 0 && !mechs.Any(m => m.Id == _selId) && _snap.T > 0)
        {
            if (_world) { LeaveWorld("Rig: the mech is gone"); return; }
            Select(mechs[0].Id);
        }
        if (_snap.PickTicket != _pickTicket)
        {
            // (a grid picked for the editor: looked at once it is listed)
            bool first = _pickTicket < 0;
            if (first || _snap.PickedId == 0) _pickTicket = _snap.PickTicket;
            else if (mechs.Any(m => m.Id == _snap.PickedId)) { _pickTicket = _snap.PickTicket; Select(_snap.PickedId); }
        }
        if (_snap.NoteTicket != _noteTicket)
        {
            bool first = _noteTicket < 0;
            _noteTicket = _snap.NoteTicket;
            if (!first && !string.IsNullOrEmpty(_snap.Note)) Say(_snap.Note);
        }
        if (now - _lastPing > 150) { _lastPing = now; int id = _selId; bool fast = shown && _liveOn; Send(() => GridNpc.RigPing(id, fast)); }
        if (_snap.Selected != null && _snap.Selected.Id == _selId)
        {
            bool fresh = _mech == null || _mech.Id != _selId || _mech.Parts.Length != _snap.Selected.Parts.Length
                         || (_snap.Selected.RigName ?? "") != _rigName;   // (animations of its own given or taken back: the other set is read)
            if (fresh && _mech != null && _mech.Id == _selId) FlushSave();
            _mech = _snap.Selected;
            GkSignsOnto(_mech);   // (a piston's way set right on GK's real copy: before this picture of it is posed, RigViewGk.cs)
            if (fresh)
            {
                _mechName = _mech.Name; _rig = _mech.Rig?.Clone() ?? new Rig(); _rigName = _mech.RigName ?? "";
                UndoReset();
                _selPart = -1; _partScroll = 0; _time = 0; _playing = false; _demo = false; _lastSent = null; _listsSig = ""; _touched = false; _ruleClip = null; _fineOn = false;
                _state = _mech.Machine ? (_rig.Clips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "") : StateOk(_state) ? _state : "idle";
                _fit = FitOf(_mech);
                MarkPlay();
                _holoAsk = true; _holoKeep = false; _shape = _mech.Shape;
                _gk = null; _gkHeld = null; _gkBodyHeld = true; if (_gkRec) _gkRec = false;
                if (_gkRealOn) GkRealEnd();   // (GK's real copy was the other one's)
                ViewHome();   // (a view flown off the last grid: on this one)
                _mState = "idle"; _clipScroll = 0;   // (a regular grid's state picked: its first, RigViewMStates.cs)
            }
            else if (_mech.Shape != _shape)
            {
                // its grids changed (a part broke off, blocks shot or ground away, something built on it): its picture is
                // read again (the one up stays until the new one is ready), its parts are as they are now
                _shape = _mech.Shape; _holoAsk = true; _holoKeep = true; _fit = FitOf(_mech); _listsSig = "";
                if (_selPart >= 0 && (_selPart >= _mech.Parts.Length || _mech.Parts[_selPart].Gone)) _selPart = -1;
                _drag = -1; _dragRing = false; _gk = null; _gkDrag = false;
                if (_gkRealOn) GkRealEnd();   // (built again from what it is now)
                Say("The grid changed: its parts and its picture are read again.");
            }
        }
        else if (_mech != null && _mech.Id != _selId) _mech = null;
        // (its custom states changed in the Custom States tab: the editor's copy takes them over)
        if (_mech != null && _snap.Selected != null && _snap.Selected.Id == _selId && (_snap.Selected.RigName ?? "") == _rigName) CustomSync(_snap.Selected.Rig);
        // Constraints off: its hinges' limits don't hold the editor's angles (the same parts, their ranges all the way round)
        if (_mech != null && _snap.Selected != null && _snap.Selected.Id == _selId && FreeNow) { _mech = Unlimited(_snap.Selected); GkSignsOnto(_mech); }
        // a clip asked for from the dynamic animation has come
        if (_captureFor != null && _snap.CaptureTicket != _captureTicket && _snap.Captured != null && _snap.CapturedFor == _captureFor)
        {
            _captureTicket = _snap.CaptureTicket;
            if (_captureInto != null && _rig.Clips.ContainsKey(_captureInto)) _rig.Clips[_captureInto] = _snap.Captured.Clone();
            else { string to = _captureTo ?? _captureFor; _rig.Clips[to] = _snap.Captured.Clone(); _rig.States[to] = to; }
            _captureFor = null; _captureTo = null; _captureInto = null; _time = 0; Changed();
        }
        // (a regular grid's clip played once is over by itself)
        if (_demo && IsMachine && now - _demoAt > 700 && !_mech.State.StartsWith("playing", StringComparison.Ordinal))
        {
            _demo = false; _lastSent = null; _lastSentAt = 0;
            _demoBtn.Background = _btn; _loopPlayBtn.Background = _btn;
        }
        var clip = Clip;
        if (_playing && clip != null)
        {
            _time += dt;
            if (GridNpc.RigLoopSpan(clip, out float loopLo, out float loopHi)) { if (_time > loopHi) _time = loopLo + (_time - loopHi) % (loopHi - loopLo); }   // (its own loop points)
            else if (_time > clip.Length) _time = clip.Loop ? _time % MathF.Max(0.05f, clip.Length) : clip.Length;
        }
        OverTick(clip, now);   // (a part held while it plays: into the key the play head is nearest)
        SubDeltaTick(clip);    // (Sub-keys only: the sub-keys' movements as channels)
        FineTick(clip, dt, now);   // (a key being fine tuned: its stretch of time, slowly, over and over)
        GkDampTick(); LookTick();
        RecTick(dt); BlockVelTick(dt, now);   // (recording while a part is held; a block's velocity moving it: RigViewRec.cs)
        if (_dirty && now - _dirtyAt > 400) FlushSave();
        if (_mech != null) _mech.Com = ComIndex();   // (the part that stays put: the pose is set round it, RigFk)
        Pose(now);
        TurnPreview();   // (a dynamic state: a joint the angle bar or its velocity turned is shown so, RigViewTurn.cs)
        if (shown && !_world) GkTick(dt);   // (GK mode: the body under gravity from here on, in the picture alone)
        else { if (_gkRec) GkRecord(); _gk = null; _gkDrag = false; if (_gkRealOn) GkRealEnd(); }
        if (shown && !_world) Picture(now);   // (in the world the mech itself is the picture)
        if (shown)
        {
            Lists();
            GridRows();
            LiveLabels();
            BlockRefresh(now);
            LimbRefresh();
            StateRefresh();
            KeyRefresh();
            PickTickBar();
            NumTick(Environment.TickCount64);
            Labels(clip);
            _canvas.InvalidateVisual();
        }
        if (_world) WorldTick(now, shown);
        if (_pick) PickTick(now, shown);
    }

    // ================= picking a grid in the world =================
    bool _pick, _pickLmbWas, _pickClosed; long _pickFrom, _pickSentAt; int _pickSentTicket, _pickSentNote;
    string _pickWhat = "grid"; int _pickId; int _pickCount;   // what is picked: a grid for the editor, or a place for a mech's program ("route", "site", "drop": GridNpcProgram.cs)

    /// <summary>what: "grid" (a grid for the editor), or a mech's program's place: "route" (patrol points, one a click
    /// until Escape), "site" (where it gathers), "drop" (where it drops off). id: the mech's.</summary>
    internal void EnterPick(string what, int id, TopLevel top)
    {
        if (_pick) return;
        if (_world) LeaveWorld(null);
        FlushSave(); EndDemo();
        _pickWhat = what; _pickId = id; _pickCount = 0;
        _pick = true; _pickClosed = false; _pickLmbWas = true; _pickSentAt = 0; _pickFrom = Environment.TickCount64;
        _cursorCheckAt = 0; _cursorTrust = null;
        RigUi.PickEsc = false; RigUi.PickOn = true;
        RigStage.Wanted = null; Backdrop(false);
        _top = top ?? TopLevel.GetTopLevel(this) ?? _top;
        ModLog.Write($"rig editor: picking in the world ({what}; the terminal closes; left click picks where the player looks; Escape ends it)");
        RigUi.CloseTerminal();
    }

    void EndPick(string why, bool reopen)
    {
        if (!_pick) return;
        _pick = false; RigUi.PickOn = false; RigUi.PickEsc = false;
        HideHud();
        if (why != null) Hud.Post(why, Hud.Kind.Info);
        ModLog.Write($"rig editor: picking in the world ended{(why != null ? $" ({why})" : "")}");
        if (reopen) RigUi.ReopenTerminal(_pickWhat == "grid" ? "Robotics/Rigging" : "Robotics/Programming");
    }

    /// <summary>
    /// Picking a grid, each refresh: once the terminal has closed, the left button sends the look's line to the
    /// simulation (the first grid on it is taken: RigPickMachine); its answer ends the picking (the terminal comes up again
    /// with the grid picked) or says there was none there (it goes on). Escape ends it with none.
    /// </summary>
    void PickTick(long now, bool shown)
    {
        if (!RigUi.PickOn) { _pick = false; HideHud(); return; }   // (the world closed meanwhile)
        bool terminal = shown || RigUi.TerminalOpen;
        if (!_pickClosed)
        {
            if (!terminal) { _pickClosed = true; _pickFrom = now; }
            else if (now - _pickFrom > 3000) { EndPick(null, false); Say("The terminal didn't close: the grid can't be picked in the world now."); }
            return;
        }
        if (terminal) { EndPick(null, false); return; }   // (the player opened a terminal themselves: the picking is over)
        if (RigUi.PickEsc) { EndPick(_pickWhat == "grid" ? "No grid added" : _pickWhat == "route" ? $"{_pickCount} patrol point(s) added" : "No place set", true); return; }
        if (now - _pickFrom > 180000) { EndPick("Picking ended (three minutes)", false); return; }
        // (is a screen of the game's up, its cursor out? told as posing in the world tells it)
        if (_cursorTrust == null)
        {
            if (_cursorCheckAt == 0) _cursorCheckAt = now + 600;
            else if (now > _cursorCheckAt) _cursorTrust = !CursorShown();
        }
        bool ui = _cursorTrust == null || (_cursorTrust == true && CursorShown());
        var cam = RigUi.Cam;
        bool lmb = GridNpc.RigKeyDown(0x01);
        if (_pickWhat != "grid")
        {
            // a place for a mech's program: where the player looks, as they click (a patrol: a point a click, until Escape)
            if (!ui && lmb && !_pickLmbWas && cam != null)
            {
                var from = cam.Pos; var along = cam.Fwd; int mech = _pickId; string what = _pickWhat;
                RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.ProgPickPlace(server, mech, what, from, along); } catch (Exception e) { ModLog.Error("grid programming: picking a place", e); } });
                _pickCount++;
                if (what != "route") { EndPick(null, true); return; }
            }
            _pickLmbWas = lmb || ui;
            ShowHud(_pickWhat == "route" ? "PATROL POINTS\nLook at the ground (or a grid) and left click: a point of its patrol, in the order clicked\nEsc: done, back to the terminal"
                  : _pickWhat == "site" ? "WHERE IT GATHERS\nLook at the ground where its drill should work and left click\nEsc: back to the terminal without setting it"
                  : "WHERE IT DROPS OFF\nLook at the ground by your containers (within 15 m of them) and left click\nEsc: back to the terminal without setting it");
            return;
        }
        if (_pickSentAt != 0)
        {
            // the simulation's answer: a grid picked (its ticket moved on), or a word why not
            if (_snap != null && _snap.PickTicket != _pickSentTicket) { EndPick(null, true); return; }
            if (_snap != null && _snap.NoteTicket != _pickSentNote) { _pickSentAt = 0; if (!string.IsNullOrEmpty(_snap.Note)) Hud.Post(_snap.Note.Length > 50 ? "No grid there: look at one and click" : _snap.Note, Hud.Kind.Warning); }
            else if (now - _pickSentAt > 2500) _pickSentAt = 0;
        }
        else if (!ui && lmb && !_pickLmbWas && cam != null)
        {
            _pickSentAt = now; _pickSentTicket = _snap?.PickTicket ?? -1; _pickSentNote = _snap?.NoteTicket ?? -1;
            var pos = cam.Pos; var dir = cam.Fwd;
            RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.RigPickMachine(server, pos, dir); } catch (Exception e) { ModLog.Error("rig editor: picking a grid", e); } });
        }
        _pickLmbWas = lmb || ui;
        ShowHud("ADD A GRID TO THE EDITOR\n" +
                "Look at a grid (a mech, a robot, or any grid with hinges, rotors or pistons) and left click\n" +
                "Esc: back to the editor without adding one");
    }

    void Select(int id)
    {
        if (_selId != 0 && _selId != id) { FlushSave(); int old = _selId; Send(() => { GridNpc.RigSetEdit(old, null); GridNpc.RigSetDemo(old, null); }); }
        _selId = id; _mech = null; _listsSig = "";
        var m = _snap?.Mechs.FirstOrDefault(x => x.Id == id);
        _mechText.Text = m?.Name ?? "(none)";
    }

    // ---- the two lists: blueprints (saved designs), and the grids in the world the editor has ----
    RigSpot _autoFor;
    Border _gridList; StackPanel _gridRows; bool _gridListWorld; int _gridScroll; string _gridSig = "";
    const int GridRowsMax = 12;

    bool _gridListUnique;
    /// <summary>The live window's "Unique Animations": the mechs and robots in the world whose animations are their own.</summary>
    void ToggleUniqueList()
    {
        bool same = _gridList != null && _gridListUnique;
        CloseGridList();
        if (same || _overlay == null) return;
        _gridListUnique = true;
        ToggleGridList(true, unique: true);
    }

    void ToggleGridList(bool world, bool unique = false)
    {
        bool same = _gridList != null && _gridListWorld == world && !unique && !_gridListUnique;
        if (!unique) { CloseGridList(); _gridListUnique = false; }
        if (same || _overlay == null) return;
        _gridListWorld = world; _gridScroll = 0; _gridSig = "";
        _gridRows = new StackPanel();
        var box = new StackPanel { Width = 290 };
        box.Children.Add(Txt(unique ? "UNIQUE ANIMATIONS" : world ? "GRIDS IN THE WORLD" : "BLUEPRINTS", 14, bold: true));
        box.Children.Add(Txt(unique ? "The mechs and robots in the world whose animations are their own, apart from their blueprint's (and those with no blueprint). Click one to edit it. BP: off makes the one picked unique."
                             : world ? "The mechs and robots that stand in the world, and the grids you added. Click one to animate it."
                                   : "The saved designs (a mech's or robot's blueprint). Click one to animate it.", 11, _dim, wrap: true));
        box.Children.Add(_gridRows);
        _gridListGame = false;
        if (!world && !unique)
        {
            _gameBpBtn = Btn("Game blueprints: import one", () => { _gridListGame = !_gridListGame; _gridScroll = 0; _gridSig = ""; });
            box.Children.Add(Row(_gameBpBtn, Txt("any blueprint you saved, read as a design", 11, _dim)));
        }
        box.Children.Add(Row(Btn("up", () => { _gridScroll = Math.Max(0, _gridScroll - 4); _gridSig = ""; }),
                             Btn("down", () => { _gridScroll += 4; _gridSig = ""; }), Btn("Close", CloseGridList)));
        _gridList = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = box };
        Canvas.SetLeft(_gridList, unique ? Math.Max(340, Bounds.Width - 360 - 300 - 12) : world ? 110 : 10); Canvas.SetTop(_gridList, unique ? 150 : 96);
        _overlay.Children.Add(_gridList);
        GridRows();
    }

    void CloseGridList()
    {
        var p = _gridList;
        _gridList = null; _gridRows = null; _gridListUnique = false;
        if (p != null) try { _overlay.Children.Remove(p); } catch { }
    }

    /// <summary>The open list's rows, made again when what is listed (or picked) changed.</summary>
    bool _gridListGame; Border _gameBpBtn;

    /// <summary>The game's saved blueprints, in the Blueprints list: click one and it is read as a design (GridNpcImport.cs).</summary>
    List<string> _gameBpNames; long _gameBpAt;

    void GameBpRows()
    {
        // (the folder listed again every two seconds at most: not each refresh)
        long now = Environment.TickCount64;
        if (_gameBpNames == null || now - _gameBpAt > 2000) { _gameBpNames = GridNpc.GameBlueprints(); _gameBpAt = now; }
        var names = _gameBpNames;
        _gridScroll = Math.Clamp(_gridScroll, 0, Math.Max(0, names.Count - GridRowsMax));
        string sig = "game/" + _gridScroll + "/" + string.Join("|", names);
        if (sig == _gridSig) return;
        _gridSig = sig;
        _gridRows.Children.Clear();
        _gridRows.Children.Add(Txt(names.Count == 0 ? "No blueprints saved in the game yet (its Blueprints folder is empty)." : "The game's saved blueprints. Click one: it is read as a design (a few seconds) and listed here with the others.", 11, _dim, wrap: true));
        foreach (var each in names.Skip(_gridScroll).Take(GridRowsMax))
        {
            string n = each;
            var name = new TextBlock { Text = n, FontSize = 13, Foreground = _fg, Width = 270, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new Border { Background = _row, Padding = new Thickness(4, 2), Child = name };
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                RoboBrain.ServerQueue.Enqueue(s => { try { GridNpc.ImportBlueprint(s, n); } catch (Exception ex) { ModLog.Error("rig editor: importing a game blueprint", ex); } });
                Say($"Importing '{n}': it is in the Blueprints list once it has been read (a few seconds; the notice says).");
            };
            _gridRows.Children.Add(row);
        }
        if (_gameBpBtn != null) { var t = (TextBlock)_gameBpBtn.Child; if (t.Text != "Game blueprints: back to the designs") t.Text = "Game blueprints: back to the designs"; }
    }

    void GridRows()
    {
        if (_gridRows == null || _snap == null) return;
        if (_gridListGame && !_gridListWorld && !_gridListUnique) { GameBpRows(); return; }
        if (_gameBpBtn != null) { var t = (TextBlock)_gameBpBtn.Child; if (t.Text != "Game blueprints: import one") t.Text = "Game blueprints: import one"; }
        var items = _snap.Mechs.Where(m => _gridListUnique ? m.Id > 0 && (m.Kind.Contains("unique animations") || m.Kind.Contains("no blueprint")) : _gridListWorld ? m.Id > 0 : m.Id < 0).ToList();
        _gridScroll = Math.Clamp(_gridScroll, 0, Math.Max(0, items.Count - GridRowsMax));
        string sig = _selId + "/" + _gridScroll + "/" + string.Join("|", items.Select(m => m.Id + ":" + m.Name + ":" + m.Kind));
        if (sig == _gridSig) return;
        _gridSig = sig;
        _gridRows.Children.Clear();
        if (items.Count == 0)
            _gridRows.Children.Add(Txt(_gridListUnique ? "None yet: every one in the world plays its blueprint's animations. Pick one and turn BP off to give it its own." : _gridListWorld ? "None yet. Open the editor from a grid's own terminal, or use \"Add the grid I look at\"." : "None yet: a mech or robot built in the world is kept as a design.", 12, _dim, wrap: true));
        foreach (var each in items.Skip(_gridScroll).Take(GridRowsMax))
        {
            var m = each;
            var name = new TextBlock { Text = m.Name, FontSize = 13, Foreground = _fg, Width = 270, TextTrimming = TextTrimming.CharacterEllipsis };
            var info = new TextBlock { Text = m.Kind, FontSize = 11, Foreground = _dim, Width = 270, TextTrimming = TextTrimming.CharacterEllipsis };
            var cell = new StackPanel(); cell.Children.Add(name); cell.Children.Add(info);
            var row = new Border { Background = m.Id == _selId ? _btnOn : _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 3), Margin = new Thickness(0, 2), Child = cell };
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                try { Select(m.Id); CloseGridList(); } catch (Exception ex) { ModLog.Error("rig editor: picking from a list", ex); }
            };
            _gridRows.Children.Add(row);
        }
        if (items.Count > GridRowsMax) _gridRows.Children.Add(Txt($"{_gridScroll + 1} to {Math.Min(items.Count, _gridScroll + GridRowsMax)} of {items.Count}", 11, _dim));
    }

    void Cycle(int step)
    {
        var mechs = _snap?.Mechs;
        if (mechs == null || mechs.Length == 0) return;
        int at = Array.FindIndex(mechs, m => m.Id == _selId);
        Select(mechs[((at < 0 ? 0 : at + step) % mechs.Length + mechs.Length) % mechs.Length].Id);
    }

    // ---- Constraints (off: a free clip) ----
    bool _freeMode;   // what a new clip is (the Constraints button with no clip picked)
    RigMechView _unlimFrom, _unlim; GridNpc.RigPartView[] _unlimSrc, _unlimParts;
    static readonly System.Reflection.MethodInfo CloneOf = typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    bool FreeNow => _mech != null && !_mech.Machine && (Clip?.Free ?? _freeMode);

    /// <summary>The mech as the simulation shows it, its hinges' ranges all the way round (Constraints off).</summary>
    RigMechView Unlimited(RigMechView m)
    {
        if (ReferenceEquals(m, _unlimFrom) && _unlim != null) return _unlim;
        if (!ReferenceEquals(m.Parts, _unlimSrc))
        {
            _unlimSrc = m.Parts;
            _unlimParts = m.Parts.Select(p =>
            {
                if (!p.Posable || p.Kind != 0) return p;
                var c = (GridNpc.RigPartView)CloneOf.Invoke(p, null);
                c.Min = -MathF.PI; c.Max = MathF.PI;
                return c;
            }).ToArray();
        }
        var v = (RigMechView)CloneOf.Invoke(m, null);
        v.Parts = _unlimParts;
        _unlimFrom = m; _unlim = v;
        return v;
    }

    void ToggleFree()
    {
        if (_mech == null) return;
        if (_mech.Machine) { Say("A regular grid's joints are moved by their own blocks: they keep their limits."); return; }
        bool to = !FreeNow;
        _freeMode = to;
        var c = Clip;
        if (c != null) { c.Free = to; Changed(); }
        _lastSent = null; _lastSentAt = 0;
        Say(to ? "Constraints off: no joint limits here, and \"Custom: from dynamic\" takes the whole dynamic animation (every part, as its puppet moves it) to edit."
               : "Constraints on: each joint turns only as far as its hinge or rotor lets it, about its own axis.");
    }

    /// <summary>A free clip's turn of a part off its joint's own axis, at the time shown (zero: none).</summary>
    Vector3 ResOf(int i)
    {
        var clip = Clip;
        if (clip == null || !clip.Free || _mech == null || i < 0 || i >= _mech.Parts.Length) return Vector3.Zero;
        string ok = _mech.Parts[i].Key;
        if (_over.Count > 0 && _over.TryGetValue(ok + GridNpc.RigRes[0], out float hx))   // (held while it plays: as the player has it)
            return new Vector3(hx, _over.TryGetValue(ok + GridNpc.RigRes[1], out float hy) ? hy : 0f, _over.TryGetValue(ok + GridNpc.RigRes[2], out float hz) ? hz : 0f);
        var res = GridNpc.RigResAt(clip, _mech.Parts[i].Key, _subLoop ? _subLoopBaseT : _time);
        if (_subLoop || _mainOnly)
        {
            // (Subs only: the sub-keys' turns off the axes, played over the held clip; main only: taken out)
            float D(List<float> d) => d == null || d.Count != clip.T.Count ? 0f : _subLoop ? GridNpc.RigSample(clip, d, _time) - GridNpc.RigSample(clip, d, _subLoopBaseT) : -GridNpc.RigSample(clip, d, _time);
            res += new Vector3(D(SubDeltaChannel(ok + GridNpc.RigRes[0])), D(SubDeltaChannel(ok + GridNpc.RigRes[1])), D(SubDeltaChannel(ok + GridNpc.RigRes[2])));
        }
        if (_subPlay != null) { string rk = _mech.Parts[i].Key; res += new Vector3(SubAdj(rk + GridNpc.RigRes[0]), SubAdj(rk + GridNpc.RigRes[1]), SubAdj(rk + GridNpc.RigRes[2])); }
        return res;
    }

    // ---- the pose shown, and held on the mech while editing ----
    float AngleOf(int i)
    {
        var clip = Clip;
        if (clip != null && _mech != null && clip.Ch.TryGetValue(_mech.Parts[i].Key, out var ch))
        {
            // (a joint that goes right round: the short way round between its keys, as the real one plays it)
            var part = _mech.Parts[i];
            if (_over.Count > 0 && _over.TryGetValue(part.Key, out float held)) return held;   // (held while it plays: as the player has it)
            if (_spinHeld.Count > 0 && _playing && _spinHeld.TryGetValue(part.Key, out float turning)) return turning;   // (turning by its block's velocity while it plays: RigViewRec.cs)
            bool round = part.Kind == 0 && GridNpc.RigRound(part.Min, part.Max);
            float a = SampleCh(clip, part.Key, ch, round) + SubAdj(part.Key);
            return round ? WrapPi(a) : Math.Clamp(a, part.Min, part.Max);
        }
        return _mech != null && _mech.Machine && _mech.Now != null && i < _mech.Now.Length ? _mech.Now[i] : 0f;
    }

    /// <summary>A channel's value where it has no key yet: a regular grid's joint as it is now; a mech's as built.</summary>
    float DefaultOf(string key)
    {
        if (_mech == null || !_mech.Machine || _mech.Now == null) return 0f;
        for (int i = 0; i < _mech.Parts.Length && i < _mech.Now.Length; i++) if (_mech.Parts[i].Key == key) return _mech.Now[i];
        return 0f;
    }

    float[] RootNow()
    {
        var clip = Clip; var r = new float[4];
        if (clip != null) for (int k = 0; k < 4; k++) if (clip.Ch.TryGetValue(GridNpc.RigRoot[k], out var ch)) r[k] = SampleCh(clip, GridNpc.RigRoot[k], ch) + SubAdj(GridNpc.RigRoot[k]);
        if (_over.Count > 0) for (int k = 0; k < 4; k++) if (_over.TryGetValue(GridNpc.RigRoot[k], out float hv)) r[k] = hv;   // (the body held while it plays)
        return r;
    }

    void Pose(long now)
    {
        if (_mech == null) { _pose = null; return; }
        if (Editing || !_mech.Live || _mech.Pose == null || _mech.Pose.Length != _mech.Parts.Length)
            _pose = GridNpc.RigFk(_mech, AngleOf, RootNow(), out _delta, ResOf);
        else
        {
            _pose = _mech.Pose;
            _delta = new VMatrix[_pose.Length];
            for (int i = 0; i < _pose.Length; i++) _delta[i] = VMatrix.Invert(_mech.RestM[i]) * _pose[i];
        }
        if (!_mech.Live) return;
        if (Editing && _hold && !_gkOn && !_mech.Flying && (!_mech.Machine || _touched))   // (GK: the real one isn't moved by what is done to the picture)
        {
            var pose = new Dictionary<string, float>();
            if (_mech.Machine)
            {
                // (a regular grid: only the joints its clip animates are sent anywhere; the rest stay as they are)
                var cl = Clip;
                for (int i = 0; i < _mech.Parts.Length; i++) if (_mech.Parts[i].Posable && cl.Ch.ContainsKey(_mech.Parts[i].Key)) pose[_mech.Parts[i].Key] = AngleOf(i);
            }
            else
            {
                for (int i = 0; i < _mech.Parts.Length; i++) if (_mech.Parts[i].Posable) pose[_mech.Parts[i].Key] = AngleOf(i);
                var fc = Clip;
                if (fc != null && fc.Free)
                {
                    // (a free clip: no limits on the mech either, and its parts' turns off their joints' axes)
                    pose[GridNpc.RigFreeKey] = 1f;
                    for (int i = 0; i < _mech.Parts.Length; i++)
                    {
                        if (!_mech.Parts[i].Posable) continue;
                        var r = ResOf(i);
                        if (r.LengthSquared() < 1e-10f) continue;
                        string key = _mech.Parts[i].Key;
                        pose[key + GridNpc.RigRes[0]] = r.X; pose[key + GridNpc.RigRes[1]] = r.Y; pose[key + GridNpc.RigRes[2]] = r.Z;
                    }
                }
                var root = RootNow();
                for (int k = 0; k < 4; k++) pose[GridNpc.RigRoot[k]] = root[k];
            }
            bool same = _lastSent != null && _lastSent.Count == pose.Count && pose.All(p => _lastSent.TryGetValue(p.Key, out float v) && MathF.Abs(v - p.Value) < 1e-4f);
            if ((!same && now - _lastSentAt > 45) || now - _lastSentAt > 700)
            {
                _lastSent = pose; _lastSentAt = now; int id = _selId;
                Send(() => GridNpc.RigSetEdit(id, pose));
            }
        }
        else if (_lastSent != null && !_demo)
        {
            _lastSent = null; int id = _selId;
            Send(() => GridNpc.RigSetEdit(id, null));
        }
        else if (_demo && !_mech.Machine && now - _lastSentAt > 700)
        {
            _lastSentAt = now; int id = _selId; string st = _state;
            Send(() => GridNpc.RigSetDemo(id, st));
        }
    }

    // ---- lists (rebuilt only when what they show changes) ---- (in GK, with its BLOCKS under the list: two rows fewer, so
    // they sit inside the panel.)
    int PartRows => _worldHosted ? _worldRows : _gkBlockBox != null && _gkBlockBox.IsVisible ? 19 : 22;   // (BLOCKS shown: its last words ran under the time bar at 20)   // (over the game's view: as many as stay clear of the game's own HUD below)

    void Lists()
    {
        var clip = Clip;
        string sig = $"{(_gkOn ? "gk" + (_gkBodyHeld ? "1" : "0") + (_gkHeld == null ? "" : string.Concat(_gkHeld.Select(h => h ? '1' : '0'))) : "")}|{_selId}|{_mech?.Parts.Length}|{_mech?.Shape}|{_selPart}|{_state}|{_partScroll}|{clip?.Ch.Count}|{string.Join(",", GridNpc.RigStates.Select(s => _rig.States.TryGetValue(s, out var n) ? n : ""))}|{string.Join(",", _mech?.Clash ?? Array.Empty<string>())}|{IsMachine}|{string.Join(",", _rig.Clips.Keys)}";
        if (_rig.Groups != null && _rig.Groups.Count > 0) sig += "|g" + string.Join(",", _rig.Groups.Select(g => g.Key + g.Value));
        if (_rig.Hands != null && _rig.Hands.Count > 0) sig += "|h" + string.Join(",", _rig.Hands);
        if (_rig.Rules != null && _rig.Rules.Count > 0) sig += "|r" + string.Join(",", _rig.Rules.Select(r => r.Key + (r.Value?.Count ?? 0)));
        sig += $"|{PartRows}|{_ruleClip}|{_rig.Com}|{string.Join(",", _picked)}|{_rig.Fdk}|{(_rig.Ddk == null ? "" : string.Join(",", _rig.Ddk))}";
        sig += $"|{_rig.SwingRandom}|{_swingOpen}";   // (Swing1's rows: RigViewSwing.cs)
        if (sig == _listsSig) return;
        _listsSig = sig;
        _partsPanel.Children.Clear(); _partRows.Clear();
        if (_mech != null)
        {
            var rows = PartRowsNow();
            _partScroll = Math.Clamp(_partScroll, 0, Math.Max(0, rows.Count - PartRows));
            foreach (var (part, label, key) in rows.Skip(_partScroll).Take(PartRows))
            {
                bool posable = part < 0 || _mech.Parts[part].Posable;
                bool custom = clip != null && clip.Ch.ContainsKey(key);
                bool clash = part >= 0 && _mech.Clash.Contains(key);
                // (GK: a joint's tag is its hold: held, or free to fall and be dragged)
                bool gkTag = _gkOn && part > 0 && _mech.Parts[part].Posable;   // (a piston's part too)
                bool gkHeld = gkTag && (_gkHeld == null || part >= _gkHeld.Length || _gkHeld[part]);
                // (a hand, its arm's leading point: the player's own, or the arm's with none made: RigViewLimb.cs)
                bool handMade = false, handNow = part > 0 && posable && !_mech.Machine && !_gkOn && IsHandNow(part, out handMade);
                bool isCom = part > 0 && !_mech.Machine && part == ComIndex(), isPicked = part > 0 && _picked.Contains(key);
                var name = new TextBlock { Text = label, FontSize = 12, Foreground = clash ? _warn : posable ? _fg : _dim, VerticalAlignment = VerticalAlignment.Center, Width = 178 - (handNow ? 20 : 0) - (isCom ? 20 : 0), TextTrimming = TextTrimming.CharacterEllipsis };
                var ctag = new Border
                {
                    Background = _mark, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1), Margin = new Thickness(2, 1, 0, 1), IsVisible = isCom,
                    Child = new TextBlock { Text = "C", FontSize = 11, Foreground = _canvasBg },
                };
                var htag = new Border
                {
                    Background = handMade ? _mark : _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1), Margin = new Thickness(2, 1, 0, 1), IsVisible = handNow,
                    Child = new TextBlock { Text = "H", FontSize = 11, Foreground = handMade ? _canvasBg : _fg },
                };
                // its group: click the next, right click none
                int grp = part > 0 ? GroupOf(key) : 0;
                var gtag = new Border
                {
                    Background = grp > 0 ? _btnOn : _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1), Margin = new Thickness(2, 1, 0, 1), IsVisible = part > 0 && posable && !_gkOn,
                    Child = new TextBlock { Text = grp > 0 ? GroupTag(grp) : "g-", FontSize = 11, Foreground = _fg },
                };
                string gk = key;
                gtag.PointerPressed += (_, e) => { e.Handled = true; try { if (e.GetCurrentPoint(gtag).Properties.IsRightButtonPressed) GroupStep(gk, true); else GroupPickMenu(gk, gtag, e.GetPosition(gtag)); } catch (Exception ex) { ModLog.Error("rig editor: a part's group", ex); } };
                var tag = new Border
                {
                    Background = gkTag ? (gkHeld ? _dyn : _mark) : custom ? _custom : _dyn, CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1), Margin = new Thickness(4, 1, 0, 1), IsVisible = posable,
                    Child = new TextBlock { Text = gkTag ? (gkHeld ? "held" : "free") : _mech.Machine ? (custom ? "animated" : "left alone") : custom ? "custom" : "dynamic", FontSize = 11, Foreground = _canvasBg },
                };
                int p = part; string k2 = key;
                tag.PointerPressed += (_, e) => { e.Handled = true; try { if (_gkOn && p > 0) { _selPart = p; GkHold(0); } else ToggleDriven(k2); } catch (Exception ex) { ModLog.Error("rig editor: a part's tag", ex); } };
                var row = new Border { Background = part == _selPart ? _rowSel : isPicked ? _rowPicked : _row, Padding = new Thickness(3, 1), Child = Row(name, ctag, htag, gtag, tag) };
                row.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    // (Ctrl + left click: picked, or unpicked, with the others picked so)
                    if (p > 0 && GridNpc.RigKeyDown(0x11) && !e.GetCurrentPoint(row).Properties.IsRightButtonPressed) { try { PickToggle(p); } catch (Exception ex) { ModLog.Error("rig editor: picking a part", ex); } return; }
                    _selPart = p; _listsSig = "";
                    try { if (p > 0 && e.GetCurrentPoint(row).Properties.IsRightButtonPressed) LimbRowMenu(p, row, e.GetPosition(row)); }   // (its Limb Menu, and its joint's Block Options)
                    catch (Exception ex) { ModLog.Error("rig editor: a part's menu", ex); }
                };
                _partsPanel.Children.Add(row);
                _partRows.Add((row, part, key));
            }
        }
        _statesPanel.Children.Clear(); _stateRows.Clear();
        var stateRows = StateWindow(out int statesBefore, out int statesAfter);   // (the window the wheel has scrolled to: RigViewStates.cs)
        if (statesBefore > 0) _statesPanel.Children.Add(Txt($"{statesBefore} more above (mouse wheel)", 11, _dim));
        foreach (var s in stateRows)
        {
            if (IsMachine) { MachineStateRow(s); continue; }   // (a regular grid's: how it moves, its custom states: RigViewMStates.cs)
            bool custom = IsMachine || (_rig.States.TryGetValue(s, out var n) && n != null && _rig.Clips.ContainsKey(n));
            var mine = IsMachine ? null : CustomOf(s);   // (one of the player's custom states: the Custom States tab)
            var name = new TextBlock { Text = GridNpc.RigStateTitle(s), FontSize = 13, Foreground = _fg, Width = 150, VerticalAlignment = VerticalAlignment.Center };
            // (its further clips, played under conditions: its State Menu, a right click)
            int more = IsMachine ? 0 : RulesOf(s)?.Count ?? 0;
            // (turned round: its head, its pilot's aim, from the state's menu)
            bool fh = !IsMachine && FlipsOn(_rig.FlipHead, s), fa = !IsMachine && FlipsOn(_rig.FlipAim, s), fb = !IsMachine && FlipsOn(_rig.FlipBody, s);
            string flips = (fb ? "  · grid flipped" : "") + (fh && fa ? "  · head + aim flipped" : fh ? "  · head flipped" : fa ? "  · aim flipped" : "");
            string own = mine == null ? (custom ? "your clip" : "dynamic")
                       : "custom state  · " + (custom ? "your clip" : !string.IsNullOrEmpty(mine.Clip) ? $"plays '{mine.Clip}'" : "no clip yet") + (mine.On ? "" : "  · off");
            var what = new TextBlock { Text = own + (more > 0 ? $"  + {more}" : "") + flips, FontSize = 12, Foreground = custom || more > 0 || flips.Length > 0 || mine != null ? _custom : _dim, VerticalAlignment = VerticalAlignment.Center };
            var row = new Border { Background = s == _state ? _rowSel : _row, Padding = new Thickness(4, 2), Child = Row(name, what) };
            string st = s;
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                try { PickState(st); if (e.GetCurrentPoint(row).Properties.IsRightButtonPressed) StateRowMenu(st, row, e.GetPosition(row)); }
                catch (Exception ex) { ModLog.Error("rig editor: picking a state", ex); }
            };
            _statesPanel.Children.Add(row);
            _stateRows.Add((row, st));
            // (under "fly": its seven own states, shown or folded away)
            if (!IsMachine && s == "fly")
            {
                var fold = Btn(_flyOpen ? "flight states: hide" : "flight states: hover, forward, back, left, right, up, down", () => { _flyOpen = !_flyOpen; _listsSig = ""; });
                fold.Padding = new Thickness(6, 1); ((TextBlock)fold.Child).FontSize = 11; fold.HorizontalAlignment = HorizontalAlignment.Left;
                _statesPanel.Children.Add(fold);
            }
            if (!IsMachine && s == "swing1") SwingRows();   // (under Swing1: its three, and in turn / at random: RigViewSwing.cs)
        }
        if (statesAfter > 0) _statesPanel.Children.Add(Txt($"{statesAfter} more below (mouse wheel)", 11, _dim));
        MachineClipRows();   // (a regular grid's CLIPS list; empty for a mech)
    }

    bool _flyOpen;
    /// <summary>Is a state's row shown? Flight's own states (hover, fly forward, ...) only when unfolded, picked, or given
    /// something of the player's; Swing1's own the same (SwingShown: RigViewSwing.cs).</summary>
    bool StateShown(string s) => (!GridNpc.RigIsFlySub(s) || _flyOpen || s == _state
        || (_rig.States.TryGetValue(s, out var n) && n != null && _rig.Clips.ContainsKey(n)) || (RulesOf(s)?.Count ?? 0) > 0) && SwingShown(s);

    /// <summary>The parts list's rows: the whole body's own channels (a mech's or robot's), then its parts (one off the
    /// body or gone has no row).</summary>
    List<(int Part, string Label, string Key)> PartRowsNow()
    {
        var rows = new List<(int Part, string Label, string Key)>();
        if (_mech == null) return rows;
        string[] rootLabels = { "whole body: up and down", "whole body: pitch", "whole body: roll", "whole body: turn" };
        for (int k = 0; k < 4; k++) rows.Add((-2 - k, rootLabels[k], GridNpc.RigRoot[k]));   // (a regular grid's too: its main grid moved as a torso)
        for (int i = 0; i < _mech.Parts.Length; i++)
            if (!_mech.Parts[i].Gone) rows.Add((i, _mech.Parts[i].Label + (_mech.Parts[i].Posable ? "" : "  (no joint)"), _mech.Parts[i].Key));
        return rows;
    }

    /// <summary>The part above or below the picked one is picked; one with no joint is passed over, and the list scrolls
    /// to keep the picked one in sight.</summary>
    void PartStep(int dir)
    {
        var rows = PartRowsNow();
        if (rows.Count == 0) return;
        int at = rows.FindIndex(r => r.Part == _selPart);
        for (int k = 0; k < rows.Count; k++)
        {
            at = at < 0 ? (dir > 0 ? 0 : rows.Count - 1) : ((at + dir) % rows.Count + rows.Count) % rows.Count;
            int part = rows[at].Part;
            if (part < 0 || _mech.Parts[part].Posable) break;
        }
        _selPart = rows[at].Part;
        if (at < _partScroll) _partScroll = at;
        else if (at >= _partScroll + PartRows) _partScroll = at - PartRows + 1;
        _listsSig = "";
    }

    void PickState(string s)
    {
        if (s == _state) return;
        _ruleClip = null;   // (the state's own clip again)
        FineEnd(null); CloseKey();
        _state = s; _time = 0; _playing = false; MarkPlay(); _listsSig = ""; _touched = false;
        if (_demo && IsMachine) EndDemo();
        else if (_demo) { int id = _selId; Send(() => GridNpc.RigSetDemo(id, s)); }
    }

    void StateStep(int dir)
    {
        var all = IsMachine ? _rig.Clips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray() : GridNpc.RigStates.Concat(CustomNames()).ToArray();
        if (all.Length == 0) return;
        int at = Array.IndexOf(all, _state), n = all.Length;
        PickState(all[((at < 0 ? 0 : at + dir) % n + n) % n]);
    }

    void Labels(RigClip clip)
    {
        string kind = _mech == null ? "" : $"{_mech.Kind}  ·  {(_mech.Live ? "now: " + _mech.State.Replace('_', ' ') : "not in the world")}{(_mech.Piloted ? "  ·  piloted" : "")}";
        if (_kindText.Text != kind) _kindText.Text = kind;
        string mt = _snap?.Mechs.FirstOrDefault(x => x.Id == _selId).Name ?? "(none yet: build a mech or robot, name its grid \"NPC: <name>\")";
        if (_mechText.Text != mt) _mechText.Text = mt;
        // the angle bar
        string at;
        if (_mech == null || _selPart == -1) at = "pick a part";
        else if (_selPart <= -2)
        {
            int k = -2 - _selPart; float v = RootNow()[k];
            at = k == 0 ? $"body up: {v:0.00} m" : $"body {(k == 1 ? "pitch" : k == 2 ? "roll" : "turn")}: {v * 180 / MathF.PI:0} deg";
            _angleBar.Min = k == 0 ? -MathF.Max(1f, _mech.Height * 0.5f) : -90; _angleBar.Max = -_angleBar.Min;
            if (!_angleBar.Down) _angleBar.Value = k == 0 ? v : v * 180 / MathF.PI;
        }
        else if (_selPart >= _mech.Parts.Length) at = "pick a part";
        else
        {
            var sp = _mech.Parts[_selPart];
            float v = ShownValue(_selPart), k = sp.Kind == 1 ? 1f : 180 / MathF.PI;   // (in GK the real copy's; in a dynamic state the picture's)
            float lo = float.IsFinite(sp.Min) ? sp.Min : -MathF.PI, hi = float.IsFinite(sp.Max) ? sp.Max : MathF.PI;
            if (!float.IsFinite(v)) v = 0f;
            string unit = sp.Kind == 1 ? "m" : "deg", f = sp.Kind == 1 ? "0.00" : "0";
            at = $"{Short(sp.Label)}: {(v * k).ToString(f)} {unit}";
            if (_mech.Machine) at += $"  ({(lo * k).ToString(f)} to {(hi * k).ToString(f)}{(sp.Warn != null ? ", " + sp.Warn : "")})";
            else if (hi - lo < 0.01f) at += "  (its block's limits hold it here: Block Options, right click it)";
            _angleBar.Min = lo * k; _angleBar.Max = hi * k; if (!_angleBar.Down) _angleBar.Value = v * k;   // (not under the mouse while it is dragged)
        }
        if (_angleText.Text != at) _angleText.Text = at;
        _angleBar.InvalidateVisual();
        // the clip
        string tt = ClipLine(clip);
        if (_timeText.Text != tt) _timeText.Text = tt;
        _timeline.Length = clip?.Length ?? 1; _timeline.Time = _time; _timeline.Keys = clip?.T; _timeline.Loose = clip?.Loose;
        TlSections(_timeline, clip);
        BigTlTick(ShownNow, clip);
        SplitFeed(clip);
        { float loopA = 0f, loopB = 0f; if (clip != null && GridNpc.RigLoopSpan(clip, out float spanA, out float spanB)) { loopA = spanA; loopB = spanB; } _timeline.LoopFrom = loopA; _timeline.LoopTo = loopB; }
        _timeline.InvalidateVisual();
        int modeNow = _gkOn ? 2 : _ik ? 1 : 0;
        var modeBtns = new[] { _fkBtn, _ikBtn, _gkBtn };
        for (int i = 0; i < 3; i++) { var bg = i == modeNow ? _btnOn : _btn; if (!ReferenceEquals(modeBtns[i].Background, bg)) modeBtns[i].Background = bg; }
        string ft = FreeNow ? "Constraints: off" : "Constraints: on";
        if (((TextBlock)_freeBtn.Child).Text != ft) { ((TextBlock)_freeBtn.Child).Text = ft; _freeBtn.Background = FreeNow ? _warn : _btn; }
        LimbLabels();
        var gl = _gridList != null && !_gridListWorld ? _btnOn : _btn; if (!ReferenceEquals(_bpBtn.Background, gl)) _bpBtn.Background = gl;
        gl = _gridList != null && _gridListWorld && !_gridListUnique ? _btnOn : _btn; if (!ReferenceEquals(_worldGridsBtn.Background, gl)) _worldGridsBtn.Background = gl;
        GkLabels();
        string ub = _undo.Count > 0 ? $"Undo ({_undo.Count})" : "Undo", rb = _redo.Count > 0 ? $"Redo ({_redo.Count})" : "Redo";
        if (((TextBlock)_undoBtn.Child).Text != ub) ((TextBlock)_undoBtn.Child).Text = ub;
        if (((TextBlock)_redoBtn.Child).Text != rb) ((TextBlock)_redoBtn.Child).Text = rb;
        {
            string lk = _liveKey ? "Key while playing: on" : "Key while playing: off", sm = _smoothKeys ? "Smoothing: on" : "Smoothing: off";
            if (((TextBlock)_keyPlayBtn.Child).Text != lk) ((TextBlock)_keyPlayBtn.Child).Text = lk;
            if (((TextBlock)_smoothBtn.Child).Text != sm) ((TextBlock)_smoothBtn.Child).Text = sm;
            var lkb = _liveKey ? _btnOn : _btn; if (!ReferenceEquals(_keyPlayBtn.Background, lkb)) _keyPlayBtn.Background = lkb;
            var smb = _smoothKeys ? _btnOn : _btn; if (!ReferenceEquals(_smoothBtn.Background, smb)) _smoothBtn.Background = smb;
            string sk = _subKeyMode ? "Sub-Key: on" : "Sub-Key: off", sl = _subLoop ? "Subs only: on" : _mainOnly ? "Main only: on" : "Subs only: off";
            if (((TextBlock)_subKeyBtn.Child).Text != sk) ((TextBlock)_subKeyBtn.Child).Text = sk;
            if (((TextBlock)_subLoopBtn.Child).Text != sl) ((TextBlock)_subLoopBtn.Child).Text = sl;
            var skb = _subKeyMode ? _btnOn : _btn; if (!ReferenceEquals(_subKeyBtn.Background, skb)) _subKeyBtn.Background = skb;
            var slb = _subLoop || _mainOnly ? _btnOn : _btn; if (!ReferenceEquals(_subLoopBtn.Background, slb)) _subLoopBtn.Background = slb;
            if (_smoothBar.IsVisible != _smoothKeys) { _smoothBar.IsVisible = _smoothKeys; _smoothText.IsVisible = _smoothKeys; _smoothLabel.IsVisible = _smoothKeys; _smoothNowBtn.IsVisible = _smoothKeys; }
        }
        string lb = $"Saved clips ({RigClipLibrary.All().Count})";
        if (((TextBlock)_libBtn.Child).Text != lb) ((TextBlock)_libBtn.Child).Text = lb;
        var lbg = _libPanel != null ? _btnOn : _btn;
        if (!ReferenceEquals(_libBtn.Background, lbg)) _libBtn.Background = lbg;
        string lt = clip == null ? "-" : $"{clip.Length:0.0} s";
        if (_lenText.Text != lt) _lenText.Text = lt;
        string lp = clip == null || clip.Loop ? "Loop: on" : "Loop: off";
        if (((TextBlock)_loopBtn.Child).Text != lp) ((TextBlock)_loopBtn.Child).Text = lp;
        // (lit while on, as the other toggles are; Play / Stop lit while it plays, however it was started)
        var lpg = clip != null && clip.Loop ? _btnOn : _btn;
        if (!ReferenceEquals(_loopBtn.Background, lpg)) _loopBtn.Background = lpg;
        var pbg = _playing ? _btnOn : _btn;
        if (!ReferenceEquals(_playBtn.Background, pbg)) _playBtn.Background = pbg;
        var wb = _world ? _btnOn : _btn;
        if (!ReferenceEquals(_worldBtn.Background, wb)) _worldBtn.Background = wb;
        string wt = _world && _worldHosted ? "Back to the editor" : "Pose it in the world";
        if (((TextBlock)_worldBtn.Child).Text != wt) ((TextBlock)_worldBtn.Child).Text = wt;
        // what it is, and the buttons a regular grid's clips have in a mech's states' place
        bool mc = IsMachine;
        int kindAt = _mech == null ? -1 : mc ? 2 : _mech.Kind.StartsWith("robot", StringComparison.Ordinal) ? 1 : 0;
        for (int i = 0; i < 3; i++) { var kb = i == kindAt ? _btnOn : _btn; if (!ReferenceEquals(_kindBtns[i].Background, kb)) _kindBtns[i].Background = kb; }
        static void Name(Border b, string text) { var t = (TextBlock)b.Child; if (t.Text != text) t.Text = text; }
        Name(_customABtn, mc ? "New clip" : "Custom: from dynamic");
        Name(_customBBtn, mc ? "Rename clip" : "Custom: blank");
        Name(_backBtn, mc ? "Delete clip" : "Back to dynamic");
        Name(_demoBtn, _demo && !_demoLoop ? "Stop playing" : mc ? "Play on the grid" : "Play on mech");
        Name(_loopPlayBtn, _demo && _demoLoop ? "Stop looping" : "Loop on the grid");
        if (_loopPlayBtn.IsVisible != mc) _loopPlayBtn.IsVisible = mc;
        // (a regular grid's states up here as a mech's are, its clips below in their own CLIPS section: RigViewMStates.cs)
        if (_statesHead.Text != "STATES") _statesHead.Text = "STATES";
        string shint = mc ? "how it moves (read from its motion) and its custom states; each plays a clip. Click one to work on its clip; right click one: give it the clip open now, or none; Add State"
                          : "each is dynamic (the mod's own animation) or a clip of your own";
        if (_statesHint.Text != shint) _statesHint.Text = shint;
        MachineLabels(mc);
        // what is going on
        string st = _note != null && Environment.TickCount64 < _noteUntil ? _note
            : _mech == null ? "Nothing picked. Your mechs and robots are listed; add a regular grid with the buttons on the left."
            : mc && Clip == null ? "A regular grid: its joints are animated by hand. Make a clip (New clip), then pose its joints and add keys."
            : mc && _demo ? $"Playing '{_state}' on the grid: each joint moves by its own motor, at its own speed."
            : mc && !_touched ? "This clip isn't sent to the grid yet: move in time, pose a joint or play it, and the grid follows."
            : mc ? "Editing: its joints go where you put them by their own motors (the picture is where they are sent; the grid follows at its own speed)."
            : _mech.Clash.Length > 0 && (Editing || _demo) ? $"This pose runs into itself: {string.Join(", ", _mech.Clash.Select(Leaf).Take(6))}"
            : !_mech.Live ? "A saved design: edit its clips here; they play on the next one built or spawned."
            : _mech.Flying ? "It is flying: land it to pose it."
            : _demo ? $"Playing '{_state.Replace('_', ' ')}' on the mech, in place."
            : Editing ? "Editing: the mech holds this pose. Drag a part's handle, or use the angle bar."
            : "Watching it live. Pick a state and make it custom to edit, or play a state on the mech.";
        if (_status.Text != st) { _status.Text = st; _status.Foreground = _mech != null && _mech.Clash.Length > 0 && (Editing || _demo) ? _warn : _dim; }
    }

    string ClipLine(RigClip clip) => clip == null ? (IsMachine ? "no clip picked" : $"{_state.Replace('_', ' ')}: dynamic (no clip of your own)")
        : $"{_state.Replace('_', ' ')}{(_ruleClip != null && !IsMachine ? $" ('{_ruleClip}')" : "")}: {clip.T.Count} key(s), at {_time:0.00} s of {clip.Length:0.00} s{(_fineOn ? $"  (fine tuning the key at {_fineT:0.00} s)" : "")}";

    static string Short(string label) { int i = label.IndexOf("  ·", StringComparison.Ordinal); return i > 0 ? label[..i] : label; }
    static string Leaf(string key) { int i = key.LastIndexOf('/'); return i >= 0 ? key[(i + 1)..] : key; }

    // ---- editing the clip ----
    void MakeCustom(bool fromDynamic)
    {
        if (_mech == null) return;
        if (fromDynamic && _mech.Live)
        {
            // (a custom state: the dynamic animation of the state it plays in, kept as the custom state's own clip)
            var mine = CustomOf(_state);
            string st = mine == null ? _state : Array.IndexOf(GridNpc.RigStates, mine.Base) >= 0 ? mine.Base : "idle";
            _captureFor = st; _captureTo = _state; _captureInto = _ruleClip; _captureTicket = _snap?.CaptureTicket ?? -1;   // (into the further clip shown, if one is)
            int id = _selId;
            bool full = FreeNow;   // (Constraints off: the whole dynamic animation, every part, as its puppet moves it)
            Send(() => GridNpc.RigCapture(id, st, full ? 24 : 8, full));
            return;
        }
        var c = new RigClip { Length = _state is "idle" or "parked" or "fly" or "aim" || GridNpc.RigIsFlySub(_state) ? 2f : 1.2f };
        c.T.Add(0f);
        foreach (var p in _mech.Parts) if (p.Posable && !p.Rides) c.Ch[p.Key] = new List<float> { 0f };
        if (_ruleClip != null && _rig.Clips.ContainsKey(_ruleClip)) _rig.Clips[_ruleClip] = c;   // (the further clip shown is made blank)
        else { _rig.Clips[_state] = c; _rig.States[_state] = _state; }
        _time = 0;
        Changed();
    }

    void BackToDynamic()
    {
        if (IsMachine)
        {
            // (a regular grid: the clip picked is deleted; the states that played it play none)
            if (_state != null) { _rig.Clips.Remove(_state); MachineClipMoved(_state, null); }
            _state = _rig.Clips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "";
            _time = 0; _playing = false; MarkPlay();
            Changed();
            return;
        }
        if (_ruleClip != null) { Say("This is one of the state's further clips: take it off the state in its State Menu (right click the state)."); return; }
        if (_rig.States.TryGetValue(_state, out var n) && n != null)
        {
            _rig.States.Remove(_state);
            if (!ClipUsed(n)) _rig.Clips.Remove(n);   // (another state may play the same clip: its State Menu)
        }
        _rig.States.Remove(_state);
        _playing = false; MarkPlay();
        Changed();
    }

    // a regular grid's clips are named from a list (no typing in the editor): a timer block named "Rig: play <name>" plays one
    static readonly string[] ClipNames = { "open", "close", "extend", "retract", "up", "down", "left", "right", "on", "off", "work", "rest", "cycle", "grab", "release", "a", "b", "c", "d" };

    string FreeClipName(string after = null)
    {
        int from = after == null ? -1 : Array.IndexOf(ClipNames, after.Split(' ')[0]);
        for (int round = 1; round < 20; round++)
            for (int k = 1; k <= ClipNames.Length; k++)
            {
                string name = ClipNames[((from + k) % ClipNames.Length + ClipNames.Length) % ClipNames.Length] + (round > 1 ? " " + round : "");
                if (!_rig.Clips.ContainsKey(name)) return name;
            }
        return "clip " + (_rig.Clips.Count + 1);
    }

    /// <summary>A regular grid's new clip: one key, every joint where it is now.</summary>
    void NewClip()
    {
        if (_mech == null || !_mech.Machine) return;
        var c = new RigClip { Length = 2f, Loop = false };
        c.T.Add(0f);
        for (int i = 0; i < _mech.Parts.Length; i++) if (_mech.Parts[i].Posable) c.Ch[_mech.Parts[i].Key] = new List<float> { AngleOf(i) };
        string name = FreeClipName();
        _rig.Clips[name] = c; _state = name; _time = 0; _playing = false; MarkPlay();
        Changed();
    }

    void RenameClip()
    {
        var c = Clip;
        if (c == null || !IsMachine) return;
        string name = FreeClipName(_state), was = _state;
        _rig.Clips.Remove(_state); _rig.Clips[name] = c; _state = name;
        MachineClipMoved(was, name);   // (the states that played it play it under its new name)
        Changed();
    }

    float SnapToKey(float t)
    {
        var c = Clip;
        if (c == null) return 0f;
        foreach (float k in c.T) if (MathF.Abs(k - t) < c.Length * 0.02f) return k;
        return Math.Clamp(t, 0f, c.Length);
    }

    /// <summary>The key at the time picked (made there if there is none, holding the pose the clip has there).</summary>
    int KeyHere(RigClip c)
    {
        // (a key being fine tuned: every change goes into it, and its stretch of time stops on it a moment)
        if (_fineOn) { int fk = KeyAtTime(c, _fineT); if (fk >= 0) { _time = c.T[fk]; _fineHoldUntil = Environment.TickCount64 + 900; return fk; } }
        // (a part held while the clip plays: what is dragged goes into the key the play head is nearest, no new ones)
        if (_playing && c.T.Count > 0 && (_world ? _grab : _drag) >= 0) return NearKey(c, _time);
        for (int k = 0; k < c.T.Count; k++) if (MathF.Abs(c.T[k] - _time) < 1e-3f) return k;
        var vals = c.Ch.ToDictionary(ch => ch.Key, ch => GridNpc.RigSample(c, ch.Value, _time));
        int at = c.T.Count(t => t < _time);
        c.T.Insert(at, _time); LooseInserted(c, at);
        foreach (var ch in c.Ch) ch.Value.Insert(Math.Min(at, ch.Value.Count), vals[ch.Key]);
        return at;
    }

    void AddKey() { var c = Clip; if (c == null) return; _subDragBase.Clear(); KeyHere(c); Changed(); }

    void RemoveKey()
    {
        var c = Clip; if (c == null || c.T.Count <= 1) return;
        int k = c.T.FindIndex(t => MathF.Abs(t - _time) < 1e-3f);
        if (k < 0 && _playing && c.T.Count > 1) k = NearKey(c, _time);   // (while it plays: the key the play head is nearest)
        if (k < 0) { Say("No key at this time: go to one first (< key, key >), or right click it."); return; }
        RemoveKeyAt(k);
    }

    void StepKey(int dir)
    {
        var c = Clip; if (c == null || c.T.Count == 0) return;
        _playing = false; MarkPlay();
        float best = dir > 0 ? c.T.Where(t => t > _time + 1e-3f).DefaultIfEmpty(c.T[0]).Min() : c.T.Where(t => t < _time - 1e-3f).DefaultIfEmpty(c.T[^1]).Max();
        _time = best; _touched = true;
    }

    void Nudge(float by)
    {
        var c = Clip; if (c == null) return;
        _playing = false; MarkPlay(); _touched = true;
        _time = Math.Clamp(_time + by, 0f, c.Length);
    }

    void Lengthen(float by)
    {
        var c = Clip; if (c == null) return;
        float len = Math.Clamp(MathF.Round((c.Length + by) * 100f) / 100f, 0.2f, 30f), k = len / MathF.Max(0.05f, c.Length);
        c.LoopFrom *= k; c.LoopTo *= k;   // (its loop points keep their places too)
        for (int i = 0; i < c.T.Count; i++) c.T[i] *= k;   // (its keys keep their places in the cycle)
        if (c.Subs != null) foreach (var sk in c.Subs) if (sk != null) sk.T *= k;
        if (_fineOn) _fineT *= k;
        if (_keyPanel != null) _keyMenuT *= k;
        _time *= k; c.Length = len;
        Changed();
    }

    List<float> Channel(RigClip c, string key)
    {
        if (!c.Ch.TryGetValue(key, out var ch)) c.Ch[key] = ch = Enumerable.Repeat(DefaultOf(key), c.T.Count).ToList();
        while (ch.Count < c.T.Count) ch.Add(ch.Count > 0 ? ch[^1] : 0f);
        return ch;
    }

    void ToggleDriven(string key)
    {
        var c = Clip;
        if (c == null) { Say(IsMachine ? "Make a clip first (New clip)." : "This state is dynamic. Make it custom first (from dynamic, or blank)."); return; }
        if (!c.Ch.Remove(key)) Channel(c, key);
        Changed();
    }

    /// <summary>A part's angle (degrees; the body's rise in m) set at the time picked.</summary>
    internal void SetAngle(int part, float value)
    {
        var c = Clip;
        if (_mech == null || part == -1 || !float.IsFinite(value)) return;
        // GK: the real copy's joint is set so at once, on the simulation (and its key too, where there is a clip).
        bool gk = part > 0 && GkTurnTo(part, value);
        if (c == null)
        {
            if (gk || (part > 0 && TurnPreviewTo(part, value))) return;   // (a dynamic state: the picture shows it turned, nothing is kept)
            Say(IsMachine ? "Make a clip first (New clip)." : "This state is dynamic. Make it custom first (from dynamic, or blank)."); return;
        }
        string key; float v;
        if (part <= -2) { int k = -2 - part; key = GridNpc.RigRoot[k]; v = k == 0 ? value : value * MathF.PI / 180f; }
        else
        {
            if (part >= _mech.Parts.Length || !_mech.Parts[part].Posable) return;
            var sp = _mech.Parts[part];
            key = sp.Key; v = Math.Clamp(sp.Kind == 1 ? value : value * MathF.PI / 180f, sp.Min, sp.Max);   // (a piston's in m; inside its own limits)
        }
        // (while it plays it plays on: the value goes into the key the play head is nearest, held there while the bar is
        // dragged, as a part held on the picture is.)
        int at = _playing && c.T.Count > 0 ? NearKey(c, _time) : KeyHere(c);
        PutHeld(c, at, key, v);
        if (part > 0) RotorNote(part, "the angle bar", v);
        Changed();
    }

    /// <summary>A rotor turned in the editor, the first time each way: what it was set to and its range, so a log shows
    /// what happened.</summary>
    readonly HashSet<string> _rotorNoted = new();
    void RotorNote(int part, string how, float value)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        var p = _mech.Parts[part];
        if (!p.Rotor || !_rotorNoted.Add(how)) return;
        ModLog.Write($"rig editor: a rotor ('{p.Label}') turned by {how} to {value * 180 / MathF.PI:0} deg (its range {p.Min * 180 / MathF.PI:0} to {p.Max * 180 / MathF.PI:0} deg{(GridNpc.RigRound(p.Min, p.Max) ? ", right round" : "")}; {(_mech.Machine ? $"a regular grid's: zero {p.Zero * 180 / MathF.PI:0} deg, sign {p.Sign:0}" : "a mech's")})");
    }

    void ZeroPose()
    {
        var c = Clip; if (c == null) return;
        int at = KeyHere(c);
        // (a mech's: as built; a regular grid's: as it was when it was read)
        foreach (var ch in c.Ch) if (at < ch.Value.Count) ch.Value[at] = IsMachine ? (_mech.Parts.FirstOrDefault(p => p.Key == ch.Key)?.Zero ?? 0f) : 0f;
        Changed();
    }

    void CopyPose()
    {
        var c = Clip; if (c == null) return;
        _copied = c.Ch.ToDictionary(ch => ch.Key, ch => GridNpc.RigSample(c, ch.Value, _time));
        Say($"Pose copied ({_copied.Count} part(s)).");
    }

    void PastePose()
    {
        var c = Clip; if (c == null || _copied == null) return;
        int at = KeyHere(c);
        foreach (var (key, v) in _copied) Channel(c, key)[at] = v;
        Changed();
    }

    /// <summary>The left side's pose put on the right side's matching parts: at this key, or (a walk) over the whole clip
    /// half a cycle later, so the right leg steps as the left one did half a stride before.</summary>
    void Mirror(bool halfCycle)
    {
        var c = Clip; if (c == null || _mech == null) return;
        var byKey = new Dictionary<string, int>();
        for (int i = 0; i < _mech.Parts.Length; i++) byKey[_mech.Parts[i].Key] = i;
        int at = halfCycle ? -1 : KeyHere(c), done = 0;
        foreach (var (key, i) in byKey.ToList())
        {
            if (!key.Contains("left") || !c.Ch.TryGetValue(key, out var from)) continue;
            if (!byKey.TryGetValue(key.Replace("left", "right"), out int j) || !_mech.Parts[j].Posable) continue;
            // a turn mirrored left to right: the same angle about the axis mirrored as a turn's is (x kept, y and z
            // turned over); the other part's own axis may point the other way
            var a = _mech.Parts[i].Axis; var mirrored = new Vector3(a.X, -a.Y, -a.Z);
            float sign = Vector3.Dot(mirrored, _mech.Parts[j].Axis) >= 0 ? 1f : -1f;
            var src = new List<float>(from);
            var to = Channel(c, _mech.Parts[j].Key);
            if (halfCycle) for (int k = 0; k < c.T.Count; k++) to[k] = sign * GridNpc.RigSample(c, src, c.T[k] + c.Length * 0.5f);
            else to[at] = sign * src[Math.Min(at, src.Count - 1)];
            done++;
        }
        Say(done > 0 ? $"{done} left part(s) mirrored onto the right." : "No left parts with a matching right part in this clip.");
        Changed();
    }

    // ---- the 3D picture ----
    static float FitOf(RigMechView m)
    {
        float r = MathF.Max(1f, m.Height);
        var mid = m.HasCentre ? m.CentreAt : new Vector3(0, m.Height * 0.5f, 0);
        for (int i = 0; i < m.Parts.Length; i++)
        {
            if (m.Parts[i].Gone) continue;
            var c = Vector3.Transform(m.Parts[i].BoxC, m.RestM[i]) - mid;
            r = MathF.Max(r, 2f * MathF.Max(MathF.Abs(c.X), MathF.Max(m.HasCentre ? MathF.Abs(c.Y) : 0f, MathF.Abs(c.Z))) + 2f * m.Parts[i].BoxH.Length());
        }
        return r;
    }

    /// <summary>The view's own axes (design space): to its right, up, and toward the eye.</summary>
    void Basis(out Vector3 right, out Vector3 up, out Vector3 eye)
    {
        float cy = MathF.Cos(_yaw), sy = MathF.Sin(_yaw), cp = MathF.Cos(_pitch), sp = MathF.Sin(_pitch);
        right = new Vector3(cy, 0, -sy);
        var flat = new Vector3(sy, 0, cy);
        up = new Vector3(0, cp, 0) - flat * sp;
        eye = flat * cp + new Vector3(0, sp, 0);
        if (_roll != 0f)
        {
            // (rolled about its line of sight: RigViewFly.cs)
            float cr = MathF.Cos(_roll), sr = MathF.Sin(_roll);
            var r = right * cr + up * sr;
            up = up * cr - right * sr; right = r;
        }
    }

    Vector3 Centre => _mech != null && _mech.HasCentre ? _mech.CentreAt : new Vector3(0, (_mech?.Height ?? 2f) * 0.5f, 0);

    /// <summary>
    /// The picture's view worked out (the canvas its size): a camera of the game's own kind (its field of view up and down,
    /// the window's shape) set back from the subject's middle along the view's own axes, far enough that the subject fits
    /// the canvas, and shifted so the middle lies at the canvas's middle (the canvas isn't the window's). The stage's
    /// camera is put exactly so (RigStage), so what is drawn here lies over what the game draws there.
    /// </summary>
    void View(Size s)
    {
        _vOk = false;
        if (_mech == null || s.Width < 8 || s.Height < 8) return;
        var top = TopLevel.GetTopLevel(this);
        if (top != null) _top = top;
        Point? at = null;
        try { if (top != null) at = _canvas.TranslatePoint(new Point(0, 0), top); } catch { }
        if (top != null && at.HasValue && top.ClientSize.Width > 8 && top.ClientSize.Height > 8) { _vW = top.ClientSize.Width; _vH = top.ClientSize.Height; _vX0 = at.Value.X; _vY0 = at.Value.Y; }
        else { _vW = s.Width; _vH = s.Height; _vX0 = 0; _vY0 = 0; }   // (not in a window yet: the canvas as if it were all of it)
        _vAspect = (float)(_vW / _vH);
        _vTan = MathF.Tan(Math.Clamp(RigStage.Fov, 0.3f, 2.6f) * 0.5f);
        Basis(out _vRight, out _vUp, out _vEye);
        float cx = (float)((_vX0 + s.Width * 0.5) / _vW * 2 - 1), cy = (float)(1 - (_vY0 + s.Height * 0.5) / _vH * 2);   // the canvas's middle, as the camera has the window (-1..1)
        _vCx = cx; _vCy = cy;   // (kept: the view turned where it stands works its place out the same way, RigViewFly.cs)
        float open = MathF.Min((float)(s.Height / _vH), _vAspect * (float)(s.Width / _vW));
        float d = MathF.Max(0.5f, _fit) * 0.5f * 1.18f / (_zoom * _vTan * MathF.Max(0.05f, open));
        // (not out through the stage's backdrop. Capped at 120 m by a 200 m shell, the wheel did nothing for a ship 250 m
        // across until it was zoomed well in; the shell is 2,500 m out now)
        d = MathF.Min(d, RigStage.Shell * 0.6f);
        _vDist = d;
        _vCam = Centre + _pan + _vEye * d - _vRight * (d * cx * _vTan * _vAspect) - _vUp * (d * cy * _vTan);   // (_pan: flown off the middle, RigViewFly.cs)
        // (never out through the stage's backdrop: flown far and zoomed out, the view is held at its edge, the place it turns
        // about moved back with it)
        var off = _vCam - Centre; float edge = RigStage.Shell * 0.85f;
        if (off.LengthSquared() > edge * edge) { var back = Vector3.Normalize(off) * edge - off; _vCam += back; _pan += back; }
        _vOk = true;
    }

    /// <summary>How far in front of the view a point is.</summary>
    float Depth(Vector3 p) => -Vector3.Dot(p - _vCam, _vEye);

    /// <summary>A point (pose space) on the canvas.</summary>
    Point Proj(Vector3 p)
    {
        var d = p - _vCam;
        float depth = MathF.Max(0.05f, -Vector3.Dot(d, _vEye));
        double nx = Vector3.Dot(d, _vRight) / (depth * _vTan * _vAspect), ny = Vector3.Dot(d, _vUp) / (depth * _vTan);
        return new Point((nx + 1) * 0.5 * _vW - _vX0, (1 - ny) * 0.5 * _vH - _vY0);
    }

    /// <summary>The point (pose space) under a place on the canvas, that far in front of the view.</summary>
    Vector3 Unproj(Point pt, float depth)
    {
        float nx = (float)((pt.X + _vX0) / _vW * 2 - 1), ny = (float)(1 - (pt.Y + _vY0) / _vH * 2);
        return _vCam + (_vRight * (nx * _vTan * _vAspect) + _vUp * (ny * _vTan) - _vEye) * depth;
    }

    /// <summary>
    /// Each refresh while the tab shows: the view, and the hologram of the actual grid kept up (RigStage): its grids asked
    /// for (written out on the simulation thread), the stage told the pose and the view, and the terminal's own dark
    /// backdrop taken out of the picture's way while it shows (as the game does for its map).
    /// </summary>
    void Picture(long now)
    {
        View(_canvas.Bounds.Size);
        // (a mech, robot or grid in the world, or a saved design: its own blueprint)
        bool can = _vOk && _mech != null && (_mech.Live ? _selId > 0 : _selId < 0) && _pose != null && RigStage.Failed == null
                   && now - System.Threading.Volatile.Read(ref RigUi.ClosedAt) > 600;
        // (its grids read afresh: what was read before isn't shown meanwhile, unless it is the same grid changed)
        if (_holoAsk && can) { _holoAsk = false; if (!_holoKeep) GridNpc.RigLink.Holo = null; _holoKeep = false; GridNpc.RigLink.HoloAsks.Enqueue(_selId); }
        var holo = GridNpc.RigLink.Holo;
        if (holo != null && holo.Id == _selId && holo.Why != null && holo.Version != _holoSaid) { _holoSaid = holo.Version; Say(holo.Why); }
        if (RigStage.Failed != null && !_holoFailSaid) { _holoFailSaid = true; Say($"Its blueprint can't be shown: {RigStage.Failed}. Only its joints show."); }
        if (can && holo != null && holo.Id == _selId && holo.Parts != null && holo.Parts.Length == _pose.Length)
        {
            bool beside = LivePlace(out var liveShift);
            RigStage.Wanted = new RigStage.Ask { Id = _selId, Pose = _pose, Centre = Centre, CamAt = _vCam, Up = _vUp, Eye = _vEye,
                                                 Live = beside ? LiveTurned() : null, LiveShift = liveShift, Real = _gkOn && _gkRealOn && _gkRealReady, Gk = _gkOn, Until = now + 1500 };
        }   // (kept up over a stalled frame or two; hidden, it is taken down at once)
        else RigStage.Wanted = null;
        Backdrop(HoloUp);
    }

    /// <summary>The terminal's own backdrop behind its tabs' content (a black sheet: the game hides it for its map tab)
    /// made clear while the hologram shows, and put back.</summary>
    void Backdrop(bool clear)
    {
        if (clear == (_backdropOff != null)) return;
        try
        {
            if (!clear) { var off = _backdropOff; _backdropOff = null; off.Dispose(); return; }
            var screen = this.FindAncestorOfType<TerminalScreen>();
            if (screen == null || AccessTools.Field(typeof(TerminalScreen), "PART_ItemDropArea")?.GetValue(screen) is not Visual sheet) return;
            _backdropOff = sheet.SetValue(Visual.OpacityProperty, 0.0, BindingPriority.Animation);
        }
        catch (Exception e) { if (!_drawErr) { _drawErr = true; ModLog.Error("rig editor: the terminal's backdrop", e); } }
    }

    Vector3 Handle(int i) => Vector3.Transform(_mech.Parts[i].Grab, _pose[i]);
    /// <summary>A hand's or foot's own grab point: its far end from its joint (RigTip), as posed.</summary>
    Vector3 TipAt(int i) => Vector3.Transform(_mech.Parts[i].Tip, _pose[i]);

    /// <summary>
    /// Has a part a hand's or foot's grab point at its far end: the end of an arm or leg (no posable part of its limb below
    /// it), or one with a landing gear or magnetic plate. Dragged, it pulls its limb along in IK (its joints up to the body
    /// follow it), turns its own joint in FK.
    /// </summary>
    bool TipOn(int i)
    {
        if (_mech == null || _mech.Machine || i <= 0 || i >= _mech.Parts.Length) return false;
        var p = _mech.Parts[i];
        if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) return false;
        if (p.Grip) return true;
        string limb = LimbOf(p.Key);
        if (limb.Length == 0 || limb == "head") return false;
        for (int k = 0; k < _mech.Parts.Length; k++)
            if (_mech.Parts[k].Parent == i && _mech.Parts[k].Posable && !_mech.Parts[k].Gone && LimbOf(_mech.Parts[k].Key) == limb) return false;
        return true;
    }

    /// <summary>The hand's or foot's grab point under a place on the picture (within 9 px; -1: none).</summary>
    int TipPick(Point pt)
    {
        double best = 9 * 9; int hit = -1;
        if (_mech == null || _pose == null || _pose.Length != _mech.Parts.Length) return -1;
        for (int i = 1; i < _mech.Parts.Length; i++)
        {
            if (!TipOn(i)) continue;
            var t = TipAt(i);
            if (Depth(t) < 0.3f) continue;
            var tp = Proj(t);
            double dd = (tp.X - pt.X) * (tp.X - pt.X) + (tp.Y - pt.Y) * (tp.Y - pt.Y);
            if (dd < best) { best = dd; hit = i; }
        }
        return hit;
    }
    Vector3 JointAt(int i) => Vector3.Transform(_mech.Parts[i].Pivot, _delta[_mech.Parts[i].Parent]);

    int KindOf(int i)
    {
        string l = _mech.Parts[i].Label;
        return _mech.Parts[i].Parent < 0 ? 0 : l.Contains("head") ? 1 : l.Contains("arm") ? 2 : l.Contains("leg") ? 3 : 4;
    }

    internal void DrawFailed(Exception e) { if (!_drawErr) { _drawErr = true; ModLog.Error("rig editor: drawing", e); } }

    static StreamGeometry Quad(Point a, Point b, Point c, Point d)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(a, true);
            g.LineTo(b); g.LineTo(c); g.LineTo(d);
            g.EndFigure(true);
        }
        return geo;
    }

    /// <summary>A part's box drawn as its twelve edges.</summary>
    void BoxEdges(DrawingContext c, int i, Pen pen)
    {
        var p = _mech.Parts[i];
        var pt = new Point[8];
        for (int k = 0; k < 8; k++)
            pt[k] = Proj(Vector3.Transform(p.BoxC + new Vector3((k & 1) == 0 ? -p.BoxH.X : p.BoxH.X, (k & 2) == 0 ? -p.BoxH.Y : p.BoxH.Y, (k & 4) == 0 ? -p.BoxH.Z : p.BoxH.Z), _pose[i]));
        for (int k = 0; k < 8; k++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((k & bit) == 0) c.DrawLine(pen, pt[k], pt[k | bit]);
    }

    /// <summary>
    /// The picture. The actual grid is the game's own projection behind the panel (RigStage); drawn here is only what
    /// lies over it: the background's tint, the ground's square, the picked part's box as a frame (a part running into
    /// another: red), each joint's line to its part's handle. Where there is no projection (a saved design not in the
    /// world, too many blocks), the joints and handles alone, on the same background. No more than the game's UI
    /// renderer takes in a frame (about 300 line segments).
    /// </summary>
    internal void Draw(DrawingContext c, Size s)
    {
        // (over the stage's black walls the tint comes out as the plain background, 10, 13, 18; no projection: that itself)
        // (Background off: no tint, the sky as the game shows it; still filled, with a clear brush, so the picture takes
        // the mouse where nothing is drawn on it)
        c.FillRectangle(!HoloUp ? _canvasBg : RigStageLook.BackOn ? _tint : Brushes.Transparent, new Rect(s));
        if (_mech == null || _pose == null || _delta == null || _pose.Length != _mech.Parts.Length || !_vOk) return;
        Vector3 right = _vRight, up = _vUp, eye = _vEye;
        int budget = 270;
        int n = _mech.Parts.Length;
        // the ground: a square under it (a regular grid has none of its own; GK's real floor is drawn as it is: RigViewBlocks.cs);
        // while the stage's picture shows, on the stage itself, where what stands in front of it hides it (RigStageLook.cs);
        // Background off: none
        _gridSegs.Clear();
        if (RigStageLook.BackOn && !_mech.HasCentre && !(_gkOn && GkReal && GridNpc.RigLink.GkBlocks is { } gv && gv.Id == _gkRealId))
        {
            float g = _fit * 0.6f;
            Vector3 a = new(-g, 0, -g), b = new(g, 0, -g), d = new(g, 0, g), e = new(-g, 0, g);
            GridLine(c, a, b, false); GridLine(c, b, d, false); GridLine(c, d, e, false); GridLine(c, e, a, false);
            budget -= 4;
        }
        try { GkBlocksDraw(c); } catch { }   // (GK: where a block goes, which one a right click takes: RigViewBlocks.cs)
        GridPublish();
        if (GkBusy) return;   // (dragged, thrown or falling: no handles, they trail what the game shows)
        if (_selPart >= 0 && _selPart < n && !_mech.Parts[_selPart].Gone) { BoxEdges(c, _selPart, _selBoxPen); budget -= 12; }
        if (_picked.Count > 0) for (int pi = 1; pi < n && budget > 12; pi++) if (pi != _selPart && !_mech.Parts[pi].Gone && _picked.Contains(_mech.Parts[pi].Key)) { BoxEdges(c, pi, _ringSelPen); budget -= 12; }   // (the parts picked with Ctrl + click)
        int marked = 0;
        for (int i = 0; i < n && marked < 4; i++)
            if (i != _selPart && !_mech.Parts[i].Gone && _mech.Clash.Contains(_mech.Parts[i].Key)) { BoxEdges(c, i, _clashPen); budget -= 12; marked++; }
        // GK: the torso's own handle (the whole mech is dragged and thrown by it; a regular grid's by its main grid's)
        if (_gkOn && GkActive)
        {
            var mid = Vector3.Transform(_mech.Parts[0].BoxC, _pose[0]);
            if (Depth(mid) >= 0.3f)
            {
                var mp = Proj(mid); double ms = _gkDrag && _drag == 0 ? 9 : 6;
                c.DrawRectangle(null, _gkBodyHeld ? _bonePen : _selPen, new Rect(mp.X - ms, mp.Y - ms, ms * 2, ms * 2));
                budget -= 4;
            }
        }
        // the rotors' rings share what is left once the joints' lines and handles have theirs (and the hands' and feet's
        // grab points theirs: the rings took all that was left, and a hand's or foot's point was drawn only for the picked
        // part, which goes first.)
        int bones = 0, rings = 0, tips = 0;
        for (int i = 0; i < n; i++)
        {
            var p = _mech.Parts[i];
            if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) continue;
            if (p.Rotor && p.Kind == 0) rings++;
            if (!RingOnly(p)) bones++;
            if (TipOn(i)) tips++;
        }
        int ringSeg = rings > 0 ? Math.Clamp((budget - bones * 9 - tips * 4) / rings - 2, 8, 30) : 0;
        // each joint to its part's handle: the picked part first
        foreach (int i in Enumerable.Range(0, n).OrderBy(i => i == _selPart ? 0 : 1))
        {
            var p = _mech.Parts[i];
            if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) continue;
            if (budget < 9) break;
            bool ring = p.Rotor && p.Kind == 0;
            if (ring && budget > ringSeg + 2) budget -= DrawRing(c, i, ringSeg);
            // (a hand or foot: its own grab point at its far end, a round dot on a thin line from its joint)
            if (TipOn(i) && budget >= 4)
            {
                var ta = TipAt(i); var ja = Vector3.Transform(p.Pivot, _delta[p.Parent]);
                if (Depth(ta) >= 0.3f && Depth(ja) >= 0.3f)
                {
                    var tp = Proj(ta);
                    bool hot = i == _hoverTipPart || (i == _drag && _dragTip);
                    c.DrawLine(_bonePen, Proj(ja), tp);
                    double tr = hot ? 7.5 : 5;
                    c.DrawEllipse(i == _selPart || hot ? _mark : _thumb, null, tp, tr, tr);
                    budget -= 4;
                }
            }
            if (RingOnly(p)) continue;   // (a rotor's part sitting on its axis: its ring is its grab)
            var jointAt = Vector3.Transform(p.Pivot, _delta[p.Parent]); var handleAt = Handle(i);
            if (Depth(jointAt) < 0.3f || Depth(handleAt) < 0.3f) continue;   // (behind the view)
            var joint = Proj(jointAt);
            var hp = Proj(handleAt);
            c.DrawLine(i == _selPart ? _selPen : _bonePen, joint, hp);
            // its joint (a hinge's: a dot, dragged across it twists; a rotor's has its ring) and its handle (a square:
            // pulled, it turns its joint); what the mouse is over is bigger
            double js = i == _hoverPart && _hoverJoint ? 6 : 3, hs = i == _hoverPart && !_hoverJoint && !_hoverRing ? 7 : 4;
            if (p.Kind == 0 && !ring) c.FillRectangle(i == _selPart ? _mark : _fill, new Rect(joint.X - js, joint.Y - js, js * 2, js * 2));
            c.FillRectangle(i == _selPart ? _mark : _thumb, new Rect(hp.X - hs, hp.Y - hs, hs * 2, hs * 2));
            budget -= 9;
        }
        // (the body's own handle: a hollow square at its middle)
        if (BodyHandleOn && _pose.Length == n)
        {
            var bh = BodyHandle();
            if (Depth(bh) >= 0.3f)
            {
                var bp = Proj(bh); double bs = _drag == 0 || _hoverPart == 0 ? 9 : 6;
                c.FillRectangle(_drag == 0 ? _mark : _thumb, new Rect(bp.X - bs, bp.Y - bs, bs * 2, bs * 2));
                c.FillRectangle(_canvasBg, new Rect(bp.X - bs + 2, bp.Y - bs + 2, bs * 2 - 4, bs * 2 - 4));
            }
        }
    }

    // ---- a rotor's ring ----
    struct RingAt { public Vector3 C, A, U, V, M, U0; public float R; }

    /// <summary>A rotor's part whose blocks sit on its axis (a head on its neck): it has no handle to pull, its ring alone.</summary>
    static bool RingOnly(GridNpc.RigPartView p) => p.Rotor && p.Kind == 0 && (p.Grab - p.BoxC).LengthSquared() > 1e-6f;

    static float WrapPi(float a) { while (a > MathF.PI) a -= 2 * MathF.PI; while (a < -MathF.PI) a += 2 * MathF.PI; return a; }

    /// <summary>
    /// A rotor's ring as the picture has it now (pose space): its middle (the joint), its axis, two directions across it
    /// fixed to the part it hangs from (U: the ring's own zero), where the part itself is turned to on it (M), and its
    /// radius, never less across the picture than can be grabbed.
    /// </summary>
    bool RingOf(int i, out RingAt g)
    {
        g = default;
        var p = _mech.Parts[i];
        if (!p.Rotor || !p.Posable || p.Gone || p.Kind != 0 || p.Parent < 0 || p.Parent >= i) return false;
        g.C = Vector3.Transform(p.Pivot, _delta[p.Parent]);
        float depth = Depth(g.C);
        if (depth < 0.3f) return false;
        g.A = Vector3.Normalize(Vector3.TransformNormal(p.Axis, _delta[p.Parent]));
        g.U0 = Vector3.Normalize(Vector3.Cross(p.Axis, MathF.Abs(p.Axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        // (its zero fixed to the side of the joint that stays put, its mark on the side that turns: RingTurnsParent)
        bool up = RingTurnsParent(i);
        g.U = RingMark(g, up ? _delta[i] : _delta[p.Parent]);
        g.V = Vector3.Cross(g.A, g.U);
        g.M = RingMark(g, up ? _delta[p.Parent] : _delta[i]);
        g.R = MathF.Max(p.Ring, 16f * depth * _vTan / (float)(_vH * 0.5));   // (16 px at least)
        return true;
    }

    /// <summary>
    /// Does turning this rotor move the part it hangs from, not its own? So when the C.O.M is its part or hangs from it:
    /// the C.O.M stays put (RigFk), and the rest of the body turns round it. Its ring is then fixed to its own part, which
    /// stays, and its mark goes round with the part above. Not in GK (the real copy's own motion).
    /// </summary>
    bool RingTurnsParent(int i)
    {
        if (_gkOn || _mech == null || _mech.Machine) return false;
        int com = ComIndex();
        for (int k = com, n = 0; k > 0 && k < _mech.Parts.Length && n < 64; k = _mech.Parts[k].Parent, n++) if (k == i) return true;
        return false;
    }

    /// <summary>Where a rotor's mark is round its ring in a pose (both read in that pose: its zero from the side that stays,
    /// its mark from the side that turns).</summary>
    float RingMarkPhase(int i, VMatrix[] delta, bool up)
    {
        var p = _mech.Parts[i];
        var g = new RingAt { A = Vector3.Normalize(Vector3.TransformNormal(p.Axis, delta[p.Parent])) };
        g.U0 = Vector3.Normalize(Vector3.Cross(p.Axis, MathF.Abs(p.Axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        g.U = Vector3.UnitX;   // (RingMark's fallback only)
        g.U = RingMark(g, up ? delta[i] : delta[p.Parent]);
        g.V = Vector3.Cross(g.A, g.U);
        return PhaseOf(g, RingMark(g, up ? delta[p.Parent] : delta[i]));
    }

    /// <summary>Where on its ring a rotor's part is turned to (a direction across its axis), posed so.</summary>
    static Vector3 RingMark(RingAt g, VMatrix partDelta)
    {
        var m = Vector3.TransformNormal(g.U0, partDelta);
        m -= g.A * Vector3.Dot(m, g.A);
        return m.LengthSquared() > 1e-8f ? Vector3.Normalize(m) : g.U;
    }

    static float PhaseOf(RingAt g, Vector3 dir) => MathF.Atan2(Vector3.Dot(dir, g.V), Vector3.Dot(dir, g.U));

    /// <summary>A rotor's ring drawn: a thin white circle round its joint, across its axis (the picked part's: its
    /// colour), in twelve sections: the section under the mouse, or the one held, drawn thick; and a mark on it that goes
    /// round with the part. The segments used.</summary>
    int DrawRing(DrawingContext c, int i, int seg)
    {
        if (!RingOf(i, out var g)) return 0;
        bool held = (i == _drag && _dragRing) || (_gkRing && i == _gkRingPart), hover = i == _hoverPart && _hoverRing;
        bool hot = held || hover;
        int hotSec = held ? RingSection(_gkRing && i == _gkRingPart ? _gkRingCur : _ringPhase) : hover ? RingSection(_hoverRingPhase) : -1;
        var pen = i == _selPart ? _ringSelPen : _ringPen;
        int used = 0, per = Math.Max(2, seg / RingSections);
        for (int sct = 0; sct < RingSections; sct++)
        {
            float a0 = sct * MathF.Tau / RingSections + 0.05f, a1 = (sct + 1) * MathF.Tau / RingSections - 0.05f;
            var sp = sct == hotSec ? _ringHotPen : pen;
            Point prev = default; bool have = false;
            for (int k = 0; k <= per; k++)
            {
                float a = a0 + (a1 - a0) * k / per;
                var w = g.C + (g.U * MathF.Cos(a) + g.V * MathF.Sin(a)) * g.R;
                if (Depth(w) < 0.3f) { have = false; continue; }
                var pt = Proj(w);
                if (have) { c.DrawLine(sp, prev, pt); used++; }
                prev = pt; have = true;
            }
        }
        var markAt = g.C + g.M * g.R;
        if (Depth(markAt) >= 0.3f)
        {
            var mp = Proj(markAt); double ms = hot ? 5 : 3.5;
            c.FillRectangle(i == _selPart ? _mark : _thumb, new Rect(mp.X - ms, mp.Y - ms, ms * 2, ms * 2));
            used += 2;
        }
        return used;
    }

    const int RingSections = 12;
    float _hoverRingPhase;   // where round the ring under the mouse it is

    /// <summary>Which of a ring's sections a place round it is in.</summary>
    static int RingSection(float phase)
    {
        float a = phase % MathF.Tau;
        if (a < 0f) a += MathF.Tau;
        return Math.Clamp((int)(a / (MathF.Tau / RingSections)), 0, RingSections - 1);
    }

    /// <summary>How near a place on the picture is to a rotor's ring (pixels, squared), and where on the ring that is.</summary>
    bool RingNear(int i, Point pt, out double dd, out float phase)
    {
        dd = double.MaxValue; phase = 0;
        if (!RingOf(i, out var g)) return false;
        for (int k = 0; k < 64; k++)
        {
            float a = k * 2 * MathF.PI / 64;
            var w = g.C + (g.U * MathF.Cos(a) + g.V * MathF.Sin(a)) * g.R;
            if (Depth(w) < 0.3f) continue;
            var q = Proj(w);
            double d = (q.X - pt.X) * (q.X - pt.X) + (q.Y - pt.Y) * (q.Y - pt.Y);
            if (d < dd) { dd = d; phase = a; }
        }
        return dd < double.MaxValue;
    }

    /// <summary>
    /// Where round a ring the mouse has the point held: the place on the ring as the picture draws it nearest the mouse,
    /// looked for within 0.8 rad of where the point was. Before, the mouse's line of sight met the ring's plane (seen from
    /// along the axis) or the mouse went along the ring's stretch on the screen (edge on), and a ring seen at a slant went
    /// from one to the other as the mouse moved; near the ring's middle, or at the ends of a flat ellipse, a pixel turned
    /// it a long way. Now it goes along the ring as drawn, whichever way it is seen, a little at a time, so it follows the
    /// mouse round it.
    /// </summary>
    float RingPhaseAt(RingAt g, Point mouse, float around)
    {
        Vector3 On(float a) => g.C + (g.U * MathF.Cos(a) + g.V * MathF.Sin(a)) * g.R;
        float best = around; double bestD = double.MaxValue;
        void Look(float a)
        {
            var w = On(a);
            if (Depth(w) < 0.3f) return;
            var q = Proj(w);
            // (a few pixels either way go to the nearer place round the ring: seen edge on, the near and far side lie a pixel
            // apart, and the point stays on the side it is on)
            double dd = (q.X - mouse.X) * (q.X - mouse.X) + (q.Y - mouse.Y) * (q.Y - mouse.Y) + 6.0 * (a - around) * (a - around);
            if (dd < bestD) { bestD = dd; best = a; }
        }
        for (int k = -16; k <= 16; k++) Look(around + k * 0.05f);
        float coarse = best;
        for (int k = -5; k <= 5; k++) Look(coarse + k * 0.01f);
        return bestD < double.MaxValue ? best : around;
    }

    float _ringPhase, _ringOffset;   // the point of the ring held (its place round it), and how far round from the part's own mark it is
    bool _ringRebase;                // turned by Q/E while held: the next mouse move takes the held point where it is now

    void RingGrab(int i, float phase)
    {
        _ringPhase = phase; _ringOffset = 0; _ringRebase = false;
        if (RingOf(i, out var g)) _ringOffset = WrapPi(phase - PhaseOf(g, g.M));
    }

    /// <summary>
    /// A rotor's ring dragged: the point of it that was grabbed goes round with the mouse, and the joint turns with it.
    /// Seen from along its axis the point is where the mouse's line of sight meets the ring's plane; seen edge on, it goes
    /// along the ring as the mouse goes along it on the picture. Which way the joint's angle turns the part isn't assumed:
    /// both ways are tried, the one that brings the part's mark where it should be is kept. Inside its limits; a rotor
    /// with none goes right round.
    /// </summary>
    void RingDrag(int i, Point from, Point to)
    {
        var c = Clip;
        if (c == null || _mech == null || i < 0 || i >= _mech.Parts.Length || !RingOf(i, out var g)) return;
        float phase = RingPhaseAt(g, to, _ringPhase);
        if (_ringRebase) { _ringRebase = false; _ringOffset = WrapPi(phase - PhaseOf(g, g.M)); _ringPhase = phase; return; }   // (after Q/E: from where it is now)
        float target = WrapPi(phase - _ringOffset), mark = PhaseOf(g, g.M), turn = WrapPi(target - mark);
        if (MathF.Abs(turn) < 1e-4f) { _ringPhase = phase; return; }
        var part = _mech.Parts[i];
        // (no faster than its own drag speed: the ring's rim, m/s)
        float dt = DragDt();
        if (_rig.DragSpeed != null && _rig.DragSpeed.TryGetValue(part.Key, out float spd))
        {
            float most = spd * dt / MathF.Max(0.25f, g.R);
            if (most < 1e-5f) return;
            turn = Math.Clamp(turn, -most, most);
            target = WrapPi(mark + turn);
        }
        bool free = part.Min <= -MathF.PI + 0.01f && part.Max >= MathF.PI - 0.01f;
        var ang = new float[_mech.Parts.Length];
        for (int k = 0; k < ang.Length; k++) ang[k] = AngleOf(k);
        var root = RootNow();
        bool up = RingTurnsParent(i);
        float keep = ang[i], bestErr = float.MaxValue, bestA = keep, bestMark = mark;
        foreach (float cand in new[] { keep + turn, keep - turn })
        {
            ang[i] = free ? WrapPi(cand) : Math.Clamp(cand, part.Min, part.Max);
            GridNpc.RigFk(_mech, k => ang[k], root, out var delta, ResOf);
            // (read in that pose: the C.O.M below it keeps its own part put and turns the body above)
            float at2 = RingMarkPhase(i, delta, up), err = MathF.Abs(WrapPi(at2 - target));
            if (err < bestErr) { bestErr = err; bestA = ang[i]; bestMark = at2; }
        }
        PutHeld(c, KeyHere(c), part.Key, bestA);
        _ringPhase = WrapPi(bestMark + _ringOffset);
        RotorNote(i, "its ring", bestA);
        Changed();
    }

    // ---- dragging a part, orbiting the view ----
    int _drag = -1, _hoverPart = -1; bool _orbit, _dragTwist, _dragRing, _dragLimb, _hoverJoint, _hoverRing; Point _last;
    Vector _limbOff;   // (_dragLimb: where on the screen the part was grabbed, from its handle)
    bool _dragTip; int _hoverTipPart = -1; Vector _tipOff;   // (a hand's or foot's grab point held / under the mouse: TipOn; where it was grabbed, from it)

    // ---- a part held while the clip plays. What the player has hold of was drawn as the loop had it that moment, so it
    // was pulled away from the mouse as the loop went on. Now it is shown as the player has it, and each frame that goes
    // into the key the play head is nearest, so the loop takes it as it goes round; the rest of the clip plays on, unpaused
    // ----
    readonly Dictionary<string, float> _over = new();   // channel -> the value the player holds it at
    bool OverOn => _playing && ((_world ? _grab : _drag) >= 0 || _angleBar.Down);   // (the angle bar dragged while it plays too)
    // the two toggles beside Undo and Copy pose: Key while playing off, a drag while the clip plays only moves the part
    // for the moment (shown held, nothing keyed); Smoothing on, the keys a play-time drag sets are evened out over time
    // when it is let go (SmoothTouched)
    Border _keyPlayBtn, _smoothBtn, _smoothNowBtn; bool _liveKey = true, _smoothKeys;
    readonly Dictionary<string, HashSet<int>> _smoothTouched = new();   // channel -> the keys a play-time drag set, since the last let-go
    void Touch(string key, int at) { if (!_smoothTouched.TryGetValue(key, out var set)) _smoothTouched[key] = set = new HashSet<int>(); set.Add(at); }
    RigBar _smoothBar; TextBlock _smoothText, _smoothLabel; float _smoothStrength = 1f;   // (how far the smoothing reaches and how hard it blends, as shown: 0.2x to 3x)
    // Sub-Key (top bar): while it is on, every key a play-time drag writes keeps the value it had first (SubBase), and
    // when the drag is let go each key's change becomes a sub-key on it (SubKeysFromDrag: into the picked sub-key of that
    // key, else a new one), as a right click while holding a part makes one (RigViewKeys.cs)
    Border _subKeyBtn; bool _subKeyMode;
    readonly Dictionary<(string Key, int At), float> _subDragBase = new();
    void SubBase(string key, int at, float old) { if (_subKeyMode && _playing && !_subDragBase.ContainsKey((key, at))) _subDragBase[(key, at)] = old; }
    // Sub-keys only (beside Play): the clip is held as it is at the time it was switched on, and only the sub-keys'
    // movements play along the loop over that (SampleCh); drags still go into the keys the play head is nearest
    Border _subLoopBtn; bool _subLoop; float _subLoopBaseT;
    Dictionary<string, List<float>> _subDelta; string _subDeltaSig = "";
    // Main keys only (the time bar's menu): the sub-keys' movements left out of the clip as it plays
    bool _mainOnly;

    string PlayModeLabel(int mode)
    {
        bool now = mode == 0 ? !_subLoop && !_mainOnly : mode == 1 ? _mainOnly : _subLoop;
        return (mode == 0 ? "Play: main keys and sub-keys" : mode == 1 ? "Play: main keys only" : "Play: sub-keys only") + (now ? "   (now)" : "");
    }

    void PlayModeSet(int mode)
    {
        if (mode == 2)
        {
            _mainOnly = false; _subDeltaSig = "";
            if (!_subLoop) ToggleSubLoop();
            else if (!_playing) { _playing = true; EndDemo(); _touched = true; MarkPlay(); }
            return;
        }
        if (_subLoop) { _subLoop = false; _subDelta = null; }
        _mainOnly = mode == 1; _subDeltaSig = "";
        if (!_playing) { _playing = true; EndDemo(); _touched = true; MarkPlay(); }
        Say(mode == 1 ? "Playing the main keys only: the sub-keys' movements are left out while it plays (they stay in the clip)." : "Playing the main keys and the sub-keys together, as the clip is.");
    }

    // the time bars' sections: which are closed, for the clip shown (both bars share them)
    readonly HashSet<int> _tlClosed = new(); string _tlSecFor = "";
    static int TlSectionCount(RigClip c) => c == null ? 1 : Math.Clamp((int)MathF.Round(c.Length / 0.5f), 1, 12);

    void TlSections(RigTimeline tl, RigClip c)
    {
        // (the sections are stretches of the clip: another clip, or its length changed (a recording growing it), and the
        // closed ones would be other stretches: all open again)
        int n = TlSectionCount(c);
        string f = $"{_selId}/{_state}/{n}/{(c == null ? 0f : MathF.Round(c.Length, 2))}";
        if (f != _tlSecFor) { _tlSecFor = f; _tlClosed.Clear(); }
        if (!tl.Big) { double hgt = n > 1 || tl.Split ? 44 : 30; if (Math.Abs(tl.Height - hgt) > 0.5) tl.Height = hgt; }   // (room for the tabs and the keys' lane)
        if (_tlClosed.Count > 0) _tlClosed.RemoveWhere(s => s < 0 || s >= n);
        tl.Sections = n; tl.Closed = _tlClosed;
        tl.ToggleSection ??= s =>
        {
            if (_tlClosed.Remove(s)) Say($"Section {s + 1} of the time bar is open again.");
            else { _tlClosed.Add(s); Say($"Section {s + 1} of the time bar is closed: its keys are out of the way (click its tab to open it; the menu opens them all)."); }
        };
    }

    void TlCloseOthers(float t)
    {
        var c = Clip; int n = TlSectionCount(c);
        if (c == null || n <= 1) return;
        int keep = Math.Clamp((int)(t / MathF.Max(1e-4f, c.Length / n)), 0, n - 1);
        _tlClosed.Clear();
        for (int s = 0; s < n; s++) if (s != keep) _tlClosed.Add(s);
        Say($"Only section {keep + 1} of the time bar is open: click a tab to open another, or the menu opens them all.");
    }

    void ToggleSubKeyMode()
    {
        _subKeyMode = !_subKeyMode; _subDragBase.Clear();
        Say(_subKeyMode ? "Sub-Key: what you drag while the clip plays is kept as sub-keys on the keys it passes (let go: one per key, or added to the key's picked sub-key). The Key Menu plays, copies or removes each by itself; the clip's keys are left as they were when a sub-key is removed."
                        : "Sub-Key off: a drag while the clip plays goes straight into its keys, as before.");
    }

    void ToggleSubLoop()
    {
        _subLoop = !_subLoop;
        if (_subLoop)
        {
            _subLoopBaseT = _time; _subDeltaSig = ""; _mainOnly = false;
            if (!_playing) { _playing = true; EndDemo(); _touched = true; MarkPlay(); }
            Say($"Subs only: the clip is held as it is at {_subLoopBaseT:0.00} s (without its sub-keys' movements), and only the sub-keys' movements play along the loop over it. Drag parts (with Sub-Key on) to animate on the sub-keys alone. Off: the whole clip plays again.");
        }
        else { _subDelta = null; Say("The whole clip plays again."); }
    }

    /// <summary>Each refresh while Sub-keys only is on: a channel per sub-keyed part holding every sub-key's movement at its
    /// key (zero elsewhere), rebuilt when the sub-keys change.</summary>
    void SubDeltaTick(RigClip clip)
    {
        if ((!_subLoop && !_mainOnly) || clip == null) { _subDelta = null; _subDeltaSig = ""; return; }
        var subs = clip.Subs;
        string sig = $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(clip)}|{clip.T.Count}|{clip.T.Sum():0.####}|{(subs == null ? "" : string.Join(",", subs.Where(s => s != null).Select(s => $"{s.T:0.###}:{s.D?.Count ?? 0}:{(s.D == null ? 0f : s.D.Values.Sum(MathF.Abs)):0.####}")))}";
        if (sig == _subDeltaSig && _subDelta != null) return;
        _subDeltaSig = sig;
        var d = new Dictionary<string, List<float>>();
        if (subs != null)
            foreach (var s in subs)
            {
                if (s?.D == null) continue;
                int at = KeyAtTime(clip, s.T);
                if (at < 0) continue;
                foreach (var (key, by) in s.D)
                {
                    if (!d.TryGetValue(key, out var ch)) d[key] = ch = Enumerable.Repeat(0f, clip.T.Count).ToList();
                    ch[at] += by;
                }
            }
        _subDelta = d;
    }

    List<float> SubDeltaChannel(string key) => _subDelta != null && _subDelta.TryGetValue(key, out var ch) ? ch : null;

    /// <summary>A channel's value at the time shown. Sub-keys only: the clip held at the time it was switched on, with the
    /// sub-keys' movements played along the loop over it.</summary>
    float SampleCh(RigClip clip, string key, List<float> ch, bool round = false)
    {
        if (!_subLoop && !_mainOnly) return GridNpc.RigSample(clip, ch, _time, round);
        if (_mainOnly)
        {
            // (the main keys alone: the sub-keys' movements, which are in the keys, taken out as it plays)
            float m = GridNpc.RigSample(clip, ch, _time, round);
            var mch = SubDeltaChannel(key);
            if (mch != null && mch.Count == clip.T.Count) m -= GridNpc.RigSample(clip, mch, _time);
            return round ? WrapPi(m) : m;
        }
        float v = GridNpc.RigSample(clip, ch, _subLoopBaseT, round);
        var dch = SubDeltaChannel(key);
        // (the sub-keys' movements are in the keys already: taken out at the held time, played along the loop instead)
        if (dch != null && dch.Count == clip.T.Count) v += GridNpc.RigSample(clip, dch, _time) - GridNpc.RigSample(clip, dch, _subLoopBaseT);
        return round ? WrapPi(v) : v;
    }

    /// <summary>Sub-Key: the keys a play-time drag changed, each change kept as a sub-key on its key (once the drag is let go).</summary>
    void SubKeysFromDrag()
    {
        if (_subDragBase.Count == 0) return;
        var bases = _subDragBase.ToList(); _subDragBase.Clear();
        var c = Clip;
        if (c == null || !_subKeyMode) return;
        int made = 0, added = 0;
        foreach (var group in bases.GroupBy(b => b.Key.At).OrderBy(g => g.Key))
        {
            int at = group.Key;
            if (at < 0 || at >= c.T.Count) continue;
            var d = new Dictionary<string, float>();
            foreach (var kv in group)
            {
                string key = kv.Key.Key;
                if (!c.Ch.TryGetValue(key, out var ch) || at >= ch.Count) continue;
                float by = ch[at] - kv.Value;
                if (MathF.Abs(by) > 1e-4f) d[key] = by;
            }
            if (d.Count == 0) continue;
            if (SubPickedOf(c, c.T[at]) is RigSubKey into) { foreach (var (key, by) in d) into.D[key] = (into.D.TryGetValue(key, out float had) ? had : 0f) + by; added++; }
            else { SubsOf(c).Add(new RigSubKey { T = c.T[at], Name = SubName(d), D = d }); made++; }
        }
        if (made + added == 0) return;
        _keySig = ""; _subMarkSig = ""; _subBase = null; _subDeltaSig = "";
        Changed();
        Say($"Sub-Key: {made} sub-key(s) made{(added > 0 ? $" and {added} added to picked ones" : "")} along the loop from that drag. Right click a key, Key Menu, to play, copy or remove each.");
    }

    /// <summary>A value a drag sets in a key; while the clip plays, held as the player has it too.</summary>
    void PutHeld(RigClip c, int at, string key, float v)
    {
        if (_playing && !_liveKey) { _over[key] = v; return; }   // (Key while playing off: shown as held, not keyed)
        var chn = Channel(c, key);
        SubBase(key, at, chn[at]);
        chn[at] = v;
        if (OverOn) { _over[key] = v; if (_smoothKeys) Touch(key, at); }
    }

    /// <summary>Each frame while the clip plays: what is held goes into the key the play head is nearest. Let go, or
    /// stopped: nothing held.</summary>
    void OverTick(RigClip clip, long now)
    {
        if (_over.Count == 0) return;
        if (!OverOn || clip == null || clip.T.Count == 0) { _over.Clear(); SmoothTouched(); SubKeysFromDrag(); return; }
        if (!_liveKey) return;   // (shown as held only)
        int at = NearKey(clip, _time);
        foreach (var (key, v) in _over) { var chn = Channel(clip, key); SubBase(key, at, chn[at]); chn[at] = v; if (_smoothKeys) Touch(key, at); }
        _dirty = true; _dirtyAt = now;
    }

    /// <summary>
    /// Smoothing on: the keys a drag set while the clip played (a part dragged, the angle bar), and the key either side of
    /// each, are evened out over time once let go: each takes a time-weighted blend of its neighbours (a bell as wide as
    /// the clip's own key spacing, at least 0.15 s; round the loop's end when the clip loops whole), twice over, so a drag
    /// made at a slow play rate doesn't stutter played at speed. Keys the drag didn't set stay as they are, and a clip
    /// that doesn't loop keeps its first and last keys.
    /// </summary>
    void SmoothTouched()
    {
        if (_smoothTouched.Count == 0) return;
        var touched = _smoothTouched.ToDictionary(kv => kv.Key, kv => new HashSet<int>(kv.Value)); _smoothTouched.Clear();
        var c = Clip;
        if (c == null || c.T.Count < 3 || !_smoothKeys) return;
        int n = c.T.Count;
        float len = MathF.Max(c.Length, c.T[n - 1] + 1e-3f);
        bool loop = c.Loop && c.LoopFrom <= 0f && c.LoopTo <= 0f;
        float spacing = loop ? len / n : (c.T[n - 1] - c.T[0]) / (n - 1);
        // (the strength slider: how wide the bell is (in key spacings), how many keys either side are taken in, how many passes)
        float strength = Math.Clamp(_smoothStrength, 0.2f, 3f) * (2f / 3f);   // (3x shown: as strong as 2x was)
        float sigma = strength * MathF.Max(0.15f, spacing), window = 2.5f * sigma;
        int reach = (int)MathF.Ceiling(strength * 1.5f), passes = 1 + (int)MathF.Round(strength);
        bool any = false;
        foreach (var (key, set) in touched)
        {
            if (!c.Ch.TryGetValue(key, out var ch) || ch.Count != n) continue;
            bool round = RoundChannel(key);
            var targets = new HashSet<int>();
            foreach (int k in set)
            {
                if (k < 0 || k >= n) continue;
                targets.Add(k);
                for (int r = 1; r <= reach; r++) { targets.Add(loop ? ((k - r) % n + n) % n : Math.Max(0, k - r)); targets.Add(loop ? (k + r) % n : Math.Min(n - 1, k + r)); }
            }
            for (int pass = 0; pass < passes; pass++)
            {
                var src = ch.ToArray();
                foreach (int k in targets)
                {
                    if (!loop && (k == 0 || k == n - 1)) continue;
                    float sum = 0f, wsum = 0f, mid = src[k];
                    void Take(int j)
                    {
                        float dt = c.T[j] - c.T[k];
                        if (loop) { if (dt > len / 2) dt -= len; else if (dt < -len / 2) dt += len; }
                        if (MathF.Abs(dt) > window) return;
                        float w = MathF.Exp(-(dt * dt) / (sigma * sigma));
                        float v = src[j];
                        if (round) v = mid + WrapPi(v - mid);
                        sum += w * v; wsum += w;
                    }
                    // (only the keys within the window, found by their times, which ascend; round the loop's end too. A window
                    // reaching round half the loop: every key, each once)
                    if (loop && window * 2f >= len) { for (int j = 0; j < n; j++) Take(j); }
                    else
                    {
                        for (int j = KeyAtOrAfter(c, c.T[k] - window); j < n && c.T[j] <= c.T[k] + window; j++) Take(j);
                        if (loop && c.T[k] - window < 0f) for (int j = KeyAtOrAfter(c, c.T[k] - window + len); j < n; j++) Take(j);
                        if (loop && c.T[k] + window > len) for (int j = 0; j < n && c.T[j] <= c.T[k] + window - len; j++) Take(j);
                    }
                    if (wsum > 0f) { SubBase(key, k, src[k]); ch[k] = round ? WrapPi(sum / wsum) : sum / wsum; any = true; }
                }
            }
        }
        if (any) Changed();
    }

    /// <summary>Smooth clip: every key of every channel of the clip evened out over time at the strength set, the whole
    /// clip at once. Undo takes it back.</summary>
    void SmoothAll()
    {
        var c = Clip;
        if (c == null || c.T.Count < 3) { Say("Nothing to smooth: the clip needs three keys or more."); return; }
        _smoothTouched.Clear();
        foreach (var key in c.Ch.Keys.ToList()) for (int k = 0; k < c.T.Count; k++) Touch(key, k);
        bool was = _smoothKeys; _smoothKeys = true;
        try { SmoothTouched(); } finally { _smoothKeys = was; }
        Say($"The whole clip is smoothed at {_smoothStrength:0.0}x ({c.Ch.Count} channel(s), {c.T.Count} keys). Undo takes it back; a stronger setting flattens it further.");
    }

    /// <summary>The first key at or after a time (the keys' times ascend).</summary>
    static int KeyAtOrAfter(RigClip c, float t)
    {
        int lo = 0, hi = c.T.Count;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (c.T[mid] < t) lo = mid + 1; else hi = mid; }
        return lo;
    }

    /// <summary>A channel that goes all the way round (a rotor's, the body's turn): its values wrap at pi.</summary>
    bool RoundChannel(string key)
    {
        if (key == GridNpc.RigRoot[3]) return true;
        var p = _mech?.Parts.FirstOrDefault(x => x.Key == key);
        return p != null && GridNpc.RigRound(p.Min, p.Max);
    }

    internal void CanvasDown(Point pt, Size s, bool turnOnly = false)
    {
        _drag = -1; _orbit = false; _dragTwist = false; _dragRing = false; _dragLimb = false; _dragTip = false; _last = pt;
        if (turnOnly)
        {
            // the right button: on a joint (its dot or ring, its part's handle), its menu; anywhere else the view turns
            if (_mech != null && _pose != null && _delta != null && _pose.Length == _mech.Parts.Length)
            {
                View(s);
                if (_vOk) { var on = PickAt(pt).Part; if (on > 0) { JointMenu(on, _canvas, pt); return; } }
                if (_vOk && _gkOn) GkBlockPress(pt, true);   // (GK: on a block, a right click takes it away; a drag turns the view)
            }
            _orbit = true; return;
        }
        if (_mech == null || _pose == null || _delta == null || _pose.Length != _mech.Parts.Length) return;
        View(s);
        if (!_vOk) return;
        if (_gkOn && GkBlockPress(pt, false)) { _orbit = true; return; }   // (GK, building: a click puts a block; a drag turns the view)
        if (_gkOn) { if (!GkDown(pt)) _orbit = true; return; }   // (GK: the part is taken hold of, the body follows as it may)
        // (a hand's or foot's grab point: first, it lies over its part's own handle and joint)
        int tipHit = GridNpc.RigKeyDown(0x11) ? -1 : TipPick(pt);
        if (tipHit > 0)
        {
            _selPart = tipHit; _listsSig = "";
            if (Clip == null) { Say("This state is dynamic. Make it custom first (from dynamic, or blank) to pose it."); return; }
            _drag = tipHit; EndDemo();
            var tp = Proj(TipAt(tipHit));
            _tipOff = new Vector(pt.X - tp.X, pt.Y - tp.Y); _dragTip = true;
            return;
        }
        var (hit, joint, ring, phase) = PickAt(pt);
        if (hit < 0) { _orbit = true; return; }   // (empty space: the view orbits)
        if (GridNpc.RigKeyDown(0x11)) { PickToggle(hit); return; }   // (Ctrl + left click: picked with the others, not dragged)
        if (hit == 0) { _drag = 0; EndDemo(); Say(IsMachine ? "Its main grid: drag up and down to raise and lower the whole grid, sideways to turn it; with Shift, to pitch and roll it (in the editor: the grid in the world moves only by its joints)." : "The body: drag up and down to raise and lower it, sideways to turn it; with Shift, to pitch and roll it."); return; }
        _selPart = hit; _listsSig = "";
        if (Clip == null) { Say(IsMachine ? "Make a clip first (New clip), then pose its joints." : "This state is dynamic. Make it custom first (from dynamic, or blank) to pose it."); return; }
        _drag = hit; EndDemo();   // (the clip plays on if it was playing: keys are worked on while it loops)
        // (IK: the end of a limb (a wrist, a foot) grabbed where its own joint would only turn (its ring, its joint's dot,
        // a handle on its joint) leads its limb instead: the joints above it follow it, as dragging its handle does. FK,
        // and every other grab, as before)
        if (_ik && IkLimbEnd(hit) && (ring || joint || Lever(hit) < 18))
        {
            var h = Proj(Handle(hit));
            _limbOff = new Vector(pt.X - h.X, pt.Y - h.Y); _dragLimb = true;
            return;
        }
        if (ring) { _dragRing = true; RingGrab(hit, phase); return; }   // (a rotor's ring: the point grabbed goes round with the mouse)
        // its joint's dot grabbed, or its handle with next to no lever across the picture (on its joint's axis as seen from
        // here: a head on its neck's rotor): it is turned by dragging across it; else its handle follows the mouse
        _dragTwist = _mech.Parts[hit].Kind == 0 && (joint || Lever(hit) < 18);
    }

    /// <summary>Is a part the end of its limb (no posable part of the same limb below it) with a joint of that limb above it:
    /// what IK moves by its limb? (A mech's arms and legs by their names: LimbOf.)</summary>
    bool IkLimbEnd(int i)
    {
        if (_mech == null || _mech.Machine || i <= 0 || i >= _mech.Parts.Length) return false;
        string limb = LimbOf(_mech.Parts[i].Key);
        if (limb.Length == 0) return false;
        int up = _mech.Parts[i].Parent;
        if (up <= 0 || !_mech.Parts[up].Posable || LimbOf(_mech.Parts[up].Key) != limb) return false;
        for (int k = 0; k < _mech.Parts.Length; k++)
            if (_mech.Parts[k].Parent == i && _mech.Parts[k].Posable && !_mech.Parts[k].Gone && LimbOf(_mech.Parts[k].Key) == limb) return false;
        return true;
    }

    /// <summary>The part whose handle, whose joint's dot, or whose rotor's ring (where on it) is under a place on the
    /// picture (-1: none).</summary>
    (int Part, bool Joint, bool Ring, float Phase) PickAt(Point pt)
    {
        double best = 14 * 14; int hit = -1; bool joint = false, ring = false; float phase = 0;
        for (int i = 0; i < _mech.Parts.Length; i++)
        {
            var p = _mech.Parts[i];
            if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) continue;
            bool rotor = p.Rotor && p.Kind == 0;
            var handleAt = Handle(i);
            if (!RingOnly(p) && Depth(handleAt) >= 0.3f)
            {
                var h = Proj(handleAt);
                double dd = (h.X - pt.X) * (h.X - pt.X) + (h.Y - pt.Y) * (h.Y - pt.Y);
                if (dd < best) { best = dd; hit = i; joint = false; ring = false; }
            }
            var jointAt = JointAt(i);
            if (p.Kind == 0 && !rotor && Depth(jointAt) >= 0.3f)
            {
                var j = Proj(jointAt);
                double dd = (j.X - pt.X) * (j.X - pt.X) + (j.Y - pt.Y) * (j.Y - pt.Y);
                if (dd < best - 1) { best = dd; hit = i; joint = true; ring = false; }
            }
            // (its ring: within 9 px of its line)
            if (rotor && RingNear(i, pt, out double rd, out float at) && rd < 9 * 9 && rd < best - 1) { best = rd; hit = i; joint = false; ring = true; phase = at; }
        }
        // (the body itself, at its middle: dragged, the whole body rises and turns)
        if (BodyHandleOn)
        {
            var bh = BodyHandle();
            if (Depth(bh) >= 0.3f)
            {
                var b0 = Proj(bh);
                double dd = (b0.X - pt.X) * (b0.X - pt.X) + (b0.Y - pt.Y) * (b0.Y - pt.Y);
                if (dd < 11 * 11 && dd < best - 1) { hit = 0; joint = false; ring = false; }
            }
        }
        return (hit, joint, ring, phase);
    }

    // ---- the body dragged ---- (a regular grid's main grid too; they move it in the editor (and GK), never the grid in
    // the world, which its joints' own motors animate)
    bool BodyHandleOn => _mech != null && !_gkOn && Clip != null && _pose != null && _pose.Length > 0;
    Vector3 BodyHandle() => Vector3.Transform(_mech.Parts[0].BoxC, _pose[0]);

    /// <summary>The body's handle dragged across the picture: up and down it rises and sinks, sideways it turns; with
    /// Shift held it pitches and rolls. Set at the time picked, in its "whole body" rows.</summary>
    void BodyDrag(Point from, Point to)
    {
        float depth = MathF.Max(0.3f, Depth(BodyHandle()));
        var d = Unproj(to, depth) - Unproj(from, depth);
        float dx = (float)(to.X - from.X), dy = (float)(to.Y - from.Y);
        var r = RootNow();
        if (GridNpc.RigKeyDown(0x10))
        {
            if (dy != 0f) SetAngle(-3, (r[1] + dy * 0.004f) * 180f / MathF.PI);
            if (dx != 0f) SetAngle(-4, (r[2] + dx * 0.004f) * 180f / MathF.PI);
        }
        else
        {
            if (MathF.Abs(d.Y) > 1e-5f) SetAngle(-2, Math.Clamp(r[0] + d.Y, -20f, 20f));
            if (dx != 0f) SetAngle(-5, (r[3] + dx * 0.006f) * 180f / MathF.PI);
        }
    }

    /// <summary>How far across the picture (pixels) a part's handle is from its joint's axis: what pulling it has to turn
    /// the joint with.</summary>
    double Lever(int i)
    {
        var p = _mech.Parts[i];
        var pivot = JointAt(i); var axis = Vector3.Normalize(Vector3.TransformNormal(p.Axis, _delta[p.Parent]));
        var h = Handle(i); var on = pivot + axis * Vector3.Dot(h - pivot, axis);
        if (Depth(on) < 0.3f || Depth(h) < 0.3f) return 0;
        Point a = Proj(h), b = Proj(on);
        return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }

    internal void CanvasHover(Point pt)
    {
        _gkHoverPt = pt;
        if (_mech == null || _pose == null || _delta == null || !_vOk || _pose.Length != _mech.Parts.Length) { _hoverPart = -1; _hoverTipPart = -1; return; }
        _hoverTipPart = TipPick(pt);
        (_hoverPart, _hoverJoint, _hoverRing, _hoverRingPhase) = PickAt(pt);
        if (_hoverTipPart > 0) _hoverPart = -1;
    }

    internal void CanvasUp() { GkBlockRelease(); _drag = -1; _orbit = false; _dragTwist = false; _dragRing = false; _dragLimb = false; _dragTip = false; _over.Clear(); SmoothTouched(); SubKeysFromDrag(); GkUp(); }

    /// <summary>GK on the game's physics: how far from the stage's middle its clip is played (the real copy's place).</summary>
    Vector3 GkShift => _gkOn && GkReal && _gkRealReady && GridNpc.RigLink.Gk is { } gv && gv.Id == _gkRealId ? gv.Offset : Vector3.Zero;

    internal void CanvasZoom(double notches)
    {
        if (!RigStageLook.OrbitCam && _vOk) { ViewDolly(notches); return; }   // (Orbit Cam off: the view moves forward and back, RigViewFly.cs)
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.12f, (float)notches), 0.3f, 6f);
    }

    internal void CanvasDrag(Point pt, Size s)
    {
        GkBlockMoved(pt);
        if (_orbit)
        {
            float dx = (float)(pt.X - _last.X), dy = (float)(pt.Y - _last.Y);
            // (a view rolled with Q / E: the drag taken as it goes on the screen, so the view turns the way the mouse moves)
            if (_roll != 0f) { float cr = MathF.Cos(_roll), sr = MathF.Sin(_roll); (dx, dy) = (dx * cr + dy * sr, dy * cr - dx * sr); }
            var was = _vCam; bool stay = !RigStageLook.OrbitCam && _vOk;   // (Orbit Cam off: the view turns where it stands, RigViewFly.cs)
            _yaw -= dx * 0.01f;
            _pitch = Math.Clamp(_pitch + dy * 0.01f, -1.5f, 1.5f);
            if (stay) ViewStay(was);
            _last = pt;
            return;
        }
        // (GK, R held: the mouse turns what is held instead of moving it: GkTurnBy)
        if (_gkDrag) { View(s); if (_vOk) { if (GridNpc.RigKeyDown(0x52)) GkTurnBy(_last, pt); else if (_gkRing) GkRingMove(_last, pt); else GkDragTo(pt); } _last = pt; return; }
        if (_drag < 0 || _mech == null || Clip == null || _pose == null || _delta == null || _pose.Length != _mech.Parts.Length || _drag >= _mech.Parts.Length) return;
        View(s);
        if (!_vOk) return;
        if (_drag == 0) { BodyDrag(_last, pt); _last = pt; return; }
        // (GK, a clip playing: the picture is the real copy, where the clip is played; the clip's own pose is that far back)
        var shift = GkShift;
        if (_dragRing) RingDrag(_drag, _last, pt);
        // (a hand's or foot's grab point: it follows the mouse (as grabbed); IK: its limb's joints turn after it, FK: its own)
        else if (_dragTip) SolveDrag(_drag, Unproj(new Point(pt.X - _tipOff.X, pt.Y - _tipOff.Y), MathF.Max(0.3f, Depth(TipAt(_drag)))) - shift, _ik, Omni && _mech.Parts[_drag].Kind == 0, _mech.Parts[_drag].Tip);
        // (IK, a limb's end grabbed on its joint: its handle follows the mouse (as grabbed), its limb's joints turning)
        else if (_dragLimb) SolveDrag(_drag, Unproj(new Point(pt.X - _limbOff.X, pt.Y - _limbOff.Y), MathF.Max(0.3f, Depth(Handle(_drag)))) - shift, true);
        // (Constraints off, Shift held: its handle goes with the mouse any way across the view, off its joint's axis too)
        else if (Omni && _mech.Parts[_drag].Kind == 0 && Lever3(_drag) > 0.05f) SolveDrag(_drag, Unproj(pt, MathF.Max(0.3f, Depth(Handle(_drag)))) - shift, _ik, true);
        else if (_dragTwist) TwistDrag(_drag, _last, pt);
        // (the handle follows the mouse at the depth it is at: across the view, not toward or away from it)
        else SolveDrag(_drag, Unproj(pt, MathF.Max(0.3f, Depth(Handle(_drag)))) - shift, _ik);
        _last = pt;
    }

    /// <summary>A part's handle brought toward a point (design space, in the editor's own pose) by turning its joint, or
    /// (IK) its limb's joints from it up to the body, each about its own axis; set at the time picked.</summary>
    void SolveDrag(int drag, Vector3 target, bool ik, bool omni = false, Vector3? eff = null, bool skipSelf = false)
    {
        var c = Clip;
        if (c == null || _mech == null || drag < 0 || drag >= _mech.Parts.Length) return;
        var grab = eff ?? _mech.Parts[drag].Grab;   // (the point pulled: its handle, or a hand's or foot's grab point)
        int at = KeyHere(c);
        var chain = new List<int> { drag };
        // (a hand or foot of a limb with DDK on leads its limb: its joints above it follow, whatever FK / IK says)
        if (!ik && !_mech.Machine && DdkLeads(drag)) ik = true;
        if (ik)
        {
            // (its own limb's joints only: pulling a hand turns its elbow and shoulder, not the waist its arm hangs from)
            // (a regular grid has no limbs: every joint above it, as before)
            string limb = _mech.Machine ? null : LimbOf(_mech.Parts[drag].Key);
            for (int p = _mech.Parts[drag].Parent; p > 0 && _mech.Parts[p].Posable && chain.Count < 6 && (limb == null || LimbOf(_mech.Parts[p].Key) == limb); p = _mech.Parts[p].Parent) chain.Add(p);
        }
        else if (GroupOf(_mech.Parts[drag].Key) is int grp && grp > 0)
        {
            // (its group: the joints above it that the player put in the same group turn with it, whatever limb they are)
            for (int p = _mech.Parts[drag].Parent; p > 0 && chain.Count < 8; p = _mech.Parts[p].Parent)
                if (_mech.Parts[p].Posable && GroupOf(_mech.Parts[p].Key) == grp) chain.Add(p);
        }
        // (its group's joints beyond its limb, and on the way to the C.O.M, turn too: what lies between rides along)
        if (!_mech.Machine) GroupWay(chain, drag);
        // (a rotor pushed with the wheel: the joints above it carry it, it isn't spun in its socket: CanvasPush)
        if (skipSelf) { if (chain.Count <= 1) return; chain.Remove(drag); }
        ik = ik || chain.Count > 1;
        var ang = new float[_mech.Parts.Length];
        for (int i = 0; i < ang.Length; i++) ang[i] = AngleOf(i);
        var before = (float[])ang.Clone();
        var root = RootNow();
        float dt = DragDt();
        // (omni: the part dragged swings about its joint any way, kept as its turn off the joint's axis; a free clip's)
        omni = omni && c.Free && _mech.Parts[drag].Kind == 0;
        var res = new Vector3[_mech.Parts.Length];
        for (int i = 0; i < res.Length; i++) res[i] = ResOf(i);
        Func<int, Vector3> resOf = i => res[i];
        float omniLeft = -1f;   // (how far it may still swing this time, by its drag speed; -1: no limit)
        for (int pass = 0; pass < (ik ? 6 : 1); pass++)
            foreach (int j in chain)
            {
                var pose = GridNpc.RigFk(_mech, i => ang[i], root, out var delta, resOf);
                var part = _mech.Parts[j];
                var pivot = Vector3.Transform(part.Pivot, delta[part.Parent]);
                var axis = Vector3.Normalize(Vector3.TransformNormal(part.Axis, delta[part.Parent]));
                var tip = Vector3.Transform(grab, pose[drag]);
                if (omni && j == drag)
                {
                    Vector3 a = tip - pivot, b = target - pivot;
                    if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) continue;
                    if (omniLeft < 0 && _rig.DragSpeed != null && _rig.DragSpeed.TryGetValue(part.Key, out float sv)) omniLeft = sv * dt / MathF.Max(0.25f, a.Length());
                    else if (omniLeft < 0) omniLeft = float.MaxValue;
                    a = Vector3.Normalize(a); b = Vector3.Normalize(b);
                    var sw = Vector3.Cross(a, b);
                    float sl = sw.Length(), swing = MathF.Min(MathF.Atan2(sl, Vector3.Dot(a, b)), omniLeft);
                    if (sl < 1e-6f || swing < 1e-4f) continue;
                    omniLeft -= swing;
                    var inParent = Vector3.TransformNormal(sw / sl, VMatrix.Invert(delta[part.Parent]));
                    if (inParent.LengthSquared() < 1e-8f) continue;
                    inParent = Vector3.Normalize(inParent);
                    // (which way round is nearer: tried, as the joints' own turns are)
                    var keepR = res[j]; float nearest = float.MaxValue; var bestR = keepR;
                    foreach (float sgn in new[] { 1f, -1f })
                    {
                        res[j] = GridNpc.RigResJoin(keepR, inParent, swing * sgn);
                        var p3 = GridNpc.RigFk(_mech, i => ang[i], root, out _, resOf);
                        float dist = (Vector3.Transform(grab, p3[drag]) - target).LengthSquared();
                        if (dist < nearest) { nearest = dist; bestR = res[j]; }
                    }
                    res[j] = bestR;
                    continue;
                }
                float turn;
                if (part.Kind == 1) turn = Vector3.Dot(target - tip, axis);   // (a piston: how far along its line the handle is from the point)
                else
                {
                    Vector3 v1 = tip - pivot, v2 = target - pivot;
                    v1 -= axis * Vector3.Dot(v1, axis); v2 -= axis * Vector3.Dot(v2, axis);
                    if (v1.LengthSquared() < 1e-6f || v2.LengthSquared() < 1e-6f) continue;
                    turn = MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(v1, v2)), Vector3.Dot(v1, v2));
                }
                if (MathF.Abs(turn) < 1e-4f) continue;
                // (which way the joint's angle turns it, tried: the one that brings the handle nearer is kept)
                float keep = ang[j], bestD = float.MaxValue, bestA = keep;
                foreach (float cand in new[] { keep + turn, keep - turn })
                {
                    ang[j] = Math.Clamp(cand, part.Min, part.Max);   // (inside its own limits)
                    var p2 = GridNpc.RigFk(_mech, i => ang[i], root, out _, resOf);
                    float dist = (Vector3.Transform(grab, p2[drag]) - target).LengthSquared();
                    if (dist < bestD) { bestD = dist; bestA = ang[j]; }
                }
                ang[j] = bestA;
            }
        // no faster than each joint's own drag speed (its handle's, m/s: the Block Options' slider)
        if (_rig.DragSpeed != null && _rig.DragSpeed.Count > 0)
        {
            var poseNow = GridNpc.RigFk(_mech, i => before[i], root, out var deltaNow, ResOf);
            var tipNow = Vector3.Transform(grab, poseNow[drag]);
            foreach (int j in chain)
            {
                var part = _mech.Parts[j];
                if (!_rig.DragSpeed.TryGetValue(part.Key, out float v)) continue;
                float most;
                if (part.Kind == 1) most = v * dt;
                else
                {
                    var pivot = Vector3.Transform(part.Pivot, deltaNow[part.Parent]);
                    most = v * dt / MathF.Max(0.25f, (tipNow - pivot).Length());
                }
                float d = part.Kind == 1 ? ang[j] - before[j] : WrapPi(ang[j] - before[j]);
                if (MathF.Abs(d) > most) ang[j] = before[j] + MathF.Sign(d) * most;
            }
        }
        foreach (int j in chain) PutHeld(c, at, _mech.Parts[j].Key, ang[j]);
        if (omni)
        {
            string key = _mech.Parts[drag].Key; var r = res[drag];
            PutHeld(c, at, key + GridNpc.RigRes[0], r.X); PutHeld(c, at, key + GridNpc.RigRes[1], r.Y); PutHeld(c, at, key + GridNpc.RigRes[2], r.Z);
        }
        Changed();
    }
    long _dragSolveAt;

    /// <summary>The time since the drag last moved a joint (s), for the joints' drag speeds.</summary>
    float DragDt()
    {
        long tick = Environment.TickCount64;
        float dt = Math.Clamp((tick - _dragSolveAt) / 1000f, 0.005f, 0.1f);
        _dragSolveAt = tick;
        return dt;
    }

    /// <summary>Constraints off and Shift held: a part dragged goes any way, not only about its joint's axis.</summary>
    bool Omni => FreeNow && GridNpc.RigKeyDown(0x10);

    /// <summary>How far a part's handle is from its joint (m).</summary>
    float Lever3(int i) => (Handle(i) - JointAt(i)).Length();

    /// <summary>
    /// Shift or Ctrl and the wheel: the part held is pushed away from the view or pulled toward it, a step a notch, while
    /// the mouse still drags it across. Constraints on, its joints follow as far as their own motion lets them; off, it
    /// swings that way freely. Only while it is held, and a rotor is never spun in its socket by it (Q / E turn it there):
    /// the joints above it carry it. False: not taken (the view zooms).
    /// </summary>
    internal bool CanvasPush(double notches)
    {
        if (notches == 0 || !(GridNpc.RigKeyDown(0x10) || GridNpc.RigKeyDown(0x11)) || _gkOn || _mech == null || Clip == null || !_vOk || _pose == null || _delta == null || _pose.Length != _mech.Parts.Length) return false;
        int i = _drag;
        if (i <= 0 || i >= _mech.Parts.Length || !_mech.Parts[i].Posable || _mech.Parts[i].Gone) return false;
        Vector3? eff = _dragTip ? _mech.Parts[i].Tip : null;
        var h = _dragTip ? TipAt(i) : Handle(i); var dir = h - _vCam;
        if (dir.LengthSquared() < 1e-6f) return true;
        dir = Vector3.Normalize(dir);
        float step = MathF.Max(0.05f, (h - JointAt(i)).Length() * 0.08f) * (float)Math.Clamp(notches, -4, 4);
        _playing = false; MarkPlay(); EndDemo();
        bool rotor = _mech.Parts[i].Rotor && _mech.Parts[i].Kind == 0;
        SolveDrag(i, h + dir * step, _ik || rotor, Omni && !rotor, eff, skipSelf: rotor);
        return true;
    }

    /// <summary>The group the player put a part in (0: none).</summary>
    int GroupOf(string key) => _rig.Groups != null && _rig.Groups.TryGetValue(key, out int g) ? g : 0;

    void GroupStep(string key, bool clear)
    {
        _rig.Groups ??= new();
        int g = clear ? 0 : GroupOf(key) > 0 ? GroupOf(key) : NextGroup();
        if (g == 0) _rig.Groups.Remove(key); else _rig.Groups[key] = g;
        _dirty = true; _dirtyAt = Environment.TickCount64; _listsSig = "";
        Say(g == 0 ? "In no group: dragged, only its own joint turns (FK)."
                   : $"{GroupName(g)}: dragging it turns the joints above it that are in {GroupName(g)} too.");
    }

    // ================= posing it in the world =================
    bool _world, _lmbWas, _hudFailed, _worldHold; int _grab = -1, _hover = -1; float _grabDist; long _holdSentAt;
    bool _hoverTip, _grabTip;   // (the handle under the crosshair / held is a hand's or foot's grab point: TipOn)
    long _cursorCheckAt; bool? _cursorTrust;
    TopLevel _top; Border _hud; TextBlock _hudText;
    readonly Dictionary<int, bool> _keys = new();

    [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);

    /// <summary>Is the mouse cursor on the screen (a menu or a screen of the game's is up)?</summary>
    static bool CursorShown()
    {
        try { var ci = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() }; return GetCursorInfo(ref ci) && (ci.Flags & 1) != 0 && ci.Cursor != IntPtr.Zero; }
        catch { return false; }
    }

    void EnterWorld()
    {
        // (clicked on its panel in the world: back to the editor, its terminal opened again on its tab)
        if (_world) { bool back = _worldHosted; LeaveWorld(null); if (back) RigUi.ReopenTerminal("Robotics/Rigging"); return; }
        if (_mech == null || !_mech.Live) { _status.Text = "Posing in the world needs the mech or robot itself in the world (not a saved design)."; return; }
        if (_mech.Flying) { _status.Text = "It is flying: land it to pose it."; return; }
        _world = true; RigUi.WorldOn = true; _grab = -1; _hover = -1; _keys.Clear(); _lmbWas = true; _cursorCheckAt = 0; _cursorTrust = null;
        RigStage.Wanted = null; Backdrop(false);
        _top = TopLevel.GetTopLevel(this);
        _worldFailed = false; System.Threading.Interlocked.Exchange(ref RigUi.WorldWheel, 0);
        Hud.Post($"Rig: left click grabs a limb; {RigHotkeys.Text("w_cursor")}: the cursor, for the panels; {RigHotkeys.Text("w_leave")} leaves", Hud.Kind.Info);
        ModLog.Write($"rig editor: posing '{_mechName}' in the world ({_state})");
        RigUi.CloseTerminal();
    }

    void LeaveWorld(string why)
    {
        if (!_world) return;
        _world = false; RigUi.WorldOn = false; RigUi.WorldPosing = false; RigUi.Gizmos = null; _grab = -1; _hover = -1;
        WorldCursorSet(false); WorldUnhost();
        HideHud();
        EndDemo(); FlushSave();
        if (_worldHold) { _worldHold = false; int held = _selId; Send(() => GridNpc.RigSetDemo(held, null)); }
        if (!ShownNow) { _lastSent = null; int id = _selId; Send(() => { GridNpc.RigSetEdit(id, null); GridNpc.RigSetDemo(id, null); }); }
        if (why != null) Hud.Post(why, Hud.Kind.Info);
        ModLog.Write($"rig editor: posing in the world ended{(why != null ? $" ({why})" : "")}");
    }

    bool Tap(int vk)
    {
        bool down = GridNpc.RigKeyDown(vk), was = _keys.TryGetValue(vk, out var w) && w;
        _keys[vk] = down;
        return down && !was;
    }

    static ColorSRGB Rgb(byte r, byte g, byte b, byte a = 255) => new(r, g, b, a);

    /// <summary>
    /// Posing in the world, each refresh: the handle under the crosshair, the left button's grab (the handle follows the
    /// crosshair at the distance it was grabbed at; Shift: its whole limb), the keys, and what is drawn on the mech.
    /// Keys: Up/Down turn the picked joint; Left/Right the key before/after (Shift: 0.05 s back/on); Insert a key here;
    /// Delete removes it; Home plays the state on the mech; Page Up/Down the state before/after; End leaves.
    /// </summary>
    void WorldTick(long now, bool shown)
    {
        var cam = RigUi.Cam; var m = _mech;
        if (m == null || !m.Live || !m.HasAt || cam == null || _pose == null || _delta == null || _pose.Length != m.Parts.Length)
        {
            RigUi.WorldPosing = false; RigUi.Gizmos = null; _grab = -1;
            return;
        }
        if ((cam.Pos - m.AtPos).Length() > 150) { LeaveWorld("Rig: too far from the mech"); return; }
        // is a screen of the game's up (its cursor out)? Whether the cursor's being shown can be told is looked at once,
        // a moment after the terminal closed (then it should be hidden)
        bool terminal = RigUi.TerminalOpen || (shown && !_worldHosted);
        if (_worldCursor) { if (terminal) { _worldCursor = false; RigUi.WorldCursor = false; } else RigCursor.On(); }   // (kept out: a screen of the game's that closed took it back)
        if (!terminal && _cursorTrust == null)
        {
            if (_cursorCheckAt == 0) _cursorCheckAt = now + 600;
            else if (now > _cursorCheckAt)
            {
                _cursorTrust = !CursorShown();
                ModLog.Write($"rig editor: in the world the mouse cursor reads as {(_cursorTrust.Value ? "hidden (menus that show it pause the posing)" : "shown (it can't tell menus apart: clicks always pose)")}");
            }
        }
        bool ui = terminal || _cursorTrust == null || (!_worldCursor && _cursorTrust == true && CursorShown());
        bool pose = !_worldCursor;   // (the cursor out for the panels: nothing is grabbed, the keys still work)
        // (the editor's panels, over the game's view; out of the way of a menu of the game's)
        WorldPanels(!_worldCursor && _cursorTrust == true && CursorShown());
        RigUi.WorldPosing = !ui && pose;
        // a dynamic state (no clip to hold a pose of): the mech is still kept standing where it is while it is looked over
        // and grabbed (its own idle stance, played in place)
        if (Clip == null && !_demo && !m.Machine)
        {
            if (!_worldHold || now - _holdSentAt > 700) { _worldHold = true; _holdSentAt = now; int id = _selId; Send(() => GridNpc.RigSetDemo(id, "idle")); }
        }
        else _worldHold = false;

        // the editor's pose in the world: as the mech's own last pose lies from it (its feet set on the ground, slid clear
        // of its NPC: the same move for every part)
        var x = VMatrix.Identity;
        if (Editing && m.Pose != null && m.Pose.Length == _pose.Length) x = VMatrix.Invert(_pose[0]) * m.Pose[0];
        var rot = m.AtRot; var origin = m.AtPos;
        x *= m.ToAt;   // (a regular grid's poses are in their own space: into its main grid's)
        Vector3D W(Vector3 p) => origin + (Vector3D)Vector3.Transform(Vector3.Transform(p, x), rot);
        Vector3 Dir(Vector3 d) => Vector3.Transform(Vector3.TransformNormal(d, x), rot);

        // the handle under the crosshair
        int n = m.Parts.Length;
        _hover = -1;
        if (!ui && !_demo && pose)
        {
            float best = 0.05f;
            for (int i = 0; i < n; i++)
            {
                if (!m.Parts[i].Posable || m.Parts[i].Gone) continue;
                var v = (Vector3)(W(Handle(i)) - cam.Pos);
                float along = Vector3.Dot(v, cam.Fwd);
                if (along >= 0.4f)
                {
                    float off = (v - cam.Fwd * along).Length() / along;
                    if (off < best) { best = off; _hover = i; _hoverTip = false; }
                }
                // (a hand's or foot's grab point at its far end: taken before a handle as near)
                if (!TipOn(i)) continue;
                var tv = (Vector3)(W(TipAt(i)) - cam.Pos);
                float tAlong = Vector3.Dot(tv, cam.Fwd);
                if (tAlong < 0.4f) continue;
                float tOff = (tv - cam.Fwd * tAlong).Length() / tAlong;
                if (tOff < best + 0.01f) { best = MathF.Min(best, tOff); _hover = i; _hoverTip = true; }
            }
        }

        if (!ui)
        {
            bool lmb = GridNpc.RigKeyDown(0x01);
            // (its hotkeys: RigHotkeys; the same ones as in the editor, and its own two: leaving, and the cursor)
            if (Hot("w_leave")) { LeaveWorld("Rig: posing in the world ended"); return; }
            if (Hot("w_cursor") || (_worldCursor && Tap(0x1B))) WorldCursorSet(!_worldCursor);
            EditKeys();
            // (Shift and the wheel: the limb held is pushed away or pulled nearer, as in the editor)
            int notches = System.Threading.Interlocked.Exchange(ref RigUi.WorldWheel, 0);
            if (_grab >= 0 && notches != 0) _grabDist = MathF.Max(0.4f, _grabDist + notches * MathF.Max(0.05f, _grabDist * 0.06f));
            if (pose && lmb && !_lmbWas && _hover >= 0 && GridNpc.RigKeyDown(0x11)) PickToggle(_hover);   // (Ctrl + left click: picked with the others, not grabbed)
            else if (pose && lmb && !_lmbWas && _hover >= 0)
            {
                _selPart = _hover; _listsSig = "";
                if (Clip == null && m.Machine)
                {
                    NewClip();
                    Hud.Post($"Rig: new clip '{_state}'; grab again", Hud.Kind.Info);
                }
                else if (Clip == null)
                {
                    MakeCustom(true);
                    Hud.Post($"Rig: '{_state.Replace('_', ' ')}' is your own clip now; grab again", Hud.Kind.Info);
                }
                else
                {
                    _grab = _hover; _grabTip = _hoverTip; EndDemo();
                    _grabDist = MathF.Max(0.4f, Vector3.Dot((Vector3)(W(_grabTip ? TipAt(_grab) : Handle(_grab)) - cam.Pos), cam.Fwd));
                }
            }
            if (!lmb || !pose) _grab = -1;
            _lmbWas = lmb;
            if (_grab >= 0 && Clip != null)
            {
                var targetW = cam.Pos + (Vector3D)(cam.Fwd * _grabDist);
                var own = Vector3.Transform((Vector3)(targetW - origin), Quaternion.Inverse(rot));
                // (as in the editor: FK or IK as its buttons say; Shift with Constraints off, any way off its joint's axis)
                SolveDrag(_grab, Vector3.Transform(own, VMatrix.Invert(x)), _ik, Omni && m.Parts[_grab].Kind == 0, _grabTip ? m.Parts[_grab].Tip : null);
            }
        }
        else { _grab = -1; _lmbWas = true; _keys.Clear(); }

        // what is drawn on the mech
        var lines = new List<(Vector3D, Vector3D, ColorSRGB, float)>();
        var texts = new List<(Vector3D, string, ColorSRGB, float)>();
        var clip = Clip;
        var upW = Vector3.Transform(Vector3.Up, rot);
        if (!_demo)
        {
            ColorSRGB[] kinds = { Rgb(150, 160, 175), Rgb(90, 200, 120), Rgb(240, 160, 70), Rgb(90, 160, 245), Rgb(160, 130, 190) };
            ColorSRGB white = Rgb(245, 248, 252), yellow = Rgb(255, 225, 90), red = Rgb(255, 70, 60), cyan = Rgb(90, 230, 240);
            for (int i = 0; i < n && lines.Count < 240; i++)
            {
                var p = m.Parts[i];
                if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= i) continue;
                var hw = W(Handle(i));
                var jw = W(Vector3.Transform(p.Pivot, _delta[p.Parent]));
                bool sel = i == _selPart, hov = i == _hover, held = i == _grab, clash = m.Clash.Contains(p.Key);
                var col = held || sel ? yellow : hov ? white : clash ? red : kinds[KindOf(i)];
                lines.Add((jw, hw, col, sel || hov ? 3f : 1.5f));
                float size = Math.Clamp(0.012f * (float)(hw - cam.Pos).Length(), 0.02f, 0.8f) * (sel || hov ? 1.8f : 1f);
                lines.Add((hw - (Vector3D)(cam.Right * size), hw + (Vector3D)(cam.Right * size), col, sel || hov ? 4f : 2.5f));
                lines.Add((hw - (Vector3D)(cam.Up * size), hw + (Vector3D)(cam.Up * size), col, sel || hov ? 4f : 2.5f));
                if (sel)
                {
                    var a = Dir(Vector3.Normalize(Vector3.TransformNormal(p.Axis, _delta[p.Parent])));
                    float len = MathF.Max(0.25f, size * 5f);
                    lines.Add((jw - (Vector3D)(a * len), jw + (Vector3D)(a * len), cyan, 2f));   // (its joint's axis)
                }
                // (a hand or foot: its own grab point at its far end, a small diamond)
                if (TipOn(i) && lines.Count < 232)
                {
                    var tw = W(TipAt(i));
                    bool tHot = (hov && _hoverTip) || (held && _grabTip);
                    var tc = tHot || sel ? yellow : white;
                    float ts = Math.Clamp(0.012f * (float)(tw - cam.Pos).Length(), 0.02f, 0.8f) * (tHot ? 1.8f : 1.1f);
                    Vector3D r = (Vector3D)(cam.Right * ts), u = (Vector3D)(cam.Up * ts);
                    lines.Add((tw + u, tw + r, tc, 2.5f)); lines.Add((tw + r, tw - u, tc, 2.5f));
                    lines.Add((tw - u, tw - r, tc, 2.5f)); lines.Add((tw - r, tw + u, tc, 2.5f));
                    lines.Add((jw, tw, col, 1f));
                }
                if (sel || hov)
                    texts.Add((hw + (Vector3D)(cam.Up * size * 2.5f), $"{Short(p.Label)}  {(p.Kind == 1 ? $"{AngleOf(i):0.00} m" : $"{AngleOf(i) * 180 / MathF.PI:0} deg")}{(p.Warn != null ? $"  ({p.Warn})" : "")}{(clash ? "  (runs into another part)" : "")}", col, 0.8f));
            }
            if (_grab >= 0 && _grab < n) lines.Add((W(_grabTip ? TipAt(_grab) : Handle(_grab)), cam.Pos + (Vector3D)(cam.Fwd * _grabDist), white, 1f));
        }
        string line = ClipLine(clip) + (_demo ? "  (playing on the mech)" : "");
        texts.Add((origin + (Vector3D)(upW * (m.Height + 0.9f)), line, Rgb(245, 248, 252), 1f));
        RigUi.Gizmos = new RigGizmos { Lines = lines.ToArray(), Texts = texts.ToArray() };

        string legend = (_worldCursor ? $"The cursor is out: click the panels.     {RigHotkeys.Text("w_cursor")} or Escape: back to posing     {RigHotkeys.Text("w_leave")}: leave\n"
                                      : $"Left click: grab the limb under the crosshair ({(_ik ? "IK: its whole limb moves" : "FK: one joint turns")}{(FreeNow ? "; Shift: any way" : "")})\n" +
                                        $"Held: {RigHotkeys.Text("roll_left")} / {RigHotkeys.Text("roll_right")} twist it, Shift + wheel pushes or pulls it     {RigHotkeys.Text("w_cursor")}: the cursor     {RigHotkeys.Text("w_leave")}: leave\n") +
                $"{RigHotkeys.Text("w_turn_up")} / {RigHotkeys.Text("w_turn_down")}: turn the picked joint     {RigHotkeys.Text("w_key_add")}: key here     {RigHotkeys.Text("w_key_remove")}: remove key\n" +
                $"{RigHotkeys.Text("w_key_prev")} / {RigHotkeys.Text("w_key_next")}: key before / after     {RigHotkeys.Text("w_nudge_back")}, {RigHotkeys.Text("w_nudge_on")}: move in time\n" +
                $"{RigHotkeys.Text("undo")}: undo     {RigHotkeys.Text("redo")}: redo     {RigHotkeys.Text("w_play")}: play on the mech     {RigHotkeys.Text("w_state_prev")} / {RigHotkeys.Text("w_state_next")}: state";
        // (its panels up: the legend lies with them, above the right-hand one)
        if (_worldHosted && !_worldFailed) { HideHud(); WorldLegend(legend); } else ShowHud(legend);
    }

    /// <summary>The keys' legend, over the game's view (the window's overlay layer; never clicked: the view behind it is
    /// the game's).</summary>
    void ShowHud(string text)
    {
        if (_hudFailed) return;
        try
        {
            if (_hud == null)
            {
                if (_top == null) return;
                var layer = OverlayLayer.GetOverlayLayer(_top);
                if (layer == null) { _hudFailed = true; ModLog.Write("rig editor: no overlay layer for its legend (the marks on the mech and the notices still show)"); return; }
                _hudText = new TextBlock { FontSize = 13, Foreground = _fg, TextWrapping = TextWrapping.NoWrap };
                _hud = new Border { Background = _hudBg, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6), Child = _hudText, IsHitTestVisible = false };
                Canvas.SetLeft(_hud, 24); Canvas.SetTop(_hud, 160);
                layer.Children.Add(_hud);
            }
            if (_hudText.Text != text) _hudText.Text = text;
            if (!_hud.IsVisible) _hud.IsVisible = true;
        }
        catch (Exception e) { _hudFailed = true; ModLog.Error("rig editor: its legend over the view", e); }
    }

    void HideHud()
    {
        try { if (_hud != null && _hud.IsVisible) _hud.IsVisible = false; } catch { }
    }
}
