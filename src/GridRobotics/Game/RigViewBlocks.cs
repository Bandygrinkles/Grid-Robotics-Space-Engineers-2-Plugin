using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using Vector3I = Keen.VRage.Library.Mathematics.Vector3I;
using GkBlock = GridRobotics.Game.GridNpc.GkBlock;
using GkBlocksView = GridRobotics.Game.GridNpc.GkBlocksView;

namespace GridRobotics.Game;

/// <summary>
/// GK mode's blocks menu. Under the parts list: the shape's name between &lt; and &gt; (cycled through), clicked to build
/// with it (clicked again: back to taking hold of parts), Turn and Tip, Clear blocks. A left click on the picture puts the
/// shape where its outline shows (against the face of the floor or block under the mouse); a right click on a block takes
/// it away; a drag still turns the view. What is under the mouse is found on the floor's lattice (the server's
/// GridNpc.GkBlocksView), never the floor itself.
/// </summary>
sealed partial class RigView
{
    StackPanel _gkBlockBox; Border _gkShapeBtn; TextBlock _gkBlockSaid;
    int _gkShapeIx, _gkTurn, _gkTip; bool _gkPlacing;
    Point _gkHoverPt = new(-10000, -10000);
    int _gkPress; Point _gkPressAt; bool _gkPressMoved;   // 1 left, 2 right: a click that may put or take a block
    readonly Dictionary<(int, int, int), GkBlock> _gkCellMap = new(); int _gkMapVersion = -1;
    Pen _gkOkPen, _gkBadPen, _gkDelPen;
    static readonly string[] TipNames = { "up", "on its front", "upside down", "on its back", "on its left", "on its right" };

    Control BuildGkBlocks()
    {
        _gkShapeBtn = Btn("(none yet)", GkShapeClick);
        _gkBlockSaid = Txt("", 11, _dim, wrap: true);
        _gkBlockBox = new StackPanel { IsVisible = false };
        _gkBlockBox.Children.Add(Txt("BLOCKS", 14, bold: true, top: 10));
        _gkBlockBox.Children.Add(Row(Btn("<", () => GkShapeStep(-1)), _gkShapeBtn, Btn(">", () => GkShapeStep(1))));
        _gkBlockBox.Children.Add(Row(Btn("Turn", () => { _gkTurn = (_gkTurn + 1) % 4; }), Btn("Tip", () => { _gkTip = (_gkTip + 1) % 6; }), Btn("Clear blocks", GkBlocksClear)));
        _gkBlockBox.Children.Add(_gkBlockSaid);
        return _gkBlockBox;
    }

    GridNpc.GkShape[] GkShapes => GridNpc.RigLink.GkBlocks?.Shapes;

    void GkShapeStep(int d)
    {
        var shapes = GkShapes;
        if (shapes == null || shapes.Length == 0) return;
        _gkShapeIx = ((_gkShapeIx + d) % shapes.Length + shapes.Length) % shapes.Length;
    }

    void GkShapeClick()
    {
        var shapes = GkShapes;
        if (shapes == null || shapes.Length == 0) { Say("The shapes come with GK's real copy and its floor."); return; }
        _gkPlacing = !_gkPlacing;
        Say(_gkPlacing ? $"Building with the {shapes[Math.Clamp(_gkShapeIx, 0, shapes.Length - 1)].Name}: left click puts one where its outline shows; right click a block takes it away. Click the shape again to take hold of parts again."
                       : "Not building: a left click takes hold of a part again.");
    }

    void GkBlocksClear()
    {
        int id = _gkRealId;
        if (GridNpc.RigLink.GkBlocks is not { } v || v.Id != id || v.Blocks.Length == 0) { Say("No blocks on the floor."); return; }
        Send(() => GridNpc.GkBlocksClear(id));
        Say($"{v.Blocks.Length} block(s) taken off the floor (the floor stays).");
    }

