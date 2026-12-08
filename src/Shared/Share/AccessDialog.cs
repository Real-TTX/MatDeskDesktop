using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using Matgate.Agent.Desk;
using ThixDesk.Core.Business;

namespace ThixDesk.Share;

/// <summary>
/// The question that is always asked before anybody sees the screen: who wants to, through which server, "Zulassen" or "Ablehnen". It stands on top of every
/// window, the default (Enter, Esc) is "Ablehnen", and it closes by itself when the question has become pointless (the supporter left): then the answer is no.
/// </summary>
public sealed class AccessDialog : MatWindow
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button _allow = ShareUi.Button("check", "Zulassen", "MatButton.Primary");
    private readonly Button _decline = ShareUi.Button("x", "Ablehnen");

    public AccessDialog(DeskRequest request, string serverAddress, string product = "QuickDesk", string endWhere = "in der roten Leiste")
    {
        Title = $"{product} – Zugriff erlauben?";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");

        // Names that others chose (the viewer's, the server's own) are shown cleaned; the address is the one thing that is certain and comes first.
        var who = QuickDeskName.CleanDisplayName(request.Viewer) ?? "Jemand";
        var claimed = QuickDeskName.CleanDisplayName(request.Server);
        var heading = new TextBlock { Text = "Darf jemand Ihren Bildschirm sehen?", FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var asking = new SelectableTextBlock { Text = who, FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        asking.Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        var from = ShareUi.Colored($"über {serverAddress}" + (claimed is not null && !claimed.Equals(serverAddress, StringComparison.OrdinalIgnoreCase) ? $" (nennt sich „{claimed}“)" : "") + (request.Invited ? " – mit der Einladung dieses Programms" : ""), "Mat.TextMuted", wrap: true);
        var text = ShareUi.Colored(
            $"möchte Ihren Bildschirm sehen und Maus und Tastatur benutzen. Erlauben Sie das nur, wenn Sie diese Person kennen und sie Sie darum gebeten hat. Sie können die Sitzung jederzeit mit „Beenden“ {endWhere} beenden.",
            "Mat.Text");
        text.Margin = new Thickness(0, 8, 0, 20);

        _allow.Click += (_, _) => Answer(true);
        _decline.IsCancel = true;
        _decline.IsDefault = true;
        _decline.Click += (_, _) => Answer(false);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _allow, _decline } };

        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, asking, from, text, actions } };
        Opened += (_, _) =>
        {
            Activate();
            _decline.Focus();
        };
        Closed += (_, _) => _answer.TrySetResult(false);
        request.Cancelled.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => Answer(false)));
    }

    public Button AllowButton => _allow;

    public Button DeclineButton => _decline;

    /// <summary>The answer; no when the window was closed any other way.</summary>
    public Task<bool> Answered => _answer.Task;

    private void Answer(bool allowed)
    {
        _answer.TrySetResult(allowed);
        Close();
    }
}
