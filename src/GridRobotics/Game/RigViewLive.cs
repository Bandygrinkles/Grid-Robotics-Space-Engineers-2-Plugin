using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using RigBlockView = GridRobotics.Game.GridNpc.RigBlockView;
using RigSetting = GridRobotics.Game.GridNpc.RigSetting;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's live window and its joints' Block Options.
///
/// The live window: a second hologram of the grid on the editor's stage, small in the picture's top right corner, its
/// parts where the real one's are in the world this moment (RigStage's live copy). Over it: which one it is, and whether
/// this one has animations of its own (GridNpc.RigOwn) or its design's. "On mech: held" keeps the real one in the pose
/// being edited, as before; "free" lets it carry on (it plays what is saved so far), so the live window shows it doing so.
///
/// Block Options: the joint's hinge's, rotor's or piston's own settings (GridNpc.BlockView), each a slider or a switch,
/// set on the block itself (GridNpc.RigBlockSet). Its limits are the joint's range of motion in the editor from then on.
/// </summary>
sealed partial class RigView
{
    // ================= the live window =================
    bool _liveOn = true, _hold = true; string _rigName = "";
    Border _liveFrame, _liveBtn, _holdBtn, _ownBtn, _liveHead; TextBlock _liveText; StackPanel _livePanel;

