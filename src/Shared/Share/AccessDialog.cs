using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesk.Core.Business;
using MatDesk.Look;

namespace MatDesk.Share;

/// <summary>
/// The question that is always asked before anybody sees the screen: who wants to - to WATCH it or to STEER the PC (<see cref="DeskRequest.Mode"/>) -, through which server, "Zulassen" or "Ablehnen".
/// The same window asks when somebody who only watches asks to steer now (<see cref="DeskRequestKind.ControlRequest"/>: "möchte jetzt steuern", the answer is no unless the person says yes, and it
/// closes by itself - as no - when the time is up). It stands on top of every
/// window, the default (Enter, Esc) is "Ablehnen", and it closes by itself when the question has become pointless (the supporter left): then the answer is no.
/// </summary>
public sealed class AccessDialog : MatWindow
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button _allow = ShareUi.Button("check", T("Zulassen", "Allow"), "MatButton.Primary");
    private readonly Button _decline = ShareUi.Button("x", T("Ablehnen", "Decline"));
    private readonly StackPanel _personLines;

    // questionNote (step 16, QuickDesk only): the design's addition to the question (DeskBrand.QuestionNote) - shown UNDER the fixed sentence, never instead of it; MatDesk's share passes none.
    public AccessDialog(DeskRequest request, string serverAddress, string product = "QuickDesk", string? endWhere = null, string? questionNote = null)
    {
        endWhere ??= EndWhere;
        var controlRequest = request.Kind == DeskRequestKind.ControlRequest;
        Title = controlRequest ? F("{0} – Steuerung erlauben?", "{0} – Allow control?", product) : F("{0} – Zugriff erlauben?", "{0} – Allow access?", product);
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");

        // Names that others chose (the viewer's, the server's own) are shown cleaned; the address is the one thing that is certain and comes first. An anonymous viewer (step 13) is ALWAYS
        // "Anonym" / "Anonymous" - never the name the server passed on, whatever it says.
        var who = request.Anonymous ? AnonymousWords.Name : QuickDeskName.CleanDisplayName(request.Viewer) ?? T("Jemand", "Someone");
        var claimed = QuickDeskName.CleanDisplayName(request.Server);
        Who = who;
        var heading = new TextBlock { Text = Heading(request), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        heading.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var asking = new SelectableTextBlock { Text = who, FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        asking.Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        var from = ShareUi.Colored(F("über {0}", "via {0}", serverAddress) + (claimed is not null && !claimed.Equals(serverAddress, StringComparison.OrdinalIgnoreCase) ? F(" (nennt sich „{0}“)", " (calls itself “{0}”)", claimed) : "") + (request.Invited ? T(" – mit der Einladung dieses Programms", " – with this program’s invitation") : ""), "Mat.TextMuted", wrap: true);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6), LineHeight = 20 };
        text.Use(TextBlock.ForegroundProperty, "Mat.Text");
        foreach (var (part, bold) in Sentence(request, endWhere))
        {
            text.Inlines!.Add(new Avalonia.Controls.Documents.Run(part) { FontWeight = bold ? FontWeight.Bold : FontWeight.Normal });
        }

        Question = Heading(request);
        Body = string.Concat(Sentence(request, endWhere).Select(piece => piece.Text));
        QuestionNote = DeskBrandText.Clean(questionNote, DeskBrandLimits.QuestionNoteLength);
        var note = new TextBlock { Text = QuestionNote ?? "", IsVisible = QuestionNote is not null, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) };
        note.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        Avalonia.Automation.AutomationProperties.SetName(note, T("Hinweis Ihres Supports", "Note from your support"));

        if (controlRequest)
        {
            _allow.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "check", Size = 16 }, new TextBlock { Text = T("Steuern zulassen", "Allow control"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } };
            Avalonia.Automation.AutomationProperties.SetName(_allow, T("Steuern zulassen", "Allow control"));
        }

        _allow.Click += (_, _) => Answer(true);
        _decline.IsCancel = true;
        _decline.IsDefault = true;
        _decline.Click += (_, _) => Answer(false);
        foreach (var button in new[] { _allow, _decline })
        {
            button.MinHeight = 38;
            button.Padding = new Thickness(18, 0);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _allow, _decline } };

        // the head: what is asked, beside a tile with the eye (watch) or the keyboard (steer); then who asks and through which server, on the second surface
        var mark = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Child = new MatIcon { Icon = request.Mode == DeskModes.View && !controlRequest ? "eye" : "keyboard", Size = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText") }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        var head = new DockPanel { Children = { DockLeft(mark), heading } };
        var avatar = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top, Child = new MatIcon { Icon = "user", Size = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted") }.Use(Border.BackgroundProperty, "Mat.Surface3");
        from.FontSize = 12.5;
        _personLines = new StackPanel { Spacing = 2, Children = { asking, text, note, from } };
        var person = new Border { Padding = new Thickness(14, 12), Margin = new Thickness(0, 18, 0, 0), CornerRadius = new CornerRadius(12), Child = new DockPanel { Children = { DockLeft(avatar), _personLines } } }.Use(Border.BackgroundProperty, "Mat.Surface2");
        actions.Margin = new Thickness(0, 22, 0, 0);
        var content = new StackPanel { Margin = new Thickness(24, 24, 24, 22), Children = { head, person, actions } };
        if (request.Anonymous)
        {
            // Step 13: "ANONYME VERBINDUNG" on top, in the danger tone of the theme - before anything else is read.
            Banner = AnonymousWords.Banner;
            var icon = new MatIcon { Icon = "alert", Size = 20, VerticalAlignment = VerticalAlignment.Center };
            icon.Use(MatIcon.ForegroundProperty, "Mat.DangerText");
            var banner = new Border
            {
                Padding = new Thickness(14, 10),
                Margin = new Thickness(0, 0, 0, 14),
                CornerRadius = new CornerRadius(10),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children = { icon, ShareUi.Colored(Banner, "Mat.DangerText", 18, FontWeight.Bold, wrap: false) },
                },
            };
            banner.Use(Border.BackgroundProperty, "Mat.DangerBg");
            Avalonia.Automation.AutomationProperties.SetName(banner, Banner);
            content.Children.Insert(0, banner);
        }

        Content = content;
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

    /// <summary>Step 16: the design's addition under the fixed sentence (QuickDesk with a design), cleaned; null for none.</summary>
    public string? QuestionNote { get; }

    /// <summary>The order of the texts in the box of the one who asks (tests: the design's note comes after the fixed sentence).</summary>
    public IReadOnlyList<string> PersonLines => [.. _personLines.Children.OfType<TextBlock>().Where(block => block.IsVisible).Select(block => block.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)) : block.Text ?? "")];

    /// <summary>"ANONYME VERBINDUNG" / "ANONYMOUS CONNECTION" on top of the question of an anonymous viewer (step 13); null for every other one.</summary>
    public string? Banner { get; }

    /// <summary>The name shown as the one who asks (tests): always <see cref="AnonymousWords.Name"/> for an anonymous viewer.</summary>
    public string Who { get; }

    /// <summary>"Darf jemand Ihren Bildschirm ansehen?", "Darf jemand Ihren PC steuern?", "Darf der Betrachter jetzt steuern?" - for a request, a question the person can answer at a glance.</summary>
    public static string Heading(DeskRequest request) => request.Kind == DeskRequestKind.ControlRequest
        ? T("Darf er jetzt steuern?", "Allow them to control now?")
        : request.Mode == DeskModes.View ? T("Darf jemand Ihren Bildschirm ansehen?", "Allow someone to view your screen?") : T("Darf jemand Ihren PC steuern?", "Allow someone to control your PC?");

    /// <summary>Where the buttons "Beenden" and "Nur noch ansehen lassen" are, as the sentence names it: "in der roten Leiste" / "in the red bar".</summary>
    public static string EndWhere => T("in der roten Leiste", "in the red bar");

    /// <summary>
    /// The sentence after the name, in pieces (the word that matters is bold): "möchte Ihren Bildschirm ansehen" - he sees, nothing more -, "möchte Ihren PC steuern" - mouse and keys -, or, while he watches,
    /// "möchte jetzt steuern".
    /// </summary>
    public static IReadOnlyList<(string Text, bool Bold)> Sentence(DeskRequest request, string? endWhere = null)
    {
        var sentence = SentenceOf(request, endWhere ?? EndWhere);
        // Step 13: an anonymous viewer has no account, and the connection ends after at most 15 minutes - in the words of the system's language (AnonymousWords).
        return request.Anonymous ? [.. sentence, (" " + AnonymousWords.LimitNote, true)] : sentence;
    }

    private static IReadOnlyList<(string Text, bool Bold)> SentenceOf(DeskRequest request, string endWhere)
    {
        if (request.Kind == DeskRequestKind.ControlRequest)
        {
            return
            [
                (T("möchte jetzt ", "wants to "), false),
                (T("steuern", "control"), true),
                (T(" – Maus und Tastatur benutzen, nicht nur zusehen. Er sieht Ihren Bildschirm schon. Ohne Ihre Antwort wird abgelehnt; „Nur noch ansehen lassen“ ", " now – use the mouse and keyboard, not just watch. They already see your screen. Without your answer it is declined; “Switch to view only” ") + endWhere + T(" nimmt die Steuerung jederzeit wieder zurück.", " takes control back at any time."), false),
            ];
        }

        if (request.Mode == DeskModes.View)
        {
            return
            [
                (T("möchte Ihren Bildschirm ", "wants to "), false),
                (T("ansehen", "view"), true),
                (T(". Maus und Tastatur kann er dabei nicht benutzen; er kann später fragen, ob er steuern darf. Erlauben Sie das nur, wenn Sie diese Person kennen und sie Sie darum gebeten hat. Sie können die Sitzung jederzeit mit „Beenden“ ", " your screen. They can’t use the mouse and keyboard; they can ask later whether they may control. Only allow this if you know this person and they asked you to. You can end the session at any time with “End” ") + endWhere + T(" beenden.", "."), false),
            ];
        }

        return
        [
            (T("möchte Ihren PC ", "wants to "), false),
            (T("steuern", "control"), true),
            (T(" – Ihren Bildschirm sehen und Maus und Tastatur benutzen. Erlauben Sie das nur, wenn Sie diese Person kennen und sie Sie darum gebeten hat. Sie können die Sitzung jederzeit mit „Beenden“ ", " your PC – see your screen and use the mouse and keyboard. Only allow this if you know this person and they asked you to. You can end the session at any time with “End” ") + endWhere + T(" beenden.", "."), false),
        ];
    }

    private static Control DockLeft(Control control)
    {
        DockPanel.SetDock(control, Dock.Left);
        return control;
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
