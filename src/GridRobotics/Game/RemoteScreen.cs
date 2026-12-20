using System;
using System.Collections.Concurrent;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.Render;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Vector3D = Keen.VRage.Library.Mathematics.Vector3D;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using GridRobotics.Core;
using GridRobotics.Render;

namespace GridRobotics.Game;

/// <summary>
/// The hand remotes' screens. While the Grid Warp Remote, the Mech Command Pad or the Grid Remote is in the hand, its own
/// screen shows a small panel (RemoteScreenUi): its title, a dropdown (the grids it can warp, the orders, the grids it can
/// pilot) and what its two shots do now. The panel lies on the tool's screen itself: each frame, when the game sets its
/// camera, the screen's corners on the tool (its model's numbers, forge_command_pad.py) are projected and the panel is laid
/// over them, skewed as the screen is seen. Alt held brings the mouse cursor out to click it (RigCursor, as the rig
/// editor's panels in the world). The first shot picks the target (a place, a mech, a grid), marked in the world; the
/// second confirms. Client side; the pad's and the Grid Remote's rounds are given back once both are fired (they cost
/// nothing), the Grid Warp Remote's are a Grid Warp Charge's two.
/// </summary>
static class RemoteScreen
{
    internal enum Tool { None, Pad, Warp, Remote, Teleport }

    /// <summary>What the screen shows (made on the game's thread, drawn on the UI's).</summary>
    internal sealed class Snap
    {
        public Tool Tool; public string Title = "", Head = "", Status = "", Sig = "";
        public (string Text, string Sub, bool Ok, object Key)[] Items = Array.Empty<(string, string, bool, object)>();
        public int Sel = -1;
    }

    internal static volatile Snap Now;          // (client) the screen's, or null: no remote in the hand
    internal static volatile Tool Held;
    internal static int Wheel;   // the wheel's notches turned while its panel is up (RemoteScreenWheelPatch), for its list
    internal static volatile bool Alt;           // (client) Alt held with a remote in the hand, in first person: its screen panel shows
    // (the panel's timer and frame callbacks stop)
    const double MarkSeconds = 20;               // s a first shot's pick waits for the second

    /// <summary>A first shot's pick: what it marked (a place to warp to, a mech's look, a grid to pilot), and when.</summary>
    internal sealed class Mark { public Tool Tool; public object Key; public string Name; public Vector3D From, At; public Vector3 Dir; public bool Hit; public double Time; }
    static volatile Mark _mark;
    static double _now;

    internal static Mark Pending(Tool t, object key = null)
    {
        var m = _mark;
        if (m == null || m.Tool != t || _now - m.Time > MarkSeconds) return null;
        if (key != null && !Equals(m.Key, key)) return null;
        return m;
    }

    /// <summary>The first shot: its target marked (where the holder looks: the first thing within reach, else that far).</summary>
    internal static Mark Arm(Tool t, object key, string name, float reach)
    {
        var from = World.CameraPos; var dir = World.CameraForward;
        var hit = World.Raycast(from + (Vector3D)(dir * 0.6f), dir * reach);
        var m = new Mark { Tool = t, Key = key, Name = name, From = from, Dir = dir, At = hit ?? from + (Vector3D)(dir * reach), Hit = hit.HasValue, Time = _now };
        _mark = m;
        return m;
    }

    internal static void Disarm() => _mark = null;

    static volatile Entity _gun;                 // (client) the remote in the hand: the visible tool (its world transform)

    /// <summary>The panel over the tool's screen, as fractions of the view's height from its middle (x right, y up) for its
    /// top-left, top-right and bottom-left corners; null: not seen (third person, behind the camera, none in the hand).</summary>
    internal static volatile float[] Quad;

    // the screen on the tool, in the model's space (forge_command_pad.py: PAD_AT, LEAN 35 deg, the screen's half size, its
    // face; Blender (x, y, z) is the game's (x, z, -y))
    static readonly Vector3 PadAt = new(0f, 0.136f, -0.006f);
    static readonly Vector3 PadU = new(1f, 0f, 0f);
    static readonly Vector3 PadV = new(0f, 0.81915f, -0.57358f);
    static readonly Vector3 PadN = new(0f, 0.57358f, 0.81915f);
    const float ScrLeft = -0.0545f, ScrRight = 0.0545f, ScrTop = 0.0385f, ScrBottom = -0.0245f, ScrFace = 0.0078f;
    static Vector3 ScreenPoint(float u, float v) => PadAt + PadU * u + PadV * v + PadN * ScrFace;
    static bool _quadSaid;

