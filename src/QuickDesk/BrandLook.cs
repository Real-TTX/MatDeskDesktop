using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Mat.Remote.Contracts.Desk;
using MatDesktop;

namespace QuickDesk;

/// <summary>
/// Step 16: the accent of a design (one colour per mode, already checked for contrast by the server). MatDesktop's theme takes ONE accent at <see cref="MatTheme.Install"/>; QuickDesk
/// (which compiles MatDesktop's files in, unchanged) swaps the colour dictionary the theme installed for one made of a palette per mode - the same <see cref="MatPalette.For"/> and
/// <see cref="MatTheme.Colors"/> the theme uses - and sets Fluent's accent per mode. Every window uses the colours as dynamic resources, so a design that arrives after the window
/// is shown changes it at once; <see cref="Apply"/> with null goes back to MatDesk's accent.
/// </summary>
internal static class BrandLook
{
    /// <summary>The accents in force now (light, dark): MatDesk's when no design is applied.</summary>
    public static (string Light, string Dark) Current { get; private set; } = (App.Accent, App.Accent);

    public static void Apply(Application app, DeskBrandAccent? accent)
    {
        var light = DeskBrandText.Colour(accent?.Light) ?? App.Accent;
        var dark = DeskBrandText.Colour(accent?.Dark) ?? DeskBrandText.Colour(accent?.Light) ?? App.Accent;
        if (Current == (light, dark))
        {
            return;
        }

        var lightPalette = MatPalette.For(light, dark: false);
        var darkPalette = MatPalette.For(dark, dark: true);
        var dictionaries = app.Resources.MergedDictionaries;
        var index = -1;
        for (var i = 0; i < dictionaries.Count; i++)
        {
            if (dictionaries[i] is ResourceDictionary { ThemeDictionaries.Count: > 0 } candidate
                && candidate.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out var mode) && mode is IResourceDictionary colours && colours.ContainsKey("Mat.Accent"))
            {
                index = i;
                break;
            }
        }

        var replacement = MatTheme.Colors(lightPalette, darkPalette);
        if (index >= 0)
        {
            dictionaries[index] = replacement;
        }
        else
        {
            dictionaries.Add(replacement);
        }

        foreach (var fluent in app.Styles.OfType<FluentTheme>())
        {
            if (fluent.Palettes.TryGetValue(ThemeVariant.Light, out var lightFluent))
            {
                lightFluent.Accent = MatTheme.ToColor(lightPalette.Accent);
            }

            if (fluent.Palettes.TryGetValue(ThemeVariant.Dark, out var darkFluent))
            {
                darkFluent.Accent = MatTheme.ToColor(darkPalette.Accent);
            }
        }

        Current = (light, dark);
    }
}