    /// <summary>Each refresh (from GkLabels): shown in GK with a real copy that has a floor; its words.</summary>
    void GkBlocksLabels()
    {
        if (_gkBlockBox == null) return;
        bool show = _gkOn && GkReal && _mech != null && !_mech.Machine;
        if (_gkBlockBox.IsVisible != show) _gkBlockBox.IsVisible = show;
        if (!show) { _gkPlacing = false; _gkPress = 0; return; }
        var v = GridNpc.RigLink.GkBlocks;
        var shapes = v?.Shapes;
        bool ready = v != null && v.Id == _gkRealId && shapes != null && shapes.Length > 0;
        if (!ready) _gkPlacing = false;
        if (ready) _gkShapeIx = Math.Clamp(_gkShapeIx, 0, shapes.Length - 1);
        string name = ready ? shapes[_gkShapeIx].Name : "(no floor yet)";
        var t = (TextBlock)_gkShapeBtn.Child;
        if (t.Text != name) t.Text = name;
        var bg = _gkPlacing ? _btnOn : _btn;
        if (!ReferenceEquals(_gkShapeBtn.Background, bg)) _gkShapeBtn.Background = bg;
        string said = !ready ? "Its floor comes with the real copy."
            : _gkPlacing ? $"Building: left click puts one, right click takes one away. Turned {_gkTurn * 90} deg, {TipNames[_gkTip]}. {v.Blocks.Length} block(s)."
            : $"Click the shape to build with it ({_gkShapeIx + 1} of {shapes.Length}). Right click a block: it goes. {v.Blocks.Length} block(s); the floor stays.";
        if (_gkBlockSaid.Text != said) _gkBlockSaid.Text = said;
    }

    // ---------- what is under the mouse ----------
    bool GkOccupied(GkBlocksView v, int i, int j, int k, out GkBlock b)
    {
        b = null;
        if (j == 0 && i >= v.FloorI0 && i < v.FloorI1 && k >= v.FloorK0 && k < v.FloorK1) return true;
        return _gkCellMap.TryGetValue((i, j, k), out b);
    }

    /// <summary>The first cell of the floor or a block along the view's ray through a point of the picture, and the cell
    /// it was entered from (where a block put against that face goes).</summary>
    bool GkCellPick(Point pt, out (int I, int J, int K) hit, out (int I, int J, int K) from, out GkBlock block)
    {
        hit = from = default; block = null;
        var v = GridNpc.RigLink.GkBlocks;
        if (v == null || v.Id != _gkRealId || !_vOk || v.Cell <= 0.01f || pt.X < -1000) return false;
        if (_gkMapVersion != v.Version)
        {
            _gkCellMap.Clear();
            foreach (var b in v.Blocks)
                for (int x = b.Lo.X; x <= b.Hi.X; x++) for (int y = b.Lo.Y; y <= b.Hi.Y; y++) for (int z = b.Lo.Z; z <= b.Hi.Z; z++) _gkCellMap[(x, y, z)] = b;
            _gkMapVersion = v.Version;
        }
        var o = (_vCam - v.LatticeMin) / v.Cell;
        var d = Unproj(pt, 1f) - _vCam;
        if (d.LengthSquared() < 1e-8f) return false;
        d = Vector3.Normalize(d);
        int i = (int)MathF.Floor(o.X), j = (int)MathF.Floor(o.Y), k = (int)MathF.Floor(o.Z);
        int si = d.X > 0 ? 1 : -1, sj = d.Y > 0 ? 1 : -1, sk = d.Z > 0 ? 1 : -1;
        float cell = v.Cell;
        float dx = MathF.Abs(d.X) > 1e-6f ? cell / MathF.Abs(d.X) : float.MaxValue;
        float dy = MathF.Abs(d.Y) > 1e-6f ? cell / MathF.Abs(d.Y) : float.MaxValue;
        float dz = MathF.Abs(d.Z) > 1e-6f ? cell / MathF.Abs(d.Z) : float.MaxValue;
        float tx = MathF.Abs(d.X) > 1e-6f ? (d.X > 0 ? (i + 1 - o.X) : (o.X - i)) * dx : float.MaxValue;
        float ty = MathF.Abs(d.Y) > 1e-6f ? (d.Y > 0 ? (j + 1 - o.Y) : (o.Y - j)) * dy : float.MaxValue;
        float tz = MathF.Abs(d.Z) > 1e-6f ? (d.Z > 0 ? (k + 1 - o.Z) : (o.Z - k)) * dz : float.MaxValue;
        for (int step = 0; step < 600; step++)
        {
            var prev = (i, j, k);
            float t;
            if (tx <= ty && tx <= tz) { i += si; t = tx; tx += dx; }
            else if (ty <= tz) { j += sj; t = ty; ty += dy; }
            else { k += sk; t = tz; tz += dz; }
            if (t > 400f) return false;
            if (GkOccupied(v, i, j, k, out var b)) { hit = (i, j, k); from = prev; block = b; return true; }
        }
        return false;
    }