    /// <summary>Main thread, each frame as the game sets its camera: the tool's screen projected (Quad).</summary>
    internal static void OnCamera(in WorldTransform cam, float fov)
    {
        var g = _gun;
        if (!Alt) { if (Quad != null) Quad = null; return; }
        if (g == null || Held == Tool.None || !World.FirstPerson || fov < 0.05f) { Quad = null; return; }
        try
        {
            // the tool as it is drawn: on the player's right weapon pin as the first-person rig poses it (the tool
            // entity's own transform follows the third-person pose: a panel laid by it sat 4 deg turned, too tall and
            // too narrow on the tool's screen)
            var pin = PinNow();
            var wt = g.Data.GetWorldTransform();
            Vector3D ToWorld(Vector3 local) => pin.HasValue
                ? pin.Value.Owner.Position + (Vector3D)Vector3.Transform(Vector3.Transform(local, pin.Value.M), pin.Value.Owner.Orientation)
                : wt.Position + (Vector3D)Vector3.Transform(local, wt.Orientation);
            var inv = Quaternion.Inverse(cam.Orientation);
            float tan = MathF.Tan(fov * 0.5f);
            var q = new float[6];
            int k = 0;
            foreach (var (u, v) in new[] { (ScrLeft, ScrTop), (ScrRight, ScrTop), (ScrLeft, ScrBottom) })
            {
                var w = ToWorld(ScreenPoint(u, v));
                var c = Vector3.Transform((Vector3)(w - cam.Position), inv);   // (camera space: forward is -Z)
                if (c.Z > -0.01f) { Quad = null; return; }
                q[k++] = c.X / (-c.Z * tan); q[k++] = c.Y / (-c.Z * tan);
            }
            Quad = q;
            if (!_quadSaid)
            {
                _quadSaid = true;
                string by = pin.HasValue ? $"the first-person weapon pin ({(pin.Value.At - wt.Position).Length() * 100:0.0} cm from the tool entity)" : "the tool entity (no weapon pin found)";
                ModLog.Write($"remote screens: the tool's screen seen at ({q[0]:0.00}, {q[1]:0.00}) to ({q[2]:0.00}, {q[3]:0.00}) of the view's half height (fov {fov:0.00}), placed by {by}");
            }
        }
        catch { Quad = null; }
    }

    // the player's rig: its animator and the weapon pin's index in its skeleton
    static object _pinSkel; static int _pinIndex = -1; static bool _pinSaid;

    /// <summary>The right weapon pin (the held tool's frame) as posed now: its world position, its pose in the rig's model
    /// space, and the rig's owner's world transform; null: none.</summary>
    static (Vector3D At, Keen.VRage.Library.Mathematics.Matrix M, WorldTransform Owner)? PinNow()
    {
        var player = World.PlayerEntity;
        if (player == null || player.Components.IsDefault) return null;
        Keen.VRage.Animation.Client.Animator.IRiggedAnimator ra = null;
        foreach (var c in player.Components)
            if (c is Keen.VRage.Animation.Client.Animator.IRiggedAnimator r) { ra = r; if (r.GetType().Name.Contains("FirstPerson")) break; }
        if (ra?.Skeleton == null) return null;
        if (!ReferenceEquals(_pinSkel, ra.Skeleton))
        {
            _pinSkel = ra.Skeleton;
            var b = ra.Skeleton.TryGetBone("SE_RigR_Weapon_pin");
            _pinIndex = b.HasValue ? b.Value.Index : -1;
            if (!_pinSaid) { _pinSaid = true; ModLog.Write($"remote screens: the player's rig ({ra.GetType().Name}) {(_pinIndex >= 0 ? "has" : "has no")} a right weapon pin"); }
        }
        if (_pinIndex < 0) return null;
        var pose = ra.GetPose();
        if (pose.Length <= _pinIndex) return null;
        var m = pose.GetAbsolute(_pinIndex);
        var owner = (ra.GetType().GetProperty("Entity")?.GetValue(ra) as Entity) ?? player;
        var wt = owner.Data.GetWorldTransform();
        return (wt.Position + (Vector3D)Vector3.Transform(m.Translation, wt.Orientation), m, wt);
    }

