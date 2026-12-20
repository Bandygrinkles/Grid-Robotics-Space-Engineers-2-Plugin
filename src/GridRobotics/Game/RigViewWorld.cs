using System;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using GridRobotics.Core;
using HarmonyLib;
using Keen.VRage.Core;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.EngineComponents;

namespace GridRobotics.Game;

// The editor's panels over the game's view while a mech is posed in the world: the one editor view itself is put on the
// window's overlay layer, its picture and live window hidden, so its four panels (the mechs and parts, the top bar, the
// states and clip, the angle bar) lie round the mech as they lie round the picture in the terminal. They show what the
// editor shows; to click them the mouse cursor is brought out with a key (RigCursor), and put away again to grab limbs
// under the crosshair.
sealed partial class RigView
{
    Panel _worldHost; bool _worldHosted, _worldFailed, _worldCursor, _worldSaid;
    Border _worldLegend; TextBlock _worldLegendText;
    IDisposable _colonyOff; long _colonyAskAt; bool _colonySaid;
    TextBlock _partsHint; int _worldRows = 22; long _worldRowsAt;
    // (over the game's view each panel is a card of its own: a little more solid, a thin edge, round corners)
    readonly IBrush _worldBg = B(0xF6, 12, 16, 22), _worldEdge = B(0xFF, 58, 74, 94);
    const double WorldGap = 8;

    void WorldLegend(string text)
    {
        if (_worldLegendText != null && _worldLegendText.Text != text) _worldLegendText.Text = text;
    }

