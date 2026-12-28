using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using Matgate.Agent.Desk;
using MatDesk.Core.Business;
using MatDesk.Share;

namespace QuickDesk.Windows;

/// <summary>
/// The question "Dauerhaften Zugriff erlauben?" (docs/matdesk-plan.md, step 11 B.2): a supporter, in a running session, offers that this PC can be reached without asking from now on - also when QuickDesk is not running. A window of its
/// own, always on top, the default (Enter, Esc) is "Ablehnen"; nothing happens without a click on "Erlauben", and QuickDesk never offers this by itself. It says WHO asks (the name and the server come from the server - the supporter
/// cannot make them up), WHAT it means (a program, the Matgate agent, is installed as a service; this PC is reachable without a question; the red bar shows when somebody looks) and HOW to remove it (Windows: the entry in
/// the list of apps; macOS: the file in the Programs folder). It closes by itself - as "no" - when the question has become pointless (the supporter left, the time is up).
/// </summary>
public sealed class PermanentDialog : MatWindow
{
    public static string Heading => T("Dauerhaften Zugriff erlauben?", "Allow permanent access?");

    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button _allow = ShareUi.Button("check", T("Erlauben", "Allow"), "MatButton.Primary");
    private readonly Button _decline = ShareUi.Button("x", T("Ablehnen", "Decline"));

    public PermanentDialog(DeskPermanentRequest request, string serverAddress)
    {
        Title = "QuickDesk – " + Heading;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");

        // The names come from the server and were cleaned by the host (no control or formatting characters, 60 characters); the address is the one thing that is certain and comes first.
        Supporter = DeskPermanentHost.Clean(request.Supporter, T("Jemand", "Someone"));
        Server = DeskPermanentHost.Clean(request.Server, "?");
        var heading = new TextBlock { Text = Heading, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var asking = new SelectableTextBlock { Text = Supporter, FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        asking.Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        var from = ShareUi.Colored(F("über {0}", "via {0}", serverAddress) + (Server.Equals(serverAddress, StringComparison.OrdinalIgnoreCase) || Server == "?" ? "" : F(" (nennt sich „{0}“)", " (calls itself “{0}”)", Server)), "Mat.TextMuted");
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 20) };
        text.Use(TextBlock.ForegroundProperty, "Mat.Text");
        // What is on this PC already (a device of somebody else the installer would replace): from the status of the installed agent, cleaned like the other names.
        Replaces = request.Replaces is null ? null : DeskPermanentHost.Clean(request.Replaces, T("eine bestehende Fernwartung", "an existing remote support access"));
        var pieces = Sentence(Supporter, Server, Replaces);
        foreach (var (part, bold) in pieces)
        {
            text.Inlines!.Add(new Avalonia.Controls.Documents.Run(part) { FontWeight = bold ? FontWeight.Bold : FontWeight.Normal });
        }

        Question = Heading;
        Body = string.Concat(pieces.Select(piece => piece.Text));

        _allow.Click += (_, _) => Answer(true);
        _decline.IsCancel = true;
        _decline.IsDefault = true;
        _decline.Click += (_, _) => Answer(false);
        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { _allow, _decline } };

        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, asking, from, text, actions } };
        Opened += (_, _) =>
        {
            Activate();
            _decline.Focus();
        };
        Closed += (_, _) => _answer.TrySetResult(false);
        request.Cancelled.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => Answer(false)));
    }

    /// <summary>The heading and the sentence under the name (tests, screen readers).</summary>
    public string Question { get; }

    public string Body { get; }

    /// <summary>The supporter as shown (cleaned) and the server's name as shown.</summary>
    public string Supporter { get; }

    public string Server { get; }

    /// <summary>The existing remote maintenance this would replace ("Anna Meier (Matgate)"), null when there is none.</summary>
    public string? Replaces { get; }

    /// <summary>The sentence after the name, in pieces (what matters is bold): what it means, and how it is removed again.</summary>
    public static IReadOnlyList<(string Text, bool Bold)> Sentence(string supporter, string server, string? replaces = null) =>
    [
        (T("möchte, dass dieser PC ", "would like this PC to be "), false),
        (T("künftig ohne Nachfrage", "reachable without asking from now on"), true),
        (T(" erreichbar ist – ", " – "), false),
        (T("auch wenn QuickDesk nicht läuft", "even when QuickDesk is not running"), true),
        (T(". Dafür wird ein Programm (der Matgate Agent) als Dienst installiert. Sie sehen jederzeit, wenn jemand zusieht (rote Leiste oben). ", ". For this, a program (the Matgate Agent) is installed as a service. You always see when someone is watching (red bar at the top). "), false),
        .. replaces is null ? Array.Empty<(string, bool)>() : [(F("Dies ersetzt die bestehende Fernwartung durch {0}. ", "This replaces the existing remote support by {0}. ", replaces), true)],
        (T("Entfernen:", "To remove:"), true),
        // the names in quotes are the agent's own (Matgate, German): the entry in the list of apps and the file in the Programs folder
        (F(" Windows: Einstellungen › Apps › „Matgate Agent – Fernwartung durch {0} ({1})“ deinstallieren; macOS: „Fernwartung entfernen (Matgate Agent)“ im Ordner Programme. Erlauben Sie das nur, wenn Sie diese Person kennen und sie Sie darum gebeten hat.", " Windows: Settings › Apps › uninstall “Matgate Agent – Fernwartung durch {0} ({1})”; macOS: “Fernwartung entfernen (Matgate Agent)” in the Applications folder. Only allow this if you know this person and they asked you to.", supporter, server), false),
    ];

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
