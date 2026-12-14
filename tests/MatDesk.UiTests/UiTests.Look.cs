using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesk.Core.Business;
using MatDesk.Look;
using MatDesk.Tests;
using Xunit;

namespace MatDesk.UiTests;

/// <summary>
/// The calm look of 0.7 (src/Shared/Look): the cards of the start page stand on the page by a shadow - no line around them in light mode, the theme's hairline in dark mode -, the accent fills ONE
/// action of an area (the tile's "Verbinden"), the actions of the rows of "Meine Computer" are soft until their row holds the keyboard (or the pointer), and the page lies on the theme's background.
/// </summary>
public sealed partial class UiTests
{
    private static Color Resource(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var value) && value is Color colour ? colour : throw new Xunit.Sdk.XunitException($"{key} is missing");

    private static Color? FrameColour(Button button) =>
        (button.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Name == "Frame")?.Background as ISolidColorBrush)?.Color;

    [AvaloniaFact]
    public void The_start_page_has_cards_with_a_shadow_and_one_filled_action_per_area_in_light_and_dark()
    {
        using var data = new TestData();
        SampleData.Create();
        try
        {
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var window = Open(1360, 1100);
                var page = window.StartPage;
                LoadedComputers(window, 4);
                WaitFor(() => page.Sessions.ItemCount == 2, window);
                Settle(window);
                var dark = theme == Avalonia.Styling.ThemeVariant.Dark;

                // the page on the background, the tiles and the list on the surface, each with a shadow; a line only in dark mode, never in a tint
                Assert.Equal(Resource(page, "Mat.Bg.Color"), ((ISolidColorBrush)page.Background!).Color);
                foreach (var card in new[] { (Border)page.ControlTile, (Border)page.Share.Content! })
                {
                    Assert.Equal(Resource(card, "Mat.Surface.Color"), ((ISolidColorBrush)card.Background!).Color);
                    Assert.True(card.BoxShadow.Count > 0, "a card has a shadow");
                    Assert.Equal(dark ? 1 : 0, card.BorderThickness.Top);
                    if (dark)
                    {
                        Assert.Equal(Resource(card, "Mat.Border.Color"), ((ISolidColorBrush)card.BorderBrush!).Color);
                    }
                }

                // one filled action in the tile that connects; the rows' actions quiet (the second surface) at rest
                var accent = Resource(page, "Mat.Accent.Color");
                Assert.Equal(accent, FrameColour(page.ConnectButton));
                var connect = page.Computers.ConnectButtonOf(KasseId)!;
                Assert.Contains(DeskLook.RowAction, connect.Classes);
                Assert.Equal(Resource(page, "Mat.Surface2.Color"), FrameColour(connect));
                var filled = page.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && FrameColour(button) == accent).ToList();
                Assert.Single(filled);

                // the keyboard in a row: its action takes the accent (and only that one)
                // (the list may be drawn again by a load in between: the button of the row as it is now, and the look right after the focus moved)
                connect = page.Computers.ConnectButtonOf(KasseId)!;
                Assert.True(connect.Focus(Avalonia.Input.NavigationMethod.Tab));
                Assert.Equal(accent, FrameColour(connect));
                Assert.Equal(Resource(page, "Mat.Surface2.Color"), FrameColour(page.Computers.ConnectButtonOf(BueroId)!));

                // a click leaves the focus on the button but does not make it look chosen
                var clicked = page.Computers.ConnectButtonOf(BueroId)!;
                Assert.True(clicked.Focus(Avalonia.Input.NavigationMethod.Pointer));
                Assert.Equal(Resource(page, "Mat.Surface2.Color"), FrameColour(clicked));
                Assert.Equal(Resource(page, "Mat.Surface2.Color"), FrameColour(page.Computers.ConnectButtonOf(KasseId)!));
                Save(window, $"start-look-{theme}");
                window.Close();
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        }
    }
}