    /// <summary>Where the picked shape goes for a point of the picture: against the face the ray met, its cells away from
    /// that face (and on from that cell the other ways); ok: there is room.</summary>
    bool GkPlacement(Point pt, out GkBlock ghost, out bool ok)
    {
        ghost = null; ok = false;
        var v = GridNpc.RigLink.GkBlocks;
        var shapes = v?.Shapes;
        if (!_gkPlacing || shapes == null || shapes.Length == 0 || !GkCellPick(pt, out var hit, out var from, out _)) return false;
        int shape = Math.Clamp(_gkShapeIx, 0, shapes.Length - 1), orient = _gkTip * 4 + _gkTurn;
        var n = GridNpc.GkCells(shapes[shape], orient, v.CellN);
        int ni = from.I - hit.I, nj = from.J - hit.J, nk = from.K - hit.K;
        int mi = from.I - (ni < 0 ? n.X - 1 : 0), mj = from.J - (nj < 0 ? n.Y - 1 : 0), mk = from.K - (nk < 0 ? n.Z - 1 : 0);
        ghost = new GkBlock { I = mi, J = mj, K = mk, Shape = shape, Orient = orient, Lo = new Vector3I(mi, mj, mk), Hi = new Vector3I(mi + n.X - 1, mj + n.Y - 1, mk + n.Z - 1) };
        ok = true;
        for (int x = ghost.Lo.X; x <= ghost.Hi.X && ok; x++)
            for (int y = ghost.Lo.Y; y <= ghost.Hi.Y && ok; y++)
                for (int z = ghost.Lo.Z; z <= ghost.Hi.Z && ok; z++)
                    if (GkOccupied(v, x, y, z, out _)) ok = false;
        return true;
    }

    // ---------- clicks ----------
    /// <summary>A press on the picture in GK that may put a block (left, a shape picked) or take one (right, on a block):
    /// done at the release if the mouse hardly moved (a drag turns the view). True: it is one.</summary>
    bool GkBlockPress(Point pt, bool right)
    {
        if (!_gkOn || _gkBlockBox == null || !_gkBlockBox.IsVisible) return false;
        if (!right && !_gkPlacing) return false;
        if (!_gkFloor) { if (!right) { Say("The floor is off: turn it on (top bar) to build on it."); return true; } return false; }   // (its blocks are away with it)
        if (right && !(GkCellPick(pt, out _, out _, out var b) && b != null)) return false;
        _gkPress = right ? 2 : 1; _gkPressAt = pt; _gkPressMoved = false;
        return true;
    }

    void GkBlockMoved(Point pt)
    {
        if (_gkPress != 0 && (Math.Abs(pt.X - _gkPressAt.X) > 5 || Math.Abs(pt.Y - _gkPressAt.Y) > 5)) _gkPressMoved = true;
    }

    void GkBlockRelease()
    {
        int p = _gkPress; _gkPress = 0;
        if (p == 0 || _gkPressMoved) return;
        int id = _gkRealId;
        if (p == 1)
        {
            if (!GkPlacement(_gkPressAt, out var g, out bool ok)) { Say("Point at the floor or a block: the shape goes against it."); return; }
            if (!ok) { Say("No room there (the floor or another block is in the way)."); return; }
            int i = g.I, j = g.J, k = g.K, s = g.Shape, o = g.Orient;
            Send(() => GridNpc.GkBlockAdd(id, i, j, k, s, o));
            return;
        }
        if (GkCellPick(_gkPressAt, out var hit, out _, out var b) && b != null)
        {
            int i = hit.I, j = hit.J, k = hit.K;
            Send(() => GridNpc.GkBlockRemove(id, i, j, k));
        }
    }

