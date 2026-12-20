using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's top bar: its groups in order, each from a row of its own; a control that doesn't fit on its group's
/// last row goes at the end of the first row above with room for it, and only then onto a new row. Each row is as tall as
/// its tallest control. Hidden controls take no room.
/// </summary>
sealed class RigRows : Panel
{
    readonly List<int> _starts = new();   // the child each group begins at
    int[] _row = Array.Empty<int>(); double[] _x = Array.Empty<double>();
    readonly List<double> _rowW = new(), _rowH = new();

    /// <summary>A group of controls, from a new row.</summary>
    public void AddGroup(IEnumerable<Control> items)
    {
        _starts.Add(Children.Count);
        foreach (var c in items) Children.Add(c);
    }

    /// <summary>Each shown control's row and place along it, rows as wide as 'width'.</summary>
    void Place(double width)
    {
        int n = Children.Count;
        if (_row.Length != n) { _row = new int[n]; _x = new double[n]; }
        _rowW.Clear(); _rowH.Clear();
        int g = 0, cur = -1;
        for (int k = 0; k < n; k++)
        {
            while (g < _starts.Count && _starts[g] <= k) { g++; cur = -1; }   // (a group's first control: on a row of its own)
            _row[k] = -1;
            var c = Children[k];
            if (!c.IsVisible) continue;
            var d = c.DesiredSize;
            int r = -1;
            if (cur >= 0)
            {
                if (_rowW[cur] + d.Width <= width) r = cur;
                else for (int q = 0; q < _rowW.Count; q++) if (_rowW[q] + d.Width <= width) { r = q; break; }   // (room above)
            }
            if (r < 0) { r = _rowW.Count; _rowW.Add(0); _rowH.Add(0); cur = r; }   // (a new row: the group goes on from it)
            _row[k] = r; _x[k] = _rowW[r];
            _rowW[r] += d.Width;
            if (d.Height > _rowH[r]) _rowH[r] = d.Height;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var c in Children) c.Measure(any);
        bool open = double.IsInfinity(availableSize.Width);
        Place(open ? double.MaxValue : availableSize.Width);
        double h = 0, w = 0;
        for (int r = 0; r < _rowW.Count; r++) { h += _rowH[r]; w = Math.Max(w, _rowW[r]); }
        return new Size(open ? w : Math.Min(w, availableSize.Width), h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width);
        var top = new double[_rowH.Count];
        double y = 0;
        for (int r = 0; r < top.Length; r++) { top[r] = y; y += _rowH[r]; }
        for (int k = 0; k < Children.Count; k++)
        {
            int r = _row[k];
            if (r < 0) continue;
            var c = Children[k];
            c.Arrange(new Rect(_x[k], top[r], c.DesiredSize.Width, _rowH[r]));
        }
        return finalSize;
    }
}