    static Tool HeldNow()
    {
        try
        {
            var tool = World.PlayerEntity?.TryGet<ToolsComponent>()?.CurrentTool;
            _gun = tool;
            var g = tool?.GetComposition()?.Guid ?? Guid.Empty;
            if (g == Guid.Empty) return Tool.None;
            if (g == WarpRemote.ClientComposition || g == WarpRemote.ServerComposition) return Tool.Warp;
            if (g == CommandPad.ClientComposition || g == CommandPad.ServerComposition) return Tool.Pad;
            if (g == GridRemote.ClientComposition || g == GridRemote.ServerComposition) return Tool.Remote;
            if (g == TeleportPad.ClientComposition || g == TeleportPad.ServerComposition) return Tool.Teleport;
        }
        catch { }
        return Tool.None;
    }

    /// <summary>Client frame: which remote is in the hand, its screen's contents, the first shot's mark drawn.</summary>
    internal static void ClientTick(double now)
    {
        _now = now;
        var t = HeldNow();
        Held = t;
        var m = _mark;
        if (m != null && (now - m.Time > MarkSeconds || m.Tool != t))
        {
            _mark = null;
            if (m.Tool == t || t == Tool.None) RoboBrain.Notify($"{ToolName(m.Tool)}: the pick ran out (fire twice: pick, then confirm)", Hud.Kind.Info);
            m = null;
        }
        // (nothing drawn where it is marked)
        bool alt = t != Tool.None && World.FirstPerson && GridNpc.RigKeyDown(0x12);
        Alt = alt;
        // held up to the eyes while Alt is down: the remote's own aim-down-sights hold, so its screen is big enough to
        // read (in the hand it is about 240 by 140 pixels of a 2560 by 1440 view)
        Raise(alt && !RigUi.TerminalOpen && !RigUi.WorldPosing && !RigUi.EditorUp ? _gun : null);
        if (!alt) { Now = null; return; }
        var s = t switch { Tool.Warp => WarpRemote.Screen(), Tool.Pad => CommandPad.Screen(), Tool.Teleport => TeleportPad.Screen(), _ => GridRemote.Screen() };
        s.Tool = t;
        s.Status = m != null ? $"Shot 2 confirms: {m.Name}   (right click: cancel)" : s.Status;
        s.Sig = $"{t}|{s.Head}|{s.Sel}|{s.Status}|{string.Join(";", s.Items.Select(i => i.Text + i.Sub + i.Ok))}";
        var old = Now;
        Now = old != null && old.Sig == s.Sig ? old : s;
        if (!RemoteScreenUi.Running)
        {
            RemoteScreenUi.Running = true;
            try { Dispatcher.UIThread.Post(RemoteScreenUi.Wake); } catch (Exception e) { RemoteScreenUi.Running = false; ModLog.Error("remote screens: starting", e); }
        }
    }

    static string ToolName(Tool t) => t switch { Tool.Warp => "Grid Warp", Tool.Pad => "Pad", Tool.Remote => "Remote", Tool.Teleport => "Teleport Pad", _ => "" };

    static Entity _raised;
    static bool _raiseErr, _raiseSaid;

    /// <summary>The remote raised (its aim-down-sights hold) or lowered: only the one given is up.</summary>
    static void Raise(Entity tool)
    {
        if (ReferenceEquals(tool, _raised)) return;
        if (_raised != null) Aim(_raised, false);
        _raised = null;
        if (tool != null && Aim(tool, true)) _raised = tool;
    }

    static bool Aim(Entity tool, bool on)
    {
        try
        {
            var c = tool.TryGet<Keen.Game2.Client.WorldObjects.Tools.GunToolControllableComponent>();
            if (c == null) return false;
            var m = AccessTools.Method(c.GetType(), "RequestAimDownSights", new[] { typeof(bool) });
            if (m == null) { if (!_raiseErr) { _raiseErr = true; ModLog.Write("remote screens: the tool has no aim-down-sights request: not raised"); } return false; }
            m.Invoke(c, new object[] { on });
            if (on && !_raiseSaid) { _raiseSaid = true; ModLog.Write("remote screens: a remote is raised to the eyes while Alt is held (its aim-down-sights hold)"); }
            return true;
        }
        catch (Exception e) { if (!_raiseErr) { _raiseErr = true; ModLog.Error("remote screens: raising the remote", e); } return false; }
    }

    public static void Clear() { _mark = null; Now = null; Held = Tool.None; _gun = null; Quad = null; Alt = false; _raised = null; }
}