    /// <summary>The live window's frame and its line of controls, over the picture's top right corner.</summary>
    Control BuildLive()
    {
        _liveText = new TextBlock { FontSize = 12, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
        _ownBtn = Btn("Unique Animations", ToggleUniqueList);
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Btn("<", () => CycleSame(-1))); head.Children.Add(Btn(">", () => CycleSame(1)));
        head.Children.Add(_liveText); head.Children.Add(_ownBtn);
        _liveHead = new Border { Background = _bg, CornerRadius = new CornerRadius(3), Padding = new Thickness(2), Child = head, HorizontalAlignment = HorizontalAlignment.Right };
        // (a right click sets it back)
        _liveFrame = new Border { Width = 260, Height = 240, BorderBrush = _fill, BorderThickness = new Thickness(1), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right };
        _liveFrame.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (e.GetCurrentPoint(_liveFrame).Properties.IsRightButtonPressed) { _liveYaw = 0; _livePitch = 0; return; }
            _liveDrag = true; _liveFrom = e.GetPosition(_liveFrame); e.Pointer.Capture(_liveFrame);
        };
        _liveFrame.PointerMoved += (_, e) =>
        {
            if (!_liveDrag) return;
            var at = e.GetPosition(_liveFrame);
            _liveYaw += (float)(at.X - _liveFrom.X) * 0.012f;
            _livePitch = Math.Clamp(_livePitch + (float)(at.Y - _liveFrom.Y) * 0.012f, -1.4f, 1.4f);
            _liveFrom = at;
        };
        _liveFrame.PointerReleased += (_, e) => { _liveDrag = false; try { e.Pointer.Capture(null); } catch { } };
        _livePanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 8, 0) };
        _livePanel.Children.Add(_liveHead); _livePanel.Children.Add(_liveFrame);
        Grid.SetRow(_livePanel, 1);
        return _livePanel;
    }

    float _liveYaw, _livePitch; bool _liveDrag; Point _liveFrom;
    /// <summary>The real one's parts as they are now, turned as the live window was dragged (about its own middle).</summary>
    Keen.VRage.Library.Mathematics.Matrix[] LiveTurned()
    {
        var src = _mech.Pose;
        if (MathF.Abs(_liveYaw) < 1e-4f && MathF.Abs(_livePitch) < 1e-4f) return src;
        var c = new Vector3(0, _mech.Height * 0.5f, 0);
        var right = _vRight.LengthSquared() > 0.5f ? Vector3.Normalize(_vRight) : Vector3.Right;
        var turn = Keen.VRage.Library.Mathematics.Matrix.CreateTranslation(-c) * Keen.VRage.Library.Mathematics.Matrix.CreateRotationY(_liveYaw)
                 * Keen.VRage.Library.Mathematics.Matrix.CreateFromAxisAngle(right, _livePitch) * Keen.VRage.Library.Mathematics.Matrix.CreateTranslation(c);
        var outM = new Keen.VRage.Library.Mathematics.Matrix[src.Length];
        for (int i = 0; i < src.Length; i++) outM[i] = src[i] * turn;
        return outM;
    }

    /// <summary>The live bodies of the same design as the one picked (the picked one among them).</summary>
    List<int> Same()
    {
        var list = new List<int>();
        var mechs = _snap?.Mechs;
        if (mechs == null || _selId <= 0) return list;
        string name = null, kind = null;
        foreach (var m in mechs) if (m.Id == _selId) { name = m.Name; kind = m.Kind; }
        if (name == null || kind == "regular grid") return list;
        foreach (var m in mechs) if (m.Id > 0 && m.Kind != "regular grid" && m.Name == name) list.Add(m.Id);
        return list;
    }

    void CycleSame(int step)
    {
        var same = Same();
        if (same.Count < 2) { Say(same.Count == 1 ? "This is the only one of its design in the world." : "It isn't in the world."); return; }
        int at = same.IndexOf(_selId);
        Select(same[((at < 0 ? 0 : at + step) % same.Count + same.Count) % same.Count]);
    }

    void ToggleOwn()
    {
        if (_mech == null || !_mech.Live || _mech.Machine || _selId <= 0) { Say(_mech != null && _mech.Machine ? "A regular grid's clips are always its own." : "This is a blueprint (a saved design): what you edit here is the blueprint's. BP off is for one that stands in the world."); return; }
        FlushSave();
        int id = _selId; bool own = _mech.Own == 0;
        Send(() => GridNpc.RigOwn(id, own));
    }

    /// <summary>Each refresh while the tab shows: the live window's size, words and buttons.</summary>
    void LiveLabels()
    {
        bool live = _mech != null && _mech.Live;
        bool shown = _liveOn && live && HoloUp;
        bool lp = _liveOn && live && !_worldHosted;   // (no live window over the game's view: the mech itself is there)
        if (_livePanel.IsVisible != lp) _livePanel.IsVisible = lp;
        if (_liveFrame.IsVisible != shown) _liveFrame.IsVisible = shown;
        // (a third of the picture's height)
        double h = Math.Clamp(_canvas.Bounds.Height * 0.32, 120, 420), w = h * 1.1;
        if (Math.Abs(_liveFrame.Height - h) > 1) { _liveFrame.Height = h; _liveFrame.Width = w; }
        string text = "";
        if (live)
        {
            var same = Same();
            int at = same.IndexOf(_selId);
            text = $"LIVE  ·  {_mechName}{(same.Count > 1 && at >= 0 ? $" ({at + 1} of {same.Count})" : "")}  ·  {_mech.State.Replace('_', ' ')}";
        }
        if (_liveText.Text != text) _liveText.Text = text;
        int uniques = _snap?.Mechs.Count(m => m.Id > 0 && (m.Kind.Contains("unique animations") || m.Kind.Contains("no blueprint"))) ?? 0;
        string ob = $"Unique Animations ({uniques})";
        var obg = _gridList != null && _gridListUnique ? _btnOn : _btn;
        if (((TextBlock)_ownBtn.Child).Text != ob) ((TextBlock)_ownBtn.Child).Text = ob;
        if (!ReferenceEquals(_ownBtn.Background, obg)) _ownBtn.Background = obg;
        // BP on: what is edited is its blueprint's (every one of that design plays it); off: this one's own
        bool canOwn = live && !_mech.Machine;
        string bp = !canOwn ? "BP: on" : _mech.Own > 0 ? $"BP: off (its own, {_mech.Own})" : "BP: on";
        if (((TextBlock)_bpToggle.Child).Text != bp) ((TextBlock)_bpToggle.Child).Text = bp;
        var bpg = canOwn && _mech.Own > 0 ? _warn : _btnOn;
        if (!ReferenceEquals(_bpToggle.Background, bpg)) _bpToggle.Background = bpg;
        if (_ownBtn.IsVisible != (live && !_mech.Machine)) _ownBtn.IsVisible = live && !_mech.Machine;
        // (their colour as they are each refresh, not only when their words change)
        string lb = _liveOn ? "Live window: on" : "Live window: off";
        if (((TextBlock)_liveBtn.Child).Text != lb) ((TextBlock)_liveBtn.Child).Text = lb;
        var lbg = _liveOn ? _btnOn : _btn;
        if (!ReferenceEquals(_liveBtn.Background, lbg)) _liveBtn.Background = lbg;
        string hb = _hold ? "In world: on" : "In world: off";
        if (((TextBlock)_holdBtn.Child).Text != hb) ((TextBlock)_holdBtn.Child).Text = hb;
        var hbg = _hold ? _btnOn : _btn;
        if (!ReferenceEquals(_holdBtn.Background, hbg)) _holdBtn.Background = hbg;
    }

    /// <summary>Where the live copy stands on the stage (from the picture's middle, pose space): far enough along the view
    /// through the live window's middle that it fits the window, and inside the stage's backdrop. False: none now.</summary>
    bool LivePlace(out Vector3 shift)
    {
        shift = default;
        if (!_liveOn || _mech == null || !_mech.Live || !_vOk || _mech.Pose == null || _pose == null || _mech.Pose.Length != _pose.Length) return false;
        Point? mid = null;
        try { if (_liveFrame.IsVisible || _livePanel.IsVisible) mid = _liveFrame.TranslatePoint(new Point(_liveFrame.Width * 0.5, _liveFrame.Height * 0.5), _canvas); } catch { }
        if (!mid.HasValue) return false;
        float open = MathF.Min((float)(_liveFrame.Height / _vH), _vAspect * (float)(_liveFrame.Width / _vW));
        float depth = MathF.Max(0.5f, _fit) * 0.5f * 1.25f / (_vTan * MathF.Max(0.02f, open));
        float room = RigStage.Shell * 0.85f - (_vCam - Centre).Length();   // (not through the backdrop)
        depth = MathF.Min(depth, MathF.Max(5f, room));
        shift = Unproj(mid.Value, depth) - Centre;
        return true;
    }

    // ================= a joint's Block Options =================
    int _blockPart = -1; Border _blockPanel; StackPanel _blockRows; TextBlock _blockHead, _blockNote; string _blockSig = "";
    readonly List<(RigSetting Setting, RigBar Bar, TextBlock Value, Border Toggle)> _blockCtl = new();
    readonly Dictionary<string, long> _blockTouched = new();

    /// <summary>A joint right-clicked (on the picture, or its row in the parts list): its menu.</summary>
    void JointMenu(int part, Control anchor, Point at)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        if (!_mech.Live) { Say("A saved design has no blocks in the world: its joints' block options are on one that is built."); return; }
        _selPart = part; _listsSig = "";
        Menu(anchor, at, ("Block Options", () => OpenBlock(part)));
    }

    void OpenBlock(int part)
    {
        if (_overlay == null || _mech == null) return;
        CloseBlock(); CloseLimb();   // (the Limb Menu lies in the same place)
        _blockPart = part; _blockSig = "";
        int id = _selId;
        Send(() => GridNpc.RigBlockAsk(id, part));
        _blockHead = Txt("BLOCK OPTIONS", 14, bold: true);
        _blockNote = Txt("", 11, _dim, wrap: true);
        _blockRows = new StackPanel();
        var box = new StackPanel { Width = 330 };
        box.Children.Add(_blockHead); box.Children.Add(_blockNote); box.Children.Add(_blockRows);
        box.Children.Add(Row(Btn("Close", CloseBlock)));
        _blockPanel = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = box };
        Canvas.SetLeft(_blockPanel, 332); Canvas.SetTop(_blockPanel, 96);   // (over the picture's left edge, beside the parts list)
        _overlay.Children.Add(_blockPanel);
    }

    void CloseBlock()
    {
        var p = _blockPanel;
        if (p == null) return;
        _blockPanel = null; _blockRows = null; _blockCtl.Clear(); _blockTouched.Clear(); _blockPart = -1;
        try { _overlay.Children.Remove(p); } catch { }
        int id = _selId;
        Send(() => GridNpc.RigBlockAsk(id, 0));
    }

    // ---- a setting's value typed (no text box of the game's theme: the keys are read as the editor's hotkeys are) ----
    string _typeId, _typeText = ""; RigSetting _typeSetting; RigBar _typeBar; TextBlock _typeValue; bool[] _typeWas; long _typeAt;
    static readonly (int Vk, char Ch)[] TypeKeys =
    {
        (0x30, '0'), (0x31, '1'), (0x32, '2'), (0x33, '3'), (0x34, '4'), (0x35, '5'), (0x36, '6'), (0x37, '7'), (0x38, '8'), (0x39, '9'),
        (0x60, '0'), (0x61, '1'), (0x62, '2'), (0x63, '3'), (0x64, '4'), (0x65, '5'), (0x66, '6'), (0x67, '7'), (0x68, '8'), (0x69, '9'),
        (0xBE, '.'), (0x6E, '.'), (0xBC, '.'), (0xBD, '-'), (0x6D, '-'),
    };

    void TypeBegin(RigSetting s, RigBar bar, TextBlock value)
    {
        TypeEnd();
        _typeId = s.Id; _typeSetting = s; _typeBar = bar; _typeValue = value; _typeText = ""; _typeAt = Environment.TickCount64;
        _typeWas = new bool[256];
        for (int vk = 8; vk < 255; vk++) _typeWas[vk] = GridNpc.RigKeyDown(vk);
        Say($"Type {s.Label.ToLowerInvariant()} ({s.Min.ToString(s.Format)} to {s.Max.ToString(s.Format)} {s.Unit}), then Enter. Right click it again to leave it.");
    }

    void TypeEnd()
    {
        if (_typeId == null) return;
        _typeId = null; _typeSetting = null; _typeBar = null; _typeValue = null;
        _blockSig = "";   // (its row says its value again)
    }

    /// <summary>Each refresh while a value is typed: the keys pressed since the last one.</summary>
    void TypeTick(long now)
    {
        if (_typeId == null || _typeId == NumId) return;   // (NumId: a value of the editor's own is being typed, RigViewType.cs)
        if (_blockPanel == null || now - _typeAt > 30000) { TypeEnd(); return; }
        bool Pressed(int vk) { bool down = GridNpc.RigKeyDown(vk), was = _typeWas[vk]; _typeWas[vk] = down; return down && !was; }
        foreach (var (vk, ch) in TypeKeys)
        {
            if (!Pressed(vk)) continue;
            if (ch == '-') { if (_typeText.Length == 0) _typeText = "-"; }
            else if (ch == '.') { if (!_typeText.Contains('.')) _typeText += "."; }
            else if (_typeText.Length < 12) _typeText += ch;
            _typeAt = now;
        }
        if (Pressed(0x08) && _typeText.Length > 0) { _typeText = _typeText[..^1]; _typeAt = now; }
        if (Pressed(0x1B)) { TypeEnd(); return; }
        if (Pressed(0x0D))
        {
            var s = _typeSetting; var bar = _typeBar;
            if (float.TryParse(_typeText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
            {
                float set = Math.Clamp(v, s.Min, s.Max);
                bar.Value = set; bar.InvalidateVisual();
                SetBlock(s, set);
                Say(set != v ? $"{s.Label}: {set.ToString(s.Format)} {s.Unit} (as far as it goes)." : $"{s.Label}: {set.ToString(s.Format)} {s.Unit}.");
            }
            else Say("That isn't a number: left as it was.");
            TypeEnd();
            return;
        }
        string text = $"{_typeText}_ {_typeSetting.Unit}   (Enter)";
        if (_typeValue.Text != text) { _typeValue.Text = text; _typeValue.Foreground = _fg; }
    }

    const string DragSpeedId = "#dragspeed";
    const float DragSpeedMax = 100f;   // (the speed a body's own motion can't break it under: GridNpc's safe speed)

    void SetBlock(RigSetting s, float value)
    {
        if (_blockPart <= 0) return;
        if (s.Id == DragSpeedId)
        {
            // (kept with its animations; at the most, no limit is kept)
            if (_mech == null || _blockPart >= _mech.Parts.Length) return;
            _rig.DragSpeed ??= new();
            string pk = _mech.Parts[_blockPart].Key;
            if (value >= DragSpeedMax - 0.05f) _rig.DragSpeed.Remove(pk); else _rig.DragSpeed[pk] = MathF.Max(0f, value);
            _dirty = true; _dirtyAt = Environment.TickCount64;
            return;
        }
        if (s.Id == "velocity") BlockVelSet(_blockPart, value);   // (it moves in the editor too: RigViewRec.cs)
        _blockTouched[s.Id] = Environment.TickCount64;
        int id = _selId, part = _blockPart; string what = s.Id;
        Send(() => GridNpc.RigBlockSet(id, part, what, value));
    }

    /// <summary>Each refresh while the tab shows: the open Block Options follow the block (its settings as they are; one
    /// being dragged isn't pulled back under the mouse).</summary>
    void BlockRefresh(long now)
    {
        TypeTick(now);
        if (_blockPanel == null) return;
        if (_mech == null || _blockPart <= 0 || _blockPart >= _mech.Parts.Length || !_mech.Live) { CloseBlock(); return; }
        var bv = _snap?.Block;
        if (bv == null || bv.Id != _selId || bv.Part != _blockPart) return;   // (not read yet)
        string head = $"BLOCK OPTIONS  ·  {bv.Name}{(bv.Kind.Length > 0 ? $" ({bv.Kind})" : "")}";
        if (_blockHead.Text != head) _blockHead.Text = head;
        string note = bv.Note ?? "";
        if (bv.HasAngle)
        {
            var part = _mech.Parts[_blockPart];
            float g = (bv.GRest + bv.GSign * AngleOf(_blockPart)) * 180f / MathF.PI;
            note = $"Its own angle now: {g:0} deg. Its limits are this joint's range of motion in the editor ({part.Min * 180 / MathF.PI:0} to {part.Max * 180 / MathF.PI:0} deg from how it stands)." + (note.Length > 0 ? " " + note : "");
        }
        else if (_mech.Machine && note.Length == 0) note = "The block's own settings. Its limits are the joint's range in the editor; its torque is what it moves with.";
        if (_blockNote.Text != note) _blockNote.Text = note;
        string sig = string.Join("|", bv.Settings.Select(s => $"{s.Id}:{s.Toggle}:{s.Min:0.###}:{s.Max:0.###}:{s.Unit}"));
        if (sig != _blockSig)
        {
            _blockSig = sig; _blockRows.Children.Clear(); _blockCtl.Clear();
            // the editor's own: how fast this joint may be dragged
            var settings = new List<RigSetting>(bv.Settings);
            if (_blockPart > 0 && _blockPart < _mech.Parts.Length)
            {
                string pk = _mech.Parts[_blockPart].Key;
                settings.Insert(0, new RigSetting { Id = DragSpeedId, Label = "Drag speed in the editor", Unit = "m/s", Min = 0f, Max = DragSpeedMax, Format = "0.#",
                                                    Value = _rig.DragSpeed != null && _rig.DragSpeed.TryGetValue(pk, out float ds) ? ds : DragSpeedMax });
            }
            foreach (var each in settings)
            {
                var s = each;
                if (s.Toggle)
                {
                    Border toggle = null;
                    toggle = Btn(s.Label, () => { bool on = ((TextBlock)toggle.Child).Text.EndsWith(": on", StringComparison.Ordinal); SetBlock(s, on ? 0f : 1f); ((TextBlock)toggle.Child).Text = $"{s.Label}: {(on ? "off" : "on")}"; toggle.Background = on ? _btn : _btnOn; });
                    _blockRows.Children.Add(Row(toggle));
                    _blockCtl.Add((s, null, null, toggle));
                    continue;
                }
                var label = new TextBlock { Text = s.Label, FontSize = 12, Foreground = _fg, Width = 150, VerticalAlignment = VerticalAlignment.Center };
                var value = new TextBlock { FontSize = 12, Foreground = _dim, VerticalAlignment = VerticalAlignment.Center };
                var bar = NewBar();
                bar.Min = s.Min; bar.Max = s.Max; bar.Value = s.Value;
                bar.Changed = v => { if (_typeId == s.Id) TypeEnd(); value.Text = $"{((float)v).ToString(s.Format)} {s.Unit}"; SetBlock(s, (float)v); };
                bar.RightClick = () => { if (_typeId == s.Id) TypeEnd(); else TypeBegin(s, bar, value); };
                bar.CtrlClick = bar.RightClick;   // (Ctrl + click types it too, as everywhere in the editor)
                _blockRows.Children.Add(Row(label, value));
                _blockRows.Children.Add(bar);
                _blockCtl.Add((s, bar, value, null));
            }
        }
        // their values as the block has them
        foreach (var (was, bar, value, toggle) in _blockCtl)
        {
            var s = bv.Settings.FirstOrDefault(x => x.Id == was.Id);
            if (s == null) continue;
            if (_blockTouched.TryGetValue(s.Id, out long at) && now - at < 600) continue;
            if (_typeId == s.Id) continue;   // (its value is being typed)
            if (toggle != null)
            {
                string t = $"{s.Label}: {(s.On ? "on" : "off")}";
                if (((TextBlock)toggle.Child).Text != t) { ((TextBlock)toggle.Child).Text = t; toggle.Background = s.On ? _btnOn : _btn; }
                continue;
            }
            string text = $"{s.Value.ToString(s.Format)} {s.Unit}";
            if (value.Text != text) value.Text = text;
            if (Math.Abs(bar.Value - s.Value) > 1e-4) { bar.Value = s.Value; bar.InvalidateVisual(); }
        }
    }
}