    /// <summary>The keys' legend while posing in the world: a card of its own on the overlay layer, above the right-hand
    /// panel, its right edge on the panel's (never clicked). right, bottom: its edges' distances from the layer's.</summary>
    void WorldLegendPlace(Panel layer, double right, double bottom)
    {
        if (_worldLegend == null)
        {
            _worldLegendText = new TextBlock { FontSize = 12, Foreground = _fg, TextWrapping = TextWrapping.NoWrap };
            _worldLegend = new Border { Background = _worldBg, BorderBrush = _worldEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6),
                                        Child = _worldLegendText, IsHitTestVisible = false };
        }
        if (!ReferenceEquals(_worldLegend.Parent, layer)) { (_worldLegend.Parent as Panel)?.Children.Remove(_worldLegend); layer.Children.Add(_worldLegend); }
        if (Canvas.GetRight(_worldLegend) != right) Canvas.SetRight(_worldLegend, right);
        if (Canvas.GetBottom(_worldLegend) != bottom) Canvas.SetBottom(_worldLegend, bottom);
        if (!_worldLegend.IsVisible) _worldLegend.IsVisible = true;
    }

    /// <summary>The game's own "Colonization Progress" notice is hidden while the panels lie over the view: looked for in
    /// the window by its type's name, hidden over whatever the game binds to it, and given back as it was.</summary>
    void ColonyHide()
    {
        long now = Environment.TickCount64;
        if (_colonyOff != null || now < _colonyAskAt || _top == null) return;
        _colonyAskAt = now + 2000;
        try
        {
            var c = _top.GetVisualDescendants().FirstOrDefault(v => v.GetType().Name == "ColonizationNotificationView");
            if (c == null)
            {
                if (!_colonySaid) { _colonySaid = true; ModLog.Write("rig editor: the game's Colonization Progress notice isn't in its window now (looked for again while posing in the world)"); }
                return;
            }
            _colonyOff = c.SetValue(Visual.IsVisibleProperty, false, BindingPriority.Animation);
            ModLog.Write("rig editor: the game's Colonization Progress notice is hidden while posing in the world");
        }
        catch (Exception e) { _colonyAskAt = long.MaxValue; ModLog.Error("rig editor: hiding the game's Colonization Progress notice", e); }
    }

    void ColonyShow()
    {
        var off = _colonyOff; _colonyOff = null;
        try { off?.Dispose(); } catch (Exception e) { ModLog.Error("rig editor: showing the game's Colonization Progress notice again", e); }
    }

    /// <summary>Each refresh while posing in the world: the view on the overlay layer, as large as the window, once the
    /// terminal it was opened from has closed; hidden while another terminal, or a menu of the game's (screenUp), is up.</summary>
    void WorldPanels(bool screenUp)
    {
        if (_worldFailed) return;
        try
        {
            if (RigUi.TerminalOpen || (screenUp && _worldHosted))
            {
                if (_worldHosted && ReferenceEquals(Parent, _worldHost) && IsVisible) IsVisible = false;
                if (_worldLegend != null && _worldLegend.IsVisible) _worldLegend.IsVisible = false;
                return;
            }
            if (_top == null) return;
            var layer = _worldHost ?? OverlayLayer.GetOverlayLayer(_top);
            if (layer == null) { _worldFailed = true; ModLog.Write("rig editor: no overlay layer for its panels in the world (its marks on the mech and its keys still work)"); return; }
            if (!ReferenceEquals(Parent, layer))
            {
                // (out of the closed terminal's host, which only hid it)
                if (Parent is Panel old) old.Children.Remove(this);
                else if (Parent is ContentControl cc) cc.Content = null;
                else if (Parent is Decorator d) d.Child = null;
                if (Parent != null) { _worldFailed = true; ModLog.Write($"rig editor: its view couldn't be taken out of the terminal for its panels in the world (it is in a {Parent.GetType().Name})"); return; }
                CloseMenu(); if (_libPanel != null) CloseLibrary(); if (_blockPanel != null) CloseBlock(); CloseLimb(); CloseState(); CloseKey(); CloseGridList();
                WorldLayout(true);
                layer.Children.Add(this);
                _worldHost = layer; _worldHosted = true; _listsSig = "";
                if (!_worldSaid) { _worldSaid = true; ModLog.Write("rig editor: posing in the world, its panels lie over the game's view (the window's overlay layer)"); }
            }
            if (!IsVisible) IsVisible = true;
            ColonyHide();
            // (a little in from the window's edges, down to above the game's own hotbar; its top under the legend, which
            // lies above the right-hand panel)
            double w = layer.Bounds.Width, h = layer.Bounds.Height;
            if (w > 200 && h > 200)
            {
                double legendHigh = _worldLegend != null && _worldLegend.IsVisible ? _worldLegend.Bounds.Height : 0;
                double left = Math.Round(w * 0.012), top = Math.Max(Math.Round(h * 0.10), Math.Ceiling(legendHigh + 2 * WorldGap)), wide = Math.Round(w - 2 * left), high = Math.Max(200, Math.Round(h * 0.89) - top);
                if (Width != wide || Height != high || Canvas.GetTop(this) != top) { Width = wide; Height = high; Canvas.SetLeft(this, left); Canvas.SetTop(this, top); }
                WorldLegendPlace(layer, left, h - top + WorldGap);
                // The left panel ends above the game's own HUD in the lower left (its tool icons begin about three
                // quarters of the way down): as many of the parts' rows as fit, the list scrolling for the rest
                double room = Math.Round(h * 0.75) - top, tall = _leftBack.Bounds.Height;
                long tick = Environment.TickCount64;
                if (room > 100 && tall > 10 && tick - _worldRowsAt > 150)
                {
                    double rowTall = _partRows.Count > 0 && _partsPanel.Bounds.Height > 1 ? _partsPanel.Bounds.Height / _partRows.Count : 20;
                    int fit = _worldRows;
                    if (tall > room + 1) fit = Math.Max(5, _worldRows - (int)Math.Ceiling((tall - room) / rowTall));
                    else if (_worldRows < 22 && _partRows.Count >= _worldRows && room - tall > rowTall * 1.5) fit = Math.Min(22, _worldRows + (int)((room - tall) / rowTall) - 1);
                    if (fit != _worldRows) { _worldRows = fit; _worldRowsAt = tick; _listsSig = ""; }
                }
            }
        }
        catch (Exception e) { _worldFailed = true; ModLog.Error("rig editor: its panels over the game's view", e); }
    }

    /// <summary>The view as it lies over the game's view (its picture and live window gone, the middle clear: the mech
    /// itself is there; the side panels' tops level, the top bar in the middle, each a card of its own), or as it lies in the terminal.</summary>
    void WorldLayout(bool world)
    {
        _canvas.IsVisible = !world;
        if (world && _livePanel != null) _livePanel.IsVisible = false;
        if (!world && _worldLegend != null) _worldLegend.IsVisible = false;
        if (_partsHint != null) _partsHint.IsVisible = !world;   // (how the parts list is used: in the Hotkeys/Info tab too; its room is the list's here)
        _leftBack.VerticalAlignment = world ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        _rightBack.VerticalAlignment = world ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        _topBack.HorizontalAlignment = world ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        _lowBack.Margin = world ? new Thickness(WorldGap, 0) : default;
        foreach (var card in new[] { _leftBack, _topBack, _lowBack, _rightBack })
        {
            card.Background = world ? _worldBg : _bg;
            card.BorderBrush = world ? _worldEdge : null;
            card.BorderThickness = new Thickness(world ? 1 : 0);
            card.CornerRadius = new CornerRadius(world ? 6 : 0);
        }
        if (!world) { Width = double.NaN; Height = double.NaN; Canvas.SetLeft(this, 0); Canvas.SetTop(this, 0); IsVisible = true; }
    }

    /// <summary>Posing in the world is over: the view is off the overlay layer (a terminal's Robotics tab takes it as it
    /// did before), laid out for the terminal again.</summary>
    void WorldUnhost()
    {
        if (!_worldHosted) return;
        _worldHosted = false;
        try { if (_worldHost != null && ReferenceEquals(Parent, _worldHost)) _worldHost.Children.Remove(this); }
        catch (Exception e) { ModLog.Error("rig editor: taking its panels off the game's view", e); }
        try { WorldLayout(false); } catch (Exception e) { ModLog.Error("rig editor: its panels laid out for the terminal again", e); }
        ColonyShow();
        _listsSig = "";
    }

    /// <summary>The mouse cursor out for the panels (the view stands still, nothing is grabbed), or away again.</summary>
    void WorldCursorSet(bool on)
    {
        if (on == _worldCursor) return;
        if (on)
        {
            if (!_worldHosted) return;
            if (!RigCursor.On()) { Hud.Post("Rig: the mouse cursor can't be brought out here (see the log)", Hud.Kind.Info); return; }
            _worldCursor = true; RigUi.WorldCursor = true; _grab = -1;
        }
        else
        {
            _worldCursor = false; RigUi.WorldCursor = false;
            RigCursor.Off(RigUi.TerminalOpen);
        }
    }
}