/// <summary>The renderer is given the camera (each frame): the remote's screen projected with it.</summary>
[Feature(Features.OrbitalApi + "|" + Features.GridNpcs + "|" + Features.RemoteControl)]
[HarmonyPatch(typeof(RenderSettings), nameof(RenderSettings.SetCameraParameters))]
static class RemoteScreenCameraPatch
{
    static void Postfix(WorldTransform cameraTransform, float fov)
    {
        try { RemoteScreen.OnCamera(in cameraTransform, fov); } catch { }
    }
}

/// <summary>While Alt is held with a remote (its panel up), the mouse wheel never steps the hotbar: its notches scroll the
/// panel's list instead. As RigWorldWheelPatch does for posing.</summary>
[Feature(Features.OrbitalApi + "|" + Features.GridNpcs + "|" + Features.RemoteControl)]
[HarmonyPatch]
static class RemoteScreenWheelPatch
{
    static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Keen.Game2.Client.UI.HUD.Toolbar.ToolbarScreenViewModel"), "SelectAdjacentTile");

    [HarmonyPriority(Priority.First)]
    static bool Prefix(float value)
    {
        if (!RemoteScreen.Alt || RemoteScreen.Held == RemoteScreen.Tool.None) return true;
        System.Threading.Interlocked.Add(ref RemoteScreen.Wheel, value > 0f ? 1 : -1);
        return false;
    }
}

/// <summary>
/// The pad's and the Grid Remote's rounds (server): each shot stops the gun (a round a click), and once both are fired
/// they are put back (they cost nothing: the two shots are the pick and the confirm).
/// </summary>
static class RemoteRounds
{
    internal static readonly ConcurrentQueue<Entity> Fired = new();

    internal static void ServerUpdate(Session server)
    {
        while (Fired.TryDequeue(out var e))
        {
            try
            {
                var gun = e.TryGet<GunToolComponent>();
                if (gun != null) gun.IsShooting = false;
                ref var d = ref e.Data.GetWritePtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>();
                if (!d.HasUnlimitedAmmo && d.Ammo <= 0) d.Ammo = 2;
            }
            catch (Exception ex) { ModLog.Error("remote rounds", ex); }
        }
    }
}

/// <summary>A pad's or Grid Remote's round fired (server): its gun stopped, its rounds put back once both are gone.</summary>
[Feature(Features.GridNpcs + "|" + Features.RemoteControl + "|" + Features.OrbitalApi)]
[HarmonyPatch(typeof(GunToolComponent), "AfterShoot")]
static class RemoteRoundsShotPatch
{
    static void Postfix(GunToolComponent __instance)
    {
        try
        {
            var g = __instance.Entity?.GetComposition()?.Guid;
            if (g == CommandPad.ServerComposition || g == GridRemote.ServerComposition || g == TeleportPad.ServerComposition) RemoteRounds.Fired.Enqueue(__instance.Entity);
        }
        catch { }
    }
}

/// <summary>
/// The remote's screen: a panel laid over the tool's own screen each frame (RemoteScreen.Quad, the window's overlay layer),
/// skewed to it, so it moves with the tool in the hand. Dark as a screen, its text and edge in the tool's glow; its dropdown
/// opened with the cursor out (Alt held), its list then in place of the status lines.
/// </summary>
sealed class RemoteScreenUi : Border
{
    static RemoteScreenUi _ui;
    static bool _failed, _said;
    internal static volatile bool Running;   // its timer runs (only while Alt is held with a remote)
    const double W = 380, H = 220;   // (its own size; the transform lays it on the tool's screen)

