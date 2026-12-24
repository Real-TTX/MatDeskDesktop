using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using MatDesktop;

namespace MatDesk.Look;

/// <summary>How far a surface stands above the page: a card of the page, a raised panel (a dialog, the bar of a session), a floating one (the full-screen bar, a menu).</summary>
public enum Lift
{
    Card,
    Raised,
    Floating,
}

/// <summary>
/// MatDesk's own layer over MatDesktop's look (linked into MatDesk and QuickDesk; MatDesktop itself stays the copy it is): calm surfaces instead of lines. Cards stand on the page by a soft shadow -
/// made from the theme's overlay colour, so light and dark each get theirs - and, in dark mode only, the theme's hairline; rows answer the pointer and the keyboard with the theme's second surface and
/// show their action in the accent only then; quiet and soft buttons without a line; small chips for an ID or a state; one type scale. Every colour is a resource of MatDesktop's theme.
/// </summary>
public static class DeskLook
{
    /// <summary>The class of a row that answers the pointer (a computer of the list, a server, a setting).</summary>
    public const string Row = "desk-row";

    /// <summary>The class of a row's action that is quiet at rest and takes the accent when its row is under the pointer or holds the keyboard.</summary>
    public const string RowAction = "desk-row-action";

    /// <summary>An action that ends something ("Trennen") in the soft tint of danger, filled under the pointer.</summary>
    public const string DangerButton = "Desk.Button.Danger";

    /// <summary>The surface of the bar of a session (in the title bar), per mode.</summary>
    public const string BarBrush = "Desk.Bar";

    /// <summary>The surface of the chosen tab in that bar, per mode.</summary>
    public const string TabBrush = "Desk.Tab";

    /// <summary>What is around the picture of the other computer.</summary>
    public const string StageBrush = "Desk.Stage";

    /// <summary>A button on the red bar of a session that comes in: the surface with the danger text, no line.</summary>
    public const string OnDangerButton = "Desk.Button.OnDanger";

    /// <summary>The class of a button that was given a look of its own (QuietTools leaves it as it is).</summary>
    public const string OwnLook = "desk-own-look";

    /// <summary>The class of a list whose entries stand as cards with a shadow (the servers, the profiles).</summary>
    public const string CardList = "desk-cards";

    /// <summary>A button on the surface without a line (a secondary action): the theme's second surface, the third under the pointer.</summary>
    public const string QuietButton = "Desk.Button.Quiet";

    /// <summary>A button in the soft tint of the accent (the secondary action that belongs to the accent, the action of a row at rest).</summary>
    public const string SoftButton = "Desk.Button.Soft";

    /// <summary>The type scale of MatDesk: the page title, a card title, a section title, the body, small words, the label over a value.</summary>
    public static class Type
    {
        public const double Page = 26;
        public const double Card = 16;
        public const double Section = 15;
        public const double Body = 14;
        public const double Small = 12.5;
        public const double Label = 11;
    }

    /// <summary>The corner of a card and of a panel that floats; the corner of a row inside a card.</summary>
    public const double CardRadius = 14;

    public const double RowRadius = 10;

    /// <summary>A card of an AXAML page (<c>Theme="{StaticResource Desk.Card}"</c>): the surface, the large corner, the shadow of a card.</summary>
    public const string CardTheme = "Desk.Card";

    /// <summary>Adds the styles, the shadows of both modes, the card and the two button looks to the app (after MatTheme.Install). Calling it again does nothing.</summary>
    public static void Install(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Resources.ContainsKey(QuietButton))
        {
            return;
        }

        // the shadows (and the hairline of dark mode) per mode, made from the theme's overlay colour of that mode
        var modes = new ResourceDictionary();
        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var dark = variant == ThemeVariant.Dark;
            var overlay = app.TryGetResource("Mat.Overlay.Color", variant, out var value) && value is Color colour ? colour : default;
            var mode = new ResourceDictionary { ["Desk.Line"] = new Thickness(dark ? 1 : 0) };
            foreach (var lift in Enum.GetValues<Lift>())
            {
                mode[ShadowKey(lift)] = ShadowOf(overlay, lift, dark);
            }

