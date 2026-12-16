using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesk.Core.Business;

namespace MatDesk.Share;

/// <summary>
/// The question before a USB device of the one who steers is attached to this PC (step 14 B, <c>DeskHostOptions.ConfirmUsb</c>): "Anna Meier möchte das USB-Gerät „SanDisk Stick“ (Speicher, 0781:5567) an
/// diesen PC anschließen." - with "Dieses Gerät kann sich als Eingabegerät melden." for a device with a HID interface (a security key, a dongle: it could type) and "Dafür wird einmalig ein Treiber
/// installiert (Administratorrechte)." when the driver is not there yet. One question per device; always on top, the default (Enter, Esc) is "Ablehnen"; it closes as no when the question has become
/// pointless (the session ended, the time is up). What the device really is, the host reads from its descriptor - keyboards, mice, hubs, cameras and sound are refused whatever is asked here.
/// Shared by QuickDesk and "Diesen PC freigeben".
/// </summary>
public sealed class UsbDialog : MatWindow
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button _allow = ShareUi.Button("check", UsbHostWords.Allow, "MatButton.Primary");
    private readonly Button _decline = ShareUi.Button("x", UsbHostWords.Decline);

    public UsbDialog(DeskUsbRequest request, string product = "QuickDesk", CancellationToken cancelled = default)
    {
        Title = $"{product} – {UsbHostWords.Title}";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");

        // the viewer's name as the server passed it on, cleaned (an anonymous viewer never gets here: the host refuses USB for it)
        Who = QuickDeskName.CleanDisplayName(request.Viewer) ?? (UsbHostWords.German ? "Jemand" : "Someone");
        Question = UsbHostWords.Question(request, Who);
        Notes = [.. Lines(request)];

        var heading = new TextBlock { Text = UsbHostWords.Title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var question = new TextBlock { Text = Question, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        question.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var body = new StackPanel { Children = { heading, question } };
        foreach (var (line, warn) in Lines(request).Select(line => (line, line != UsbHostWords.Note)))
        {
            var note = ShareUi.Colored(line, warn ? "Mat.WarningText" : "Mat.TextMuted", weight: warn ? FontWeight.SemiBold : null);
            note.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(note);
        }

        _allow.Click += (_, _) => Answer(true);
        _decline.IsCancel = true;
        _decline.IsDefault = true;
        _decline.Click += (_, _) => Answer(false);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 20, 0, 0), Children = { _allow, _decline } };
        body.Children.Add(actions);
        Content = new Border { Padding = new Thickness(24, 22), Child = body };

        Opened += (_, _) =>
        {
            Activate();
            _decline.Focus();
        };
        Closed += (_, _) => _answer.TrySetResult(false);
        cancelled.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => Answer(false)));
    }

    private static IEnumerable<string> Lines(DeskUsbRequest request)
    {
        if (request.MaybeInput)
        {
            yield return UsbHostWords.MaybeInput;
        }

        if (request.InstallsDriver)
        {
            yield return UsbHostWords.InstallsDriver;
        }

        yield return UsbHostWords.Note;
    }

    /// <summary>The name of the one who asks, as shown; the question; the notes under it (tests, screen readers).</summary>
    public string Who { get; }

    public string Question { get; }

    public IReadOnlyList<string> Notes { get; }

    public Button AllowButton => _allow;

    public Button DeclineButton => _decline;

    /// <summary>The answer; no when the window was closed any other way.</summary>
    public Task<bool> Answered => _answer.Task;

    /// <summary>Shows the question and waits for the answer (on the UI thread).</summary>
    public static async Task<bool> AskAsync(DeskUsbRequest request, string product, CancellationToken cancelled)
    {
        var dialog = new UsbDialog(request, product, cancelled);
        dialog.Show();
        return await dialog.Answered;
    }

    private void Answer(bool allowed)
    {
        _answer.TrySetResult(allowed);
        Close();
    }
}
