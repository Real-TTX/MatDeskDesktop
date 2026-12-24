using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesktop;

namespace MatDesk.Sessions;

/// <summary>
/// Step 17 C (docs/thixdesk-plan.md in Matgate): text to and from the person at a phone or a tablet that can only be watched. "Text senden" in the bar - there only while the other device and the server take
/// texts (<see cref="DeskCapabilities.Text"/>) - opens a panel over the picture's lower right corner, as in Matgate's browser page: what came and went, a field and "Senden". A text that arrives opens the
/// panel without taking the keyboard; it reaches this computer's clipboard only with a click on "Kopieren". What arrived stays to be copied when the session is over. Nothing of it is kept or logged.
/// </summary>
public sealed partial class SessionView
{
    /// <summary>The last texts that stay in the panel.</summary>
    private const int TextsKept = 50;

    private readonly Button _text = Ui.Button("message-square", DeskTextWords.Button);
    private Button _fullText = new();
    private readonly Border _textPanel = new()
    {
        IsVisible = false,
        Width = 380,
        Margin = new Thickness(16),
        Padding = new Thickness(16),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        CornerRadius = new CornerRadius(Look.DeskLook.CardRadius),
    };

    private readonly StackPanel _textList = new() { Spacing = 8 };
    private readonly ScrollViewer _textScroll = new() { IsVisible = false, Margin = new Thickness(0, 0, 0, 12), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBox _textInput = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxHeight = 160, Watermark = DeskTextWords.Placeholder, VerticalContentAlignment = VerticalAlignment.Top };
    private readonly Button _textSend = Ui.Button("arrow-right", DeskTextWords.Send, "MatButton.Primary");
    private readonly TextBlock _textHint = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly List<TextRow> _texts = [];

    /// <summary>One text in the panel: <see cref="Arrived"/> null = on its way.</summary>
    private sealed class TextRow(string id, bool mine, string text)
    {
        public string Id { get; } = id;

        public bool Mine { get; } = mine;

        public string Text { get; } = text;

        public bool? Arrived { get; set; }

        public string? Reason { get; set; }

        public TextBlock State { get; } = new() { FontSize = 12 };

        public Button Action { get; init; } = new();

        public Border View { get; } = new() { Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };

        public string Words => !Mine ? DeskTextWords.From : Arrived switch { null => DeskTextWords.Sending, true => DeskTextWords.Arrived, false => DeskTextWords.Failed(Reason) };
    }

    /// <summary>The button "Text senden" of the bar, the panel, its field and "Senden" (tests).</summary>
    internal (Button Open, Border Panel, TextBox Input, Button Send) TextControls => (_text, _textPanel, _textInput, _textSend);

    /// <summary>The button of the full-screen bar (tests).</summary>
    internal Button FullTextButton => _fullText;

    /// <summary>The texts of the panel with what is said about each: "Vom anderen Gerät: 4711" (tests).</summary>
    internal IReadOnlyList<string> TextRows => [.. _texts.Select(row => $"{row.State.Text}: {row.Text}")];

    /// <summary>"Kopieren" of a text that came, "Erneut senden" of one that did not arrive - in the order of <see cref="TextRows"/> (tests).</summary>
    internal IReadOnlyList<Button> TextActions => [.. _texts.Select(row => row.Action)];

    private Button BuildText()
    {
        _text.IsVisible = false;
        _text.Click += (_, _) => ToggleTexts();
        AutomationProperties.SetName(_text, DeskTextWords.Button);
        ToolTip.SetTip(_text, DeskTextWords.Title);
        return _text;
    }

    private Button BuildFullText()
    {
        _fullText = BarButton("message-square", DeskTextWords.Button, ToggleTexts, compact: true);
        _fullText.IsVisible = false;
        return _fullText;
    }

    private Border BuildTextPanel()
    {
        var close = Ui.Button("x", "");
        close.Content = new IconLabel { Icon = "x" };
        close.Themed("MatButton.Ghost");
        close.Click += (_, _) => CloseTexts();
        AutomationProperties.SetName(close, T("Schließen", "Close"));
        ToolTip.SetTip(close, T("Schließen", "Close"));
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(Ui.Docked(close, Dock.Right));
        head.Children.Add(new TextBlock { Text = DeskTextWords.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }.Use(TextBlock.ForegroundProperty, "Mat.Text"));

        AutomationProperties.SetName(_textInput, DeskTextWords.Placeholder);
        _textInput.TextChanged += (_, _) => UpdateTextFoot();
        _textInput.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            {
                e.Handled = true;
                SendTyped();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ToolTip.SetTip(_textSend, OperatingSystem.IsMacOS() ? "⌘ + Enter" : T("Strg + Eingabe", "Ctrl + Enter"));
        _textSend.Click += (_, _) => SendTyped();
        _textHint.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        AutomationProperties.SetLiveSetting(_textHint, AutomationLiveSetting.Polite);
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        foot.Children.Add(Ui.Docked(_textSend, Dock.Left));
        _textHint.Margin = new Thickness(12, 0, 0, 0);
        foot.Children.Add(_textHint);

        // the list takes what is left of the picture's height and scrolls; the field and "Senden" stay in sight
        _textScroll.Content = _textList;
        AutomationProperties.SetName(_textList, DeskTextWords.Title);
        AutomationProperties.SetLiveSetting(_textList, AutomationLiveSetting.Polite);
        var content = new DockPanel();
        content.Children.Add(Ui.Docked(head, Dock.Top));
        content.Children.Add(Ui.Docked(foot, Dock.Bottom));
        content.Children.Add(Ui.Docked(_textInput, Dock.Bottom));
        content.Children.Add(_textScroll);
        _textPanel.Child = content;
        _textPanel.Use(Border.BackgroundProperty, "Mat.Surface");
        Look.DeskLook.Elevate(_textPanel, Look.Lift.Floating);
        AutomationProperties.SetName(_textPanel, DeskTextWords.Title);

        // What happens on the panel stays there: no pointer goes on to the picture.
        _textPanel.PointerPressed += (_, e) => e.Handled = true;
        _textPanel.PointerReleased += (_, e) => e.Handled = true;
        _textPanel.PointerMoved += (_, e) => e.Handled = true;
        _textPanel.PointerWheelChanged += (_, e) => e.Handled = true;
        _textPanel.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
            {
                e.Handled = true;
                CloseTexts();
            }
        };
        UpdateTextFoot();
        return _textPanel;
    }

