using Avalonia;
using Avalonia.Controls;

namespace ThixDesk.Controls;

/// <summary>
/// Two parts in one line - the first at the left (it gets the room that is left), the second at the right end - as long as both fit side by side at their natural width; where the line is too narrow the
/// second goes under the first, at the left. The rows of the start page's tiles and the bar "Diesen Computer merken?" use it, so that a narrow window wraps instead of cutting something off.
/// </summary>
public sealed class SplitRow : Panel
{
    private bool _oneLine = true;

    public SplitRow(Control left, Control right)
    {
        Children.Add(left);
        Children.Add(right);
    }

    /// <summary>The space between the two parts in one line.</summary>
    public double Gap { get; set; } = 12;

    /// <summary>The space between the lines when the second part goes under the first.</summary>
    public double LineGap { get; set; } = 6;

    /// <summary>Whether both parts stand in one line now (tests).</summary>
    public bool IsOneLine => _oneLine;

    protected override Size MeasureOverride(Size availableSize)
    {
        var left = Children[0];
        var right = Children[1];
        right.Measure(Size.Infinity);
        left.Measure(Size.Infinity);
        var rightWidth = right.IsVisible ? right.DesiredSize.Width : 0;
        var gap = right.IsVisible && left.IsVisible ? Gap : 0;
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