    static readonly IBrush Bg = B(0xF4, 4, 7, 10), Fg = B(0xFF, 222, 228, 235), Dim = B(0xFF, 140, 150, 162), Row = B(0xFF, 20, 26, 34), RowOn = B(0xFF, 40, 70, 96);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));
    static IBrush GlowOf(RemoteScreen.Tool t) => t switch
    {
        RemoteScreen.Tool.Warp => B(0xFF, 255, 70, 55), RemoteScreen.Tool.Pad or RemoteScreen.Tool.Teleport => B(0xFF, 110, 255, 60), _ => B(0xFF, 210, 232, 255),
    };

    // (its text large: the tool's screen is about 260 by 150 pixels on a 2560 by 1440 view, the panel 380 by 220 of its
    // own units laid on it, so a size of 24 here is about 16 pixels there.)
    readonly TextBlock _title = new() { FontSize = 21, FontWeight = FontWeight.Bold }, _head = new() { FontSize = 28, TextTrimming = TextTrimming.CharacterEllipsis },
        _status = new() { FontSize = 23, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis }, _hint = new() { FontSize = 12, IsVisible = false };
    readonly Avalonia.Controls.Shapes.Path _arrow;
    readonly Border _drop;
    readonly StackPanel _list = new();
    readonly ScrollViewer _listView;
    readonly MatrixTransform _place = new();
    readonly DispatcherTimer _timer;
    Panel _layer; TopLevel _top;
    RemoteScreen.Snap _shown;
    bool _open, _cursor, _frameAsked;

    /// <summary>UI thread, Alt pressed with a remote in the hand: the panel (made the first time) and its timer started.</summary>
    internal static void Wake()
    {
        if (_failed) return;
        try { _ui ??= new RemoteScreenUi(); if (!_ui._timer.IsEnabled) _ui._timer.Start(); _ui.Tick(); }
        catch (Exception e) { _failed = true; Running = false; ModLog.Error("remote screens: making the panel", e); }
    }

    RemoteScreenUi()
    {
        IsVisible = false;
        Width = W; Height = H; ClipToBounds = true;
        Background = Bg; BorderThickness = new Thickness(4); CornerRadius = new CornerRadius(4); Padding = new Thickness(12, 6);
        RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
        RenderTransform = _place;
        var col = new StackPanel();
        col.Children.Add(_title);
        var dropRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _arrow = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0,0 L22,0 L11,13 Z"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(_head, 0); Grid.SetColumn(_arrow, 1);
        _head.Foreground = Fg; _head.VerticalAlignment = VerticalAlignment.Center;
        dropRow.Children.Add(_head); dropRow.Children.Add(_arrow);
        _drop = new Border { Background = Row, BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 4), Margin = new Thickness(0, 4, 0, 0), MinHeight = 52, Child = dropRow };
        _drop.PointerPressed += (_, e) => { e.Handled = true; _open = !_open; Build(); };
        col.Children.Add(_drop);
        _listView = new ScrollViewer { Content = _list, MaxHeight = 122, Margin = new Thickness(0, 3, 0, 0), IsVisible = false };
        _listView.AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled = true, Avalonia.Interactivity.RoutingStrategies.Tunnel);   // (scrolled by the notches above only: never twice)
        col.Children.Add(_listView);
        _status.Margin = new Thickness(2, 10, 0, 0);
        col.Children.Add(_status);
        _hint.Foreground = Dim; _hint.Margin = new Thickness(0, 4, 0, 0);
        col.Children.Add(_hint);
        Child = col;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) =>
        {
            try { Tick(); }
            catch (Exception e) { _timer.Stop(); _failed = true; ModLog.Error("remote screens: the panel (off until the game restarts)", e); }
        });
    }

    static TopLevel Window()
    {
        var t = AccessTools.TypeByName("Keen.VRage.UI.AvaloniaInterface.AvaloniaApp");
        var app = t == null ? null : AccessTools.Field(t, "Instance")?.GetValue(null);
        return app == null ? null : AccessTools.Field(t, "MainWindow")?.GetValue(app) as TopLevel;
    }

    bool Wanted() => RemoteScreen.Alt && RemoteScreen.Now != null && RemoteScreen.Held != RemoteScreen.Tool.None && !RigUi.TerminalOpen && !RigUi.WorldPosing && !RigUi.EditorUp;

    void Tick()
    {
        var s = RemoteScreen.Now;
        if (!Wanted())
        {
            if (IsVisible) IsVisible = false;
            CursorOff();
            _open = false; System.Threading.Interlocked.Exchange(ref RemoteScreen.Wheel, 0);
            _timer.Stop(); Running = false;   // (nothing runs until Alt is held again)
            return;
        }
        if (_layer == null || !ReferenceEquals(Parent, _layer))
        {
            _top = Window();
            _layer = _top == null ? null : OverlayLayer.GetOverlayLayer(_top);
            if (_layer == null) { if (!_said) { _said = true; ModLog.Write("remote screens: no overlay layer in the game's window (the remotes work by their clicks and the HUD)"); } return; }
            (Parent as Panel)?.Children.Remove(this);
            _layer.Children.Add(this);
            Canvas.SetLeft(this, 0); Canvas.SetTop(this, 0);
            if (!_said) { _said = true; ModLog.Write("remote screens: a remote's panel lies on its own screen while one is in the hand (Alt: the cursor)"); }
        }
        Place();
        AskFrame();
        // (shown only while Alt is held: the cursor out for the dropdown)
        if (RigCursor.On()) _cursor = true;
        if (!ReferenceEquals(s, _shown)) { _shown = s; Build(); }
        ScrollList();
    }

    /// <summary>The wheel's notches since the last look: the open list scrolled a row a notch (when it is longer than its
    /// window); closed, they are dropped.</summary>
    void ScrollList()
    {
        int n = System.Threading.Interlocked.Exchange(ref RemoteScreen.Wheel, 0);
        if (n == 0 || !_open || !_listView.IsVisible) return;
        double max = Math.Max(0, _listView.Extent.Height - _listView.Viewport.Height);
        if (max <= 0) return;
        _listView.Offset = new Avalonia.Vector(0, Math.Clamp(_listView.Offset.Y - n * RowStep, 0, max));
    }
    const double RowStep = 41;   // (a row: 38 high, 3 apart)

    /// <summary>Each frame Avalonia draws while a remote is in the hand: laid on the tool's screen again.</summary>
    void AskFrame()
    {
        if (_frameAsked || _top == null) return;
        _frameAsked = true;
        _top.RequestAnimationFrame(_ =>
        {
            _frameAsked = false;
            try { if (Wanted()) { Place(); AskFrame(); } } catch { }
        });
    }

    /// <summary>The panel's transform: its corners on the tool's screen's (RemoteScreen.Quad), else hidden.</summary>
    void Place()
    {
        var q = RemoteScreen.Quad;
        double w = _layer?.Bounds.Width ?? 0, h = _layer?.Bounds.Height ?? 0;
        if (q == null || w < 100 || h < 100) { if (IsVisible) IsVisible = false; return; }
        Point P(int k) => new(w * 0.5 + q[k] * h * 0.5, h * 0.5 - q[k + 1] * h * 0.5);
        var tl = P(0); var tr = P(2); var bl = P(4);
        _place.Matrix = new Avalonia.Matrix((tr.X - tl.X) / W, (tr.Y - tl.Y) / W, (bl.X - tl.X) / H, (bl.Y - tl.Y) / H, tl.X, tl.Y);
        if (!IsVisible) IsVisible = true;
    }

    void CursorOff()
    {
        if (!_cursor) return;
        _cursor = false;
        RigCursor.Off(RigUi.TerminalOpen);
    }

    void Build()
    {
        var s = _shown;
        if (s == null) return;
        var glow = GlowOf(s.Tool);
        BorderBrush = glow; _drop.BorderBrush = glow; _arrow.Fill = glow;
        _title.Text = s.Title; _title.Foreground = glow;
        _head.Text = s.Head;
        _status.Text = s.Status; _status.Foreground = Fg;
        _hint.Text = _cursor ? "Click to pick; let go of Alt to aim again." : "Hold Alt: the cursor, for the list.";
        _drop.Background = _open ? RowOn : Row;
        _list.Children.Clear();
        _listView.IsVisible = _open;
        _status.IsVisible = !_open;
        if (!_open) return;
        if (s.Items.Length == 0) { _list.Children.Add(new TextBlock { Text = "Nothing to pick", FontSize = 24, Foreground = Dim, Margin = new Thickness(8, 4) }); return; }
        for (int i = 0; i < s.Items.Length; i++)
        {
            var it = s.Items[i];
            // (its name only)
            var cell = new TextBlock { Text = it.Text, FontSize = 24, Foreground = it.Ok ? Fg : Dim, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new Border { Background = i == s.Sel ? RowOn : Row, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 4), Margin = new Thickness(0, 3, 0, 0), MinHeight = 38, Child = cell };
            var key = it.Key; var tool = s.Tool;
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                try { Choose(tool, key); } catch (Exception ex) { ModLog.Error("remote screens: a pick", ex); }
                _open = false; Build();
            };
            _list.Children.Add(row);
        }
    }

    static void Choose(RemoteScreen.Tool t, object key)
    {
        RemoteScreen.Disarm();   // (another pick: the first shot again)
        switch (t)
        {
            case RemoteScreen.Tool.Warp: WarpRemote.Choose(key as Entity); break;
            case RemoteScreen.Tool.Pad: if (key is Humanoids.PadOrder o) CommandPad.Choose(o); break;
            case RemoteScreen.Tool.Remote: GridRemote.Choose(key as Entity); break;
            case RemoteScreen.Tool.Teleport: TeleportPad.Choose(key as Entity); break;
        }
    }
}
