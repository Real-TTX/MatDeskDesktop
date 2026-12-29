using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MatDesk.Core.Platform;
using MatDesk.Share;

namespace QuickDesk.Tests;

/// <summary>A Mac that may not show its screen yet: QuickDesk says so above the ID and leads to both permissions.</summary>
public sealed class QuickDeskMacAccessTests
{
    [AvaloniaFact]
    public void TheCardIsThereWhileSomethingIsMissing()
    {
        try
        {
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
                window.Render(QuickDeskWindowTests.Online(host));
                var card = QuickDeskWindowTests.Descendants(window).OfType<MacAccessCard>().Single();
                Assert.False(card.IsVisible);

                Say(new MacAccessState(false, false));
                Assert.True(card.IsVisible);
                Assert.Equal(["Bildschirm zeigen erlauben", "Maus und Tastatur erlauben"], card.Buttons.Select(AutomationProperties.GetName));
                QuickDeskWindowTests.Save(window, $"mac-missing-{theme}");

                Say(new MacAccessState(true, false));
                Assert.Equal(["Maus und Tastatur erlauben"], card.Buttons.Select(AutomationProperties.GetName));

                // both allowed, but only a new start sees the screen
                Say(new MacAccessState(true, true, NeedsRestart: true));
                Assert.True(card.IsVisible);
                Assert.Empty(card.Buttons);
                Assert.Contains(QuickDeskWindowTests.Descendants(card).OfType<TextBlock>(), text => text.Text == "Zum Schluss QuickDesk beenden und neu öffnen.");
                QuickDeskWindowTests.Save(window, $"mac-restart-{theme}");

                Say(new MacAccessState(true, true));
                Assert.False(card.IsVisible);
                window.Close();
                MacAccess.Set(null);
            }
        }
        finally
        {
            MacAccess.Set(null);
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        }
    }

    private static void Say(MacAccessState state)
    {
        MacAccess.Set(state);
        QuickDeskWindowTests.Settle();
    }
}