    private void ToggleTexts()
    {
        if (_textPanel.IsVisible)
        {
            CloseTexts();
            return;
        }

        OpenTexts();
        _textInput.Focus();
    }

    private void OpenTexts()
    {
        _textPanel.IsVisible = true;
        _textScroll.ScrollToEnd();
    }

    private void CloseTexts()
    {
        _textPanel.IsVisible = false;
        _surface.Focus();
    }

    /// <summary>The buttons follow what the other device takes; with texts in the panel they stay after the session's end (there is something to copy).</summary>
    private void UpdateTexts()
    {
        _text.IsVisible = _fullText.IsVisible = _capabilities.Text || _texts.Count > 0;
        if (!_text.IsVisible)
        {
            _textPanel.IsVisible = false;
        }

        UpdateTextFoot();
        foreach (var row in _texts)
        {
            DrawText(row);
        }
    }

    private void UpdateTextFoot()
    {
        var text = DeskTexts.Clean(_textInput.Text);
        _textSend.IsEnabled = _capabilities.Text && DeskTexts.Refusal(text) is null;
        _textHint.Text = DeskTextWords.TooMuch(text.Length);
    }

    private void SendTyped()
    {
        var text = DeskTexts.Clean(_textInput.Text);
        if (!_capabilities.Text || DeskTexts.Refusal(text) is not null)
        {
            return;
        }

        var row = AddText(Guid.NewGuid().ToString("N"), mine: true, text);
        _textInput.Text = "";
        SendText(row);
        _textInput.Focus();
    }

    // A text that is sent again keeps its id: the other side shows it once.
    private void SendText(TextRow row)
    {
        (row.Arrived, row.Reason) = (null, null);
        if (_backend?.SendText(row.Id, row.Text) != true)
        {
            row.Arrived = false;
        }

        DrawText(row);
    }

    /// <summary>The person at the other device sent a text (UI thread): the panel opens, the keyboard stays where it is.</summary>
    private void ShowText(DeskText text)
    {
        if (_texts.Any(row => !row.Mine && row.Id == text.Id))
        {
            return;
        }

        AddText(text.Id, mine: false, text.Text);
        OpenTexts();
        ShowFullBar(TimeSpan.FromSeconds(4));
    }

    /// <summary>What became of a text of this computer (UI thread); one that arrived stays so.</summary>
    private void SettleText(DeskTextAnswer answer)
    {
        if (_texts.FirstOrDefault(row => row.Mine && row.Id == answer.Id) is not { Arrived: not true } row)
        {
            return;
        }

        (row.Arrived, row.Reason) = (answer.Arrived, answer.Reason);
        DrawText(row);
    }

    private TextRow AddText(string id, bool mine, string text)
    {
        var row = new TextRow(id, mine, text) { Action = mine ? Ui.Button("refresh", DeskTextWords.SendAgain) : Ui.Button("copy", DeskTextWords.Copy) };
        var body = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        body.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        row.Action.HorizontalAlignment = HorizontalAlignment.Left;
        row.Action.Margin = new Thickness(0, 4, 0, 0);
        row.Action.Click += (_, _) =>
        {
            if (row.Mine)
            {
                SendText(row);
            }
            else
            {
                _ = CopyTextAsync(row);
            }
        };
        row.View.Child = new StackPanel { Spacing = 2, Children = { row.State, body, row.Action } };
        row.View.Use(Border.BorderBrushProperty, "Mat.Border");
        if (mine)
        {
            row.View.Margin = new Thickness(32, 0, 0, 0);
        }
        else
        {
            row.View.Use(Border.BackgroundProperty, "Mat.Bg");
        }

        _texts.Add(row);
        _textList.Children.Add(row.View);
        if (_texts.Count > TextsKept)
        {
            _textList.Children.Remove(_texts[0].View);
            _texts.RemoveAt(0);
        }

        _textScroll.IsVisible = true;
        DrawText(row);
        // once it has its place
        Dispatcher.UIThread.Post(_textScroll.ScrollToEnd, DispatcherPriority.Background);
        return row;
    }

    private void DrawText(TextRow row)
    {
        row.State.Text = row.Words;
        row.State.Use(TextBlock.ForegroundProperty, row is { Mine: true, Arrived: false } ? "Mat.WarningText" : "Mat.TextMuted");
        row.Action.IsVisible = !row.Mine || row.Arrived == false;
        row.Action.IsEnabled = !row.Mine || _capabilities.Text;
    }

    private async Task CopyTextAsync(TextRow row)
    {
        try
        {
            await Ui.CopyTextAsync(this, row.Text);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException or IOException)
        {
            // another program holds the clipboard: the text can be marked and copied by hand
            Log.Warning($"Desk session {_target.DeskId}: copying a text: {exception.Message}");
            return;
        }

        row.Action.Content = new IconLabel { Icon = "check", Text = DeskTextWords.Copied };
        await Task.Delay(TimeSpan.FromSeconds(2));
        row.Action.Content = new IconLabel { Icon = "copy", Text = DeskTextWords.Copy };
    }
}
