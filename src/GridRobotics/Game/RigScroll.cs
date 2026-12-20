using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GridRobotics.Game;

/// <summary>
/// A column of a Robotics tab that keeps to the space it has: what is taller scrolls with the mouse wheel, with a note at
/// its foot while more is below. No ScrollViewer: the tabs scroll their own way, as the Info and Hotkeys pages do. Content
/// that fits is laid out as before.
/// </summary>
sealed class ScrollColumn : Panel
{
    readonly Control _content;
    readonly Border _more;
    double _scroll, _max;
    /// <summary>It scrolled (a menu opened over it is closed: it would stay where its row was).</summary>
    public event Action Scrolled;

    public ScrollColumn(Control content)
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;   // (the wheel anywhere on it, not only on its text)
        _content = content;
        Children.Add(content);
        _more = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 14, 22, 26)), CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 2),
            IsHitTestVisible = false, Opacity = 0,
            Child = new TextBlock { Text = "More below: mouse wheel", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(170, 190, 200)) },
        };
        Children.Add(_more);
        PointerWheelChanged += (_, e) =>
        {
            if (_max <= 0) return;   // (all of it shows: the wheel is left to what is under it)
            e.Handled = true;
            double was = _scroll;
            _scroll = Math.Clamp(_scroll - e.Delta.Y * 60, 0, _max);
            if (_scroll == was) return;
            InvalidateArrange();
            try { Scrolled?.Invoke(); } catch { }
        };
    }

    /// <summary>Back to its top (another mech or state picked).</summary>
    public void ToTop() { if (_scroll != 0) { _scroll = 0; InvalidateArrange(); } }

    protected override Size MeasureOverride(Size available)
    {
        _content.Measure(new Size(available.Width, double.PositiveInfinity));
        _more.Measure(available);
        var d = _content.DesiredSize;
        return new Size(double.IsInfinity(available.Width) ? d.Width : available.Width,
                        double.IsInfinity(available.Height) ? d.Height : Math.Min(d.Height, available.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double h = _content.DesiredSize.Height;
        _max = Math.Max(0, h - final.Height);
        _scroll = Math.Clamp(_scroll, 0, _max);
        // (content shorter than the column is laid out over all of it, as it was before: what it centres stays centred)
        _content.Arrange(new Rect(0, -_scroll, final.Width, Math.Max(h, final.Height)));
        // (shown and hidden by its opacity: no layout pass of its own)
        _more.Opacity = _scroll < _max - 1 ? 1 : 0;
        var m = _more.DesiredSize;
        _more.Arrange(new Rect(Math.Max(0, final.Width - m.Width - 4), Math.Max(0, final.Height - m.Height - 2), m.Width, m.Height));
        return final;
    }
}
