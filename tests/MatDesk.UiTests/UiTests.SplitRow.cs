using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using MatDesk.Controls;

namespace MatDesk.UiTests;

/// <summary>
/// The row whose second part has a short form (SplitRow.Shorten) settles: its owner may make the first part smaller in the short form too (SharePanel: the ID 28 → 24 px), and judged by that smaller
/// width the long form seemed to fit, came back, did not fit and so on for ever - the share page laid itself out without end and the UI tests hung on the macOS runner (12.12.2026).
/// </summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void A_row_whose_first_part_shrinks_in_the_short_form_settles_in_the_short_form_and_goes_back_to_the_long_one_only_where_it_fits()
    {
        // The first part: 200 wide in the long form, 160 in the short one. The second: 120 wide in the long form, 40 in the short one. At 300 the long form never fits (200 + 120);
        // the short one does, and so would the long one next to the SHORT first part (160 + 120 = 280) - the band where the row went back and forth.
        var left = new Border { Width = 200, Height = 20 };
        var right = new Border { Width = 120, Height = 20 };
        var calls = new List<bool>();
        var row = new SplitRow(left, right) { Gap = 0 };
        row.Shorten = isShort =>
        {
            calls.Add(isShort);
            left.Width = isShort ? 160 : 200;
            right.Width = isShort ? 40 : 120;
        };
        var window = new Window { Width = 300, Height = 100, Content = row };
        window.Show();
        for (var round = 0; round < 20; round++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Assert.True(row.IsShort);
        Assert.Equal([true], calls);

        // Wide enough for the long form beside the long first part: it comes back, once.
        window.Width = 330;
        for (var round = 0; round < 20; round++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Assert.False(row.IsShort);
        Assert.Equal([true, false], calls);
        window.Close();
    }
}
