using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MatDesk.Controls;

/// <summary>
/// Two parts in one line - the first at the left (it gets the room that is left), the second at the right end - as long as both fit side by side at their natural width; where the line is too narrow the
/// second goes under the first, at the left. The rows of the start page's tiles and the bar "Diesen Computer merken?" use it, so that a narrow window wraps instead of cutting something off.
/// With <see cref="Shorten"/> the second part has a short form (icons without their words): it is asked for where the long form does not fit, and the line wraps only when even the short one does not.
/// </summary>
public sealed class SplitRow : Panel
{
    private bool _oneLine = true;
    private bool _short;
    private double _longWidth;
    private double _longBefore;

    public SplitRow(Control left, Control right)
    {
        Children.Add(left);
        Children.Add(right);
    }

    /// <summary>The space between the two parts in one line.</summary>
    public double Gap { get; set; } = 12;

    /// <summary>The space between the lines when the second part goes under the first.</summary>
    public double LineGap { get; set; } = 6;

    /// <summary>
    /// Called with true when the second part in its long form does not fit beside the first, with false when it fits again. Both widths are the ones the line had when the long form was last shown:
    /// the owner may make the first part smaller in the short form too (SharePanel: a smaller ID), and judged by that smaller width the long form would seem to fit, come back, not fit and so on for
    /// ever - the endless layout of the share page on the macOS runner (12.12.2026). The owner switches the form; the call comes after the layout pass, never inside it.
    /// </summary>
    public Action<bool>? Shorten { get; set; }

    /// <summary>Whether both parts stand in one line now (tests).</summary>
    public bool IsOneLine => _oneLine;

    /// <summary>Whether the second part is asked to be short now (tests).</summary>
    public bool IsShort => _short;

    protected override Size MeasureOverride(Size availableSize)
    {
        var left = Children[0];
        var right = Children[1];
        right.Measure(Size.Infinity);
        left.Measure(Size.Infinity);
        var rightWidth = right.IsVisible ? right.DesiredSize.Width : 0;
        var gap = right.IsVisible && left.IsVisible ? Gap : 0;
        ChooseForm(availableSize.Width, left.DesiredSize.Width + gap, rightWidth);
        _oneLine = left.DesiredSize.Width + gap + rightWidth <= availableSize.Width;
        if (_oneLine)
        {
            if (!double.IsInfinity(availableSize.Width))
            {
                left.Measure(new Size(Math.Max(0, availableSize.Width - rightWidth - gap), availableSize.Height));
            }

            var width = double.IsInfinity(availableSize.Width) ? left.DesiredSize.Width + gap + rightWidth : availableSize.Width;
            return new Size(width, Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
        }

        left.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        right.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var lineGap = right.IsVisible && left.IsVisible ? LineGap : 0;
        return new Size(availableSize.Width, left.DesiredSize.Height + lineGap + right.DesiredSize.Height);
    }

    // The long form is measured while it is shown - both parts -; the short one is asked for where that does not fit, the long one again where it does. While the short form is shown, the first
    // part is taken at the larger of its width now and its width in the long form (it may have grown since, e.g. an ID that came; if it shrank, the short form may stay where the long one
    // would just fit again - never a loop).
    private void ChooseForm(double available, double before, double rightWidth)
    {
        if (Shorten is null || double.IsInfinity(available) || rightWidth <= 0)
        {
            return;
        }

        if (!_short)
        {
            _longWidth = rightWidth;
            _longBefore = before;
        }

        var wantShort = Math.Max(before, _longBefore) + _longWidth > available;
        if (wantShort == _short)
        {
            return;
        }

        _short = wantShort;
        var shorten = Shorten;
        Dispatcher.UIThread.Post(() => shorten(wantShort), DispatcherPriority.Render);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = Children[0];
        var right = Children[1];
        if (_oneLine)
        {
            var rightWidth = right.IsVisible ? right.DesiredSize.Width : 0;
            var gap = right.IsVisible && left.IsVisible ? Gap : 0;
            var height = finalSize.Height;
            left.Arrange(new Rect(0, (height - left.DesiredSize.Height) / 2, Math.Max(0, finalSize.Width - rightWidth - gap), left.DesiredSize.Height));
            right.Arrange(new Rect(finalSize.Width - rightWidth, (height - right.DesiredSize.Height) / 2, rightWidth, right.DesiredSize.Height));
            return finalSize;
        }

        left.Arrange(new Rect(0, 0, finalSize.Width, left.DesiredSize.Height));
        var top = left.DesiredSize.Height + (right.IsVisible && left.IsVisible ? LineGap : 0);
        right.Arrange(new Rect(0, top, Math.Min(finalSize.Width, right.DesiredSize.Width), right.DesiredSize.Height));
        return finalSize;
    }
}
