using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;

namespace MatDesk.Sessions;

/// <summary>
/// The time between "Zugelassen" and the first picture. A PC sends its picture at once; a phone only after its person tapped "Bildschirm freigeben" and "Übertragung starten" - until then the session is
/// open and black. The card says what it waits for (<see cref="DeskHosts.NoPictureTitle"/>): at once for a phone or a tablet, after <see cref="PictureHintAfter"/> for any other host. It lies over the picture only: the session is connected, its bar stays as it is.
/// </summary>
public sealed partial class SessionView
{
    /// <summary>A host that is not known to be a phone has this long to send its first picture before the card shows.</summary>
    private static readonly TimeSpan PictureHintAfter = TimeSpan.FromSeconds(2);

    private readonly MatIcon _pictureHintIcon = new() { Size = 36, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _pictureHintTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold };
    private readonly Border _pictureHint = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(28, 22), Margin = new Thickness(16), MaxWidth = 540, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1) };

    /// <summary>What the card over a session without a picture says; empty while it is not shown (tests).</summary>
    public string PictureHintText => _pictureHint.IsVisible ? _pictureHintTitle.Text ?? "" : "";

    private Border BuildPictureHint()
    {
        _pictureHintIcon.Use(MatIcon.ForegroundProperty, Tones.Strong(Tone.Accent));
        _pictureHintTitle.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _pictureHint.Use(Border.BackgroundProperty, "Mat.Surface");
        _pictureHint.Use(Border.BorderBrushProperty, "Mat.Border");
        _pictureHint.Child = new StackPanel { Spacing = 10, Children = { _pictureHintIcon, _pictureHintTitle } };
        return _pictureHint;
    }

    // The session is open (UI thread): the card now or a little later, unless the picture is there.
    private void AwaitPicture(DeskScreen backend)
    {
        if (DeskHosts.WaitsForSharing(_target.HostDevice, HostViewOnly))
        {
            ShowPictureHint(backend);
        }
        else
        {
            DispatcherTimer.RunOnce(() => ShowPictureHint(backend), PictureHintAfter);
        }
    }

    // Asked again when it is due: the picture may have come, or the session may have ended or been opened anew.
    private void ShowPictureHint(DeskScreen backend)
    {
        if (!_isConnected || !ReferenceEquals(_backend, backend) || backend.HasPicture || _overlay.IsVisible)
        {
            return;
        }

        _pictureHintIcon.Icon = DeskHosts.WaitsForSharing(_target.HostDevice, HostViewOnly) ? "smartphone" : "clock";
        _pictureHintTitle.Text = DeskHosts.NoPictureTitle(_target.HostDevice, HostViewOnly);
        _pictureHint.IsVisible = true;
    }

    private void HidePictureHint() => _pictureHint.IsVisible = false;
}