            // the one bar of a session as the browser's viewer has it: a cool grey with a breath of the accent, the chosen tab on a surface that stands out from it
            mode[StageBrush] = Brushes.Black;
            mode[BarBrush] = new SolidColorBrush(Mix(dark ? Color.FromRgb(14, 15, 18) : Color.FromRgb(238, 240, 243), ColourOf("Mat.Accent", variant), dark ? 0.07 : 0.06));
            mode[TabBrush] = new SolidColorBrush(ColourOf(dark ? "Mat.Surface3" : "Mat.Surface", variant));
            modes.ThemeDictionaries[variant] = mode;
        }

        app.Resources.MergedDictionaries.Add(modes);
        foreach (var (name, path) in Icons)
        {
            app.Resources["MatIcon." + name] = Geometry.Parse(path);
        }

        var basic = app.TryGetResource(typeof(Button), null, out var found) && found is ControlTheme theme ? theme : throw new InvalidOperationException("DeskLook.Install comes after MatTheme.Install (the button theme of MatDesktop is missing).");
        app.Resources[QuietButton] = ButtonTheme(basic, "Mat.Surface2", "Mat.Text", "Mat.Surface3");
        app.Resources[SoftButton] = ButtonTheme(basic, "Mat.AccentSoft", "Mat.AccentText", "Mat.AccentSoftStrong");
        app.Resources[DangerButton] = ButtonTheme(basic, "Mat.DangerBg", "Mat.DangerText", "Mat.Danger", "Mat.OnDanger");
        app.Resources[OnDangerButton] = ButtonTheme(basic, "Mat.Surface", "Mat.DangerText", "Mat.Surface2");
        var card = new ControlTheme(typeof(Border));
        card.Setters.Add(new Setter(Border.BackgroundProperty, Resource("Mat.Surface")));
        card.Setters.Add(new Setter(Border.BorderBrushProperty, Resource("Mat.Border")));
        card.Setters.Add(new Setter(Border.BorderThicknessProperty, Resource("Desk.Line")));
        card.Setters.Add(new Setter(Border.BoxShadowProperty, Resource(ShadowKey(Lift.Card))));
        card.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(CardRadius)));
        card.Setters.Add(new Setter(Decorator.PaddingProperty, new Thickness(20)));
        app.Resources[CardTheme] = card;
        app.Styles.Add(RowStyles());
    }

    // The icons of a session's bar that MatDesktop's sprite does not have: the same as in the browser's viewer (24 x 24, a line of 2).
    private static readonly (string Name, string Path)[] Icons =
    [
        ("desk-fullscreen", "M4,9 V4 H9 M20,9 V4 H15 M4,15 V20 H9 M20,15 V20 H15"),
        ("desk-fullscreen-exit", "M9,4 V9 H4 M15,4 V9 H20 M9,20 V15 H4 M15,20 V15 H20"),
        ("desk-leave", "M3,12 H15 M11,8 L15,12 L11,16 M20,4 V20"),
        ("desk-monitors", "M8,9 H21 V18 H8 Z M12,21 H17 M16,9 V4 H3 V13 H8"),
    ];

    private static Color ColourOf(string key, ThemeVariant variant) => Application.Current!.TryGetResource(key, variant, out var value) ? value switch
    {
        ISolidColorBrush brush => brush.Color,
        Color colour => colour,
        _ => default,
    } : default;

    private static Color Mix(Color ground, Color colour, double share)
    {
        byte Part(byte from, byte to) => (byte)Math.Round(from + (to - from) * share);
        return Color.FromRgb(Part(ground.R, colour.R), Part(ground.G, colour.G), Part(ground.B, colour.B));
    }

    /// <summary>The resource key of the shadow of a lift (one per mode).</summary>
    public static string ShadowKey(Lift lift) => $"Desk.Shadow.{lift}";

    // A button without a line: its surface, its text and the surface under the pointer (and pressed).
    private static ControlTheme ButtonTheme(ControlTheme? basedOn, string background, string foreground, string hover, string? hoverText = null)
    {
        var theme = new ControlTheme(typeof(Button)) { BasedOn = basedOn };
        theme.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Resource(background)));
        theme.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, Resource(foreground)));
        theme.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        theme.Setters.Add(new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)));
        foreach (var state in new[] { ":pointerover", ":pressed" })
        {
            var style = new Style(selector => selector.Nesting().Class(state).Template().OfType<Border>().Name("Frame"));
            style.Setters.Add(new Setter(Border.BackgroundProperty, Resource(hover)));
            if (hoverText is not null)
            {
                var text = new Style(selector => selector.Nesting().Class(state));
                text.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, Resource(hoverText)));
                theme.Children.Add(text);
            }

            theme.Children.Add(style);
        }

        return theme;
    }

    private static Styles RowStyles()
    {
        var styles = new Styles();
        // a row: the card's surface at rest, the second surface under the pointer and while the keyboard is in it
        styles.Add(Style(selector => selector.OfType<Border>().Class(Row), (Border.BackgroundProperty, Resource("Mat.Surface")), (Border.CornerRadiusProperty, new CornerRadius(RowRadius))));
        styles.Add(Style(selector => selector.OfType<Border>().Class(Row).Class(":pointerover"), (Border.BackgroundProperty, Resource("Mat.Surface2"))));
        styles.Add(Style(selector => selector.OfType<Border>().Class(Row).Class(":focus-within"), (Border.BackgroundProperty, Resource("Mat.Surface2"))));

        // the action of a row: quiet at rest, the accent where the row is under the pointer or the keyboard is on it (Tab, arrows) - one filled button at a time on the page; a click
        // leaves the focus on the button without making it look chosen
        foreach (var state in new[] { ":pointerover" })
        {
            styles.Add(Style(selector => selector.OfType<Border>().Class(Row).Class(state).Descendant().OfType<Button>().Class(RowAction),
                (TemplatedControl.ForegroundProperty, Resource("Mat.OnAccent"))));
            styles.Add(Style(selector => selector.OfType<Border>().Class(Row).Class(state).Descendant().OfType<Button>().Class(RowAction).Template().OfType<Border>().Name("Frame"),
                (Border.BackgroundProperty, Resource("Mat.Accent"))));
        }

        foreach (var state in new[] { ":pointerover", ":focus-visible" })
        {
            styles.Add(Style(selector => selector.OfType<ListBoxItem>().Class(state).Descendant().OfType<Button>().Class(RowAction),
                (TemplatedControl.ForegroundProperty, Resource("Mat.OnAccent"))));
            styles.Add(Style(selector => selector.OfType<ListBoxItem>().Class(state).Descendant().OfType<Button>().Class(RowAction).Template().OfType<Border>().Name("Frame"),
                (Border.BackgroundProperty, Resource("Mat.Accent"))));
        }

        styles.Add(Style(selector => selector.OfType<Button>().Class(RowAction).Class(":focus-visible"), (TemplatedControl.ForegroundProperty, Resource("Mat.OnAccent"))));
        styles.Add(Style(selector => selector.OfType<Button>().Class(RowAction).Class(":focus-visible").Template().OfType<Border>().Name("Frame"), (Border.BackgroundProperty, Resource("Mat.Accent"))));

        // a list of cards (the servers, the profiles): every entry a card with the shadow instead of a line, the chosen one in the accent's tint
        styles.Add(Style(selector => selector.OfType<ListBox>().Class(CardList).Descendant().OfType<ListBoxItem>(),
            (TemplatedControl.BorderThicknessProperty, Resource("Desk.Line")), (TemplatedControl.CornerRadiusProperty, new CornerRadius(12)), (Layoutable.MarginProperty, new Thickness(0, 0, 0, 10))));
        styles.Add(Style(selector => selector.OfType<ListBox>().Class(CardList).Descendant().OfType<ListBoxItem>().Template().OfType<Border>().Name("Frame"),
            (Border.BoxShadowProperty, Resource(ShadowKey(Lift.Card)))));
        styles.Add(Style(selector => selector.OfType<ListBox>().Class(CardList).Descendant().OfType<ListBoxItem>().Class(":selected").Template().OfType<Border>().Name("Frame"),
            (Border.BackgroundProperty, Resource("Mat.AccentSoft"))));
        // the keyboard on a card of the list: the focus ring as its line (in light mode a card has none)
        styles.Add(Style(selector => selector.OfType<ListBox>().Class(CardList).Descendant().OfType<ListBoxItem>().Class(":focus-visible"), (TemplatedControl.BorderThicknessProperty, new Thickness(2))));

        styles.Add(Style(selector => selector.OfType<Button>().Class(RowAction).Class(":pointerover").Template().OfType<Border>().Name("Frame"), (Border.BackgroundProperty, Resource("Mat.AccentHover"))));
        styles.Add(Style(selector => selector.OfType<Button>().Class(RowAction).Class(":disabled").Template().OfType<Border>().Name("Frame"), (Border.BackgroundProperty, Resource("Mat.Surface2"))));
        styles.Add(Style(selector => selector.OfType<Button>().Class(RowAction).Class(":disabled"), (TemplatedControl.ForegroundProperty, Resource("Mat.TextMuted"))));
        return styles;
    }

    private static Style Style(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object Value)[] setters)
    {
        var style = new Style(selector);
        foreach (var (property, value) in setters)
        {
            style.Setters.Add(new Setter(property, value));
        }

        return style;
    }

    private static DynamicResourceExtension Resource(string key) => new(key);

    // ---- surfaces ----

    /// <summary>
    /// A card: the theme's surface, the large corner and the shadow of <paramref name="lift"/> (in dark mode also the theme's hairline, where a shadow alone does not part two dark surfaces).
    /// </summary>
    public static Border Card(Control? child = null, Thickness? padding = null, Lift lift = Lift.Card)
    {
        var card = new Border { Child = child, Padding = padding ?? new Thickness(20), CornerRadius = new CornerRadius(CardRadius) };
        card.Use(Border.BackgroundProperty, "Mat.Surface");
        return card.Elevate(lift);
    }

    /// <summary>Gives <paramref name="border"/> the shadow of <paramref name="lift"/> of the mode in force and, in dark mode, the theme's hairline (both follow a change of the mode).</summary>
    public static T Elevate<T>(this T border, Lift lift = Lift.Card)
        where T : Border
    {
        ArgumentNullException.ThrowIfNull(border);
        border.Use(Border.BorderBrushProperty, "Mat.Border");
        border.Use(Border.BorderThicknessProperty, "Desk.Line");
        border.Use(Border.BoxShadowProperty, ShadowKey(lift));
        return border;
    }

    /// <summary>The shadow of a lift in an overlay colour of the theme: a tight one under the edge and a wide soft one.</summary>
    public static BoxShadows ShadowOf(Color overlay, Lift lift, bool dark)
    {
        if (overlay.A == 0)
        {
            return default;
        }

        // the overlay is a dark colour with its own opacity (light 0.5, dark 0.62): the shadows take a share of it
        var (near, far, blur, offset) = lift switch
        {
            Lift.Floating => (dark ? 0.55 : 0.16, dark ? 0.7 : 0.26, 28.0, 10.0),
            Lift.Raised => (dark ? 0.5 : 0.12, dark ? 0.6 : 0.2, 20.0, 6.0),
            _ => (dark ? 0.45 : 0.1, dark ? 0.45 : 0.12, 14.0, 3.0),
        };
        return new BoxShadows(
            new BoxShadow { OffsetY = 1, Blur = 2, Color = Fade(overlay, near) },
            [new BoxShadow { OffsetY = offset, Blur = blur, Spread = -2, Color = Fade(overlay, far) }]);
    }

    private static Color Fade(Color colour, double share) => new((byte)Math.Clamp(colour.A * share, 0, 255), colour.R, colour.G, colour.B);

    /// <summary>A bar of tools (the bar of a session): every plain button in it - one without a look of its own - becomes a ghost (no line, the surface under the pointer).</summary>
    public static void QuietTools(Control root)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (var button in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<Button>())
        {
            if (button is not ToggleButton && !button.Classes.Contains(OwnLook) && !button.IsSet(StyledElement.ThemeProperty))
            {
                button.Themed("MatButton.Ghost");
            }
        }
    }

    /// <summary>
    /// The looks of the red bar of a session that comes in (the frame's bar, src/Shared/Share): its switches outlined in the colour on danger while off, the surface with the danger text while on;
    /// every colour the theme's.
    /// </summary>
    public static Styles OnDangerStyles()
    {
        var styles = new Styles();
        var presenter = (Func<Selector?, Selector>)(selector => selector.OfType<ToggleButton>().Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"));
        styles.Add(Style(presenter, (ContentPresenter.BackgroundProperty, Resource("Mat.Danger")), (ContentPresenter.BorderBrushProperty, Resource("Mat.OnDanger")),
            (ContentPresenter.BorderThicknessProperty, new Thickness(1.5)), (ContentPresenter.CornerRadiusProperty, new CornerRadius(8)), (ContentPresenter.ForegroundProperty, Resource("Mat.OnDanger"))));
        foreach (var state in new[] { ":pointerover", ":pressed" })
        {
            styles.Add(Style(selector => selector.OfType<ToggleButton>().Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
                (ContentPresenter.BackgroundProperty, Resource("Mat.DangerText")), (ContentPresenter.BorderBrushProperty, Resource("Mat.OnDanger")), (ContentPresenter.ForegroundProperty, Resource("Mat.OnDanger"))));
        }

        foreach (var state in new[] { ":checked", ":checked:pointerover", ":checked:pressed" })
        {
            var hover = state != ":checked";
            styles.Add(Style(selector => state.Split(':', StringSplitOptions.RemoveEmptyEntries).Aggregate(selector.OfType<ToggleButton>(), (s, part) => s.Class(":" + part)).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
                (ContentPresenter.BackgroundProperty, Resource(hover ? "Mat.Surface2" : "Mat.Surface")), (ContentPresenter.BorderBrushProperty, Resource(hover ? "Mat.Surface2" : "Mat.Surface")),
                (ContentPresenter.ForegroundProperty, Resource("Mat.DangerText"))));
        }

        return styles;
    }

    // ---- small parts ----

    /// <summary>A chip: a short value (an ID, a system, a state) on the second surface in a pill; <paramref name="mono"/> sets the figures in even widths.</summary>
    public static Border Chip(string text, string? icon = null, bool mono = false, string background = "Mat.Surface2", string foreground = "Mat.TextMuted")
    {
        var words = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (mono)
        {
            words.FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") };
            words.LetterSpacing = 0.3;
        }

        words.Use(TextBlock.ForegroundProperty, foreground);
        Control content = words;
        if (icon is not null)
        {
            var glyph = new MatIcon { Icon = icon, Size = 12, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, foreground);
            content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { glyph, words } };
        }

        var chip = new Border { Child = content, Padding = new Thickness(8, 2), MinHeight = 20, CornerRadius = new CornerRadius(999), VerticalAlignment = VerticalAlignment.Center };
        chip.Use(Border.BackgroundProperty, background);
        return chip;
    }

    /// <summary>The small label over a value ("IHRE ID", "KENNWORT"): capitals, a little spacing, the muted colour.</summary>
    public static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text.ToUpperInvariant(), FontSize = Type.Label, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.6, VerticalAlignment = VerticalAlignment.Center };
        label.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        return label;
    }

    /// <summary>A heading of a section of a page ("Meine Computer", "Server"): the section size, semibold, the text colour.</summary>
    public static TextBlock SectionTitle(string text) =>
        new TextBlock { Text = text, FontSize = Type.Section, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.Text");

    /// <summary>
    /// The empty state of a list, compact: a round tile with an icon in the accent's tint, a short title over a muted sentence, and the action at the right where one is given.
    /// </summary>
    public static Grid Empty(string icon, TextBlock title, TextBlock text, Control? action = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(text);
        var glyph = new MatIcon { Icon = icon, Size = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var tile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Child = glyph, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        title.FontSize = Type.Body;
        title.FontWeight = FontWeight.SemiBold;
        title.Use(TextBlock.ForegroundProperty, "Mat.Text");
        text.FontSize = Type.Small;
        text.TextWrapping = TextWrapping.Wrap;
        text.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, text } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(tile);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (action is not null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(14, 0, 0, 0);
            Grid.SetColumn(action, 2);
            grid.Children.Add(action);
        }

        return grid;
    }
}