/// <summary>
/// The mouse cursor brought out over the game's view with no screen of the game's up, so the editor's panels there can be
/// clicked. The game only hands the mouse to its UI while a screen that wants it is open (ScreenManager's
/// UpdateGlobalUIInputHandling switches the UI's own input context on and off, and has it take all input when a screen
/// says so; the cursor is shown by the window's ShowCursor): the same three things are done here as the game does them,
/// on the UI's own thread. While it is out the UI's context takes all input: the view doesn't turn, nothing in the hand
/// works, the engineer doesn't walk. Put away, the game's own reckoning is run again, so whatever screens are up then
/// have it as they would.
/// </summary>
static class RigCursor
{
    static bool _failed, _said; static InputContext _ctx; static object _screens; static MethodInfo _update;

    static IPlatformWindow Window => Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window;

    static bool Init()
    {
        if (_ctx != null) return true;
        if (_failed) return false;
        try
        {
            UIEngineComponent ui = null;
            try { ui = Singleton<VRageCore>.Instance.Engine.Single<UIEngineComponent>(); } catch { }
            if (ui == null)
            {
                // (as the game's own UI code reaches it)
                var app = AccessTools.Property(AccessTools.TypeByName("Keen.VRage.UI.AvaloniaInterface.Main.AvaloniaApp"), "Instance")?.GetValue(null);
                ui = app == null ? null : AccessTools.Property(app.GetType(), "InterfaceManager")?.GetValue(app) as UIEngineComponent;
            }
            if (ui == null) { _failed = true; ModLog.Write("rig editor: the game's UI engine component wasn't found (no cursor for its panels in the world; its keys still work)"); return false; }
            _ctx = AccessTools.Field(typeof(UIEngineComponent), "_uiInputContext")?.GetValue(ui) as InputContext;
            _screens = AccessTools.Property(typeof(UIEngineComponent), "ScreenManagerInternal")?.GetValue(ui);
            _update = _screens == null ? null : AccessTools.Method(_screens.GetType(), "UpdateGlobalUIInputHandling");
            if (_ctx == null) { _failed = true; ModLog.Write("rig editor: the game's UI input isn't as this build knows it (no cursor for its panels in the world; its keys still work)"); return false; }
            return true;
        }
        catch (Exception e) { _failed = true; ModLog.Error("rig editor: reaching the game's UI input", e); return false; }
    }

    /// <summary>UI thread, when it is brought out and each refresh while it is: the UI's input on and taking all input,
    /// the cursor shown (a screen of the game's that closed meanwhile switched them off again).</summary>
    internal static bool On()
    {
        if (!Init()) return false;
        try
        {
            if (!_ctx.IsActive) _ctx.Activate();
            if (!_ctx.CapturesAll) _ctx.SetCaptureAllInput(true);
            var w = Window;
            if (!w.ShowCursor) w.ShowCursor = true;
            if (!_said) { _said = true; ModLog.Write($"rig editor: the mouse cursor is out over the game's view for its panels (the game's UI input on and taking all input{(_update == null ? "; the game's own reckoning wasn't found: put away by hand" : "")})"); }
            return true;
        }
        catch (Exception e) { _failed = true; ModLog.Error("rig editor: bringing the mouse cursor out", e); return false; }
    }

    /// <summary>UI thread: put away. screenUp: a screen of the game's is open (the cursor stays the game's).</summary>
    internal static void Off(bool screenUp)
    {
        if (_ctx == null) return;
        try
        {
            if (_update != null) _update.Invoke(_screens, null);
            else { _ctx.SetCaptureAllInput(false); if (!screenUp) _ctx.Deactivate(); }
        }
        catch (Exception e)
        {
            ModLog.Error("rig editor: handing the UI's input back", e);
            try { _ctx.SetCaptureAllInput(false); if (!screenUp) _ctx.Deactivate(); } catch { }
        }
        try { if (!screenUp) Window.ShowCursor = false; } catch (Exception e) { ModLog.Error("rig editor: putting the mouse cursor away", e); }
    }
}

/// <summary>Posing a mech in the world with Shift held, the mouse wheel pushes the limb held away or pulls it nearer (as
/// in the editor): the hotbar doesn't step on those notches.</summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch]
static class RigWorldWheelPatch
{
    static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Keen.Game2.Client.UI.HUD.Toolbar.ToolbarScreenViewModel"), "SelectAdjacentTile");

    [HarmonyPriority(Priority.First)]
    static bool Prefix(float value)
    {
        if (!RigUi.WorldPosing || !GridNpc.RigKeyDown(0x10)) return true;
        System.Threading.Interlocked.Add(ref RigUi.WorldWheel, value > 0f ? 1 : -1);
        return false;
    }
}