    // ---------- the outline ----------
    /// <summary>Each picture: the shape's outline where a left click puts it (green, red with no room), and the block a
    /// right click would take away (orange).</summary>
    void GkBlocksDraw(DrawingContext c)
    {
        if (!_gkOn || _gkBlockBox == null || !_gkBlockBox.IsVisible || !_gkFloor) return;   // (the floor off: nothing of it drawn)
        var v = GridNpc.RigLink.GkBlocks;
        if (v == null || v.Id != _gkRealId) return;
        GkFloorDraw(c, v);   // (the floor itself: its edge and lines across it, so it shows where it is and how far it reaches)
        if (_gkHoverPt.X < -1000) return;
        _gkOkPen ??= new Pen(B(0xF0, 90, 230, 120), 1.8);
        _gkBadPen ??= new Pen(B(0xF0, 255, 90, 80), 1.8);
        _gkDelPen ??= new Pen(B(0xE0, 255, 170, 60), 1.4);
        if (GkCellPick(_gkHoverPt, out _, out _, out var under) && under != null) WireCells(c, v, under.Lo, under.Hi, _gkDelPen);
        if (_gkPlacing && GkPlacement(_gkHoverPt, out var ghost, out bool ok)) WireCells(c, v, ghost.Lo, ghost.Hi, ok ? _gkOkPen : _gkBadPen);
    }

    /// <summary>The real floor's top drawn in the picture: its edge, and a line every few cells across it (it was never
    /// drawn, only the generic square under a mech, which is no measure of the floor).</summary>
    void GkFloorDraw(DrawingContext c, GkBlocksView v)
    {
        if (!RigStageLook.BackOn || !_gkFloor || v.FloorI1 <= v.FloorI0 || v.FloorK1 <= v.FloorK0 || v.Cell <= 0.01f) return;   // (Background or Floor off: none)
        float y = v.LatticeMin.Y + v.Cell;   // (row 0's top: the editor's ground)
        Vector3 At(int i, int k) => new(v.LatticeMin.X + i * v.Cell, y, v.LatticeMin.Z + k * v.Cell);
        void Line(Vector3 a, Vector3 b) => GridLine(c, a, b, true);
        Line(At(v.FloorI0, v.FloorK0), At(v.FloorI1, v.FloorK0)); Line(At(v.FloorI1, v.FloorK0), At(v.FloorI1, v.FloorK1));
        Line(At(v.FloorI1, v.FloorK1), At(v.FloorI0, v.FloorK1)); Line(At(v.FloorI0, v.FloorK1), At(v.FloorI0, v.FloorK0));
        int step = Math.Max(4, ((v.FloorI1 - v.FloorI0) + 15) / 16);
        for (int i = v.FloorI0 + step; i < v.FloorI1; i += step) Line(At(i, v.FloorK0), At(i, v.FloorK1));
        for (int k = v.FloorK0 + step; k < v.FloorK1; k += step) Line(At(v.FloorI0, k), At(v.FloorI1, k));
    }

    void WireCells(DrawingContext c, GkBlocksView v, Vector3I lo, Vector3I hi, Pen pen)
    {
        var a = v.LatticeMin + new Vector3(lo.X, lo.Y, lo.Z) * v.Cell;
        var b = v.LatticeMin + new Vector3(hi.X + 1, hi.Y + 1, hi.Z + 1) * v.Cell;
        Span<Vector3> p = stackalloc Vector3[8];
        for (int n = 0; n < 8; n++) p[n] = new Vector3((n & 1) != 0 ? b.X : a.X, (n & 2) != 0 ? b.Y : a.Y, (n & 4) != 0 ? b.Z : a.Z);
        for (int n = 0; n < 8; n++) if (Depth(p[n]) < 0.3f) return;   // (partly behind the view)
        Span<Point> q = stackalloc Point[8];
        for (int n = 0; n < 8; n++) q[n] = Proj(p[n]);
        for (int n = 0; n < 8; n++)
            for (int bit = 1; bit < 8; bit <<= 1)
                if ((n & bit) == 0) c.DrawLine(pen, q[n], q[n | bit]);
    }
}
