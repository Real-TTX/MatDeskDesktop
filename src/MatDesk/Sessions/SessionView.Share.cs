using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Sessions;

/// <summary>
/// What a session exchanges with the other computer besides the picture (docs/matdesk-plan.md, step 9.2 and 9.5): the <b>clipboard</b> (text and
/// pictures, both ways), the other computer's <b>sound</b> and <b>files</b> that go to the Downloads folder over there. The button "Austausch" in the
/// bar opens three switches per session - their start values are in the settings (Sitzungen) - and "Datei senden …"; a file can also be dropped on the
/// picture. A switch only works while the other computer allows it (it says so when the picture opens and when its person switches something:
/// <see cref="DeskCapabilities"/>); otherwise it is off and says why. The person at the other computer sees every use of it.
/// </summary>
public sealed partial class SessionView
{
    // A picture on the clipboard goes as PNG; the other computer takes up to 3 MB of it.
    private const int MaxClipImageBytes = 3 * 1024 * 1024;
    private const int ClipPiece = 192 * 1024;

    private readonly Button _share = Ui.Button("sliders", "Austausch");
    private readonly ToggleSwitch _clipboardSwitch = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _soundSwitch = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _filesSwitch = new() { OnContent = "", OffContent = "" };
    private readonly TextBlock _clipboardWhy = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly TextBlock _soundWhy = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly TextBlock _filesWhy = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly Button _sendFile = Ui.Button("upload", "Datei senden …");
    private readonly Border _transferBar = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16), Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), IsVisible = false, MaxWidth = 560 };
    private readonly TextBlock _transferText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _transferProgress = new() { Minimum = 0, Maximum = 100, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _transferCancel = Ui.Button("x", "Abbrechen");
    private readonly DispatcherTimer _transferHide = new() { Interval = TimeSpan.FromSeconds(7) };
    private readonly AudioPlayer _audio = new();
    private bool _clipboardOn;
    private bool _soundOn;
    private bool _filesOn;
    private DeskCapabilities _capabilities = DeskCapabilities.None;
    private CancellationTokenSource? _sending;

    // What both sides have, as a fingerprint: set whenever one side's clipboard reached the other, so nothing goes back and forth.
    private string _clipFingerprint = "";
    private int _clipSyncing;

    /// <summary>What the clipboard did last (tests).</summary>
    internal string ClipboardNote { get; private set; } = "";

    /// <summary>What the other computer allows (and the server carries), as the session knows it (tests).</summary>
    internal DeskCapabilities Capabilities => _capabilities;

    /// <summary>The bar over the picture that tells how a transfer of files goes (tests).</summary>
    internal string TransferText => _transferBar.IsVisible ? _transferText.Text ?? "" : "";

    internal bool IsClipboardOn => _clipboardOn && _capabilities.Clipboard;

    internal bool IsSoundOn => _soundOn && _capabilities.Audio;

    internal bool IsSendingFiles => _sending is not null;

    /// <summary>The button "Austausch" and its three switches and the button "Datei senden" (tests).</summary>
    internal (Button Share, ToggleSwitch Clipboard, ToggleSwitch Sound, ToggleSwitch Files, Button Send) ShareControls => (_share, _clipboardSwitch, _soundSwitch, _filesSwitch, _sendFile);

    private Button BuildShare()
    {
        var settings = SettingsService.Get();
        // step 14 A: the computer's settings first (a wish - the other computer still decides), else the app's
        (_clipboardOn, _soundOn, _filesOn) = (_wish.Clipboard ?? settings.SessionClipboard, _wish.Sound ?? settings.SessionSound, _wish.Files ?? settings.SessionFiles);

        _clipboardSwitch.IsChecked = _clipboardOn;
        _soundSwitch.IsChecked = _soundOn;
        _filesSwitch.IsChecked = _filesOn;
        AutomationProperties.SetName(_clipboardSwitch, "Zwischenablage teilen");
        AutomationProperties.SetName(_soundSwitch, "Ton des anderen PCs");
        AutomationProperties.SetName(_filesSwitch, "Dateien senden");
        _clipboardSwitch.IsCheckedChanged += (_, _) => SetClipboard(_clipboardSwitch.IsChecked == true);
        _soundSwitch.IsCheckedChanged += (_, _) => SetSound(_soundSwitch.IsChecked == true);
        _filesSwitch.IsCheckedChanged += (_, _) => SetFiles(_filesSwitch.IsChecked == true);
        _sendFile.Click += (_, _) => _ = PickAndSendAsync();

        var panel = new StackPanel
        {
            Spacing = 12,
            MinWidth = 340,
            MaxWidth = 380,
            Children =
            {
                new TextBlock { Text = "Austausch mit dem anderen PC", FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                Row("Zwischenablage", "Text und Bilder – in beide Richtungen.", _clipboardSwitch, _clipboardWhy),
                Row("Ton", "Der Ton des anderen PCs läuft hier mit.", _soundSwitch, _soundWhy),
                Row("Dateien senden", "Sie landen im Ordner Downloads des anderen PCs; die Person dort sieht es.", _filesSwitch, _filesWhy),
                _sendFile,
            },
        };
        foreach (var why in new[] { _clipboardWhy, _soundWhy, _filesWhy })
        {
            why.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        }

        _share.Flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedRight };
        AutomationProperties.SetName(_share, "Austausch mit dem anderen PC");
        ToolTip.SetTip(_share, "Zwischenablage, Ton und Dateien");

        // What shows over the picture while files go.
        _transferText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _transferBar.Use(Border.BackgroundProperty, "Mat.Surface");
        _transferBar.Use(Border.BorderBrushProperty, "Mat.Border");
        _transferBar.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _transferText, _transferProgress, _transferCancel } };
        AutomationProperties.SetName(_transferBar, "Übertragung von Dateien");
        _transferCancel.Click += (_, _) => _sending?.Cancel();
        _transferHide.Tick += (_, _) =>
        {
            _transferHide.Stop();
            if (_sending is null)
            {
                _transferBar.IsVisible = false;
            }
        };

        // Files dropped on the picture are sent.
        DragDrop.SetAllowDrop(_surface, true);
        _surface.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = CanSendFiles ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        _surface.AddHandler(DragDrop.DropEvent, OnDrop);
        ApplyCapabilities(DeskCapabilities.None);
        return _share;
    }

    private static Control Row(string title, string description, ToggleSwitch toggle, TextBlock why)
    {
        var text = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Themed("MatText.Muted"),
                why,
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(text);
        grid.Children.Add(Ui.Cell(toggle, 0, 1));
        toggle.VerticalAlignment = VerticalAlignment.Top;
        return grid;
    }

    /// <summary>The session is over (or never opened): the sound stops, a transfer is dropped, the switches wait for the next session.</summary>
    private void EndShare()
    {
        _audio.Stop();
        _sending?.Cancel();
        ApplyCapabilities(DeskCapabilities.None);
    }

    /// <summary>Files may be sent now: connected, the other computer takes them, and the switch is on.</summary>
    private bool CanSendFiles => _isConnected && !IsViewOnly && _filesOn && _capabilities.Files && _sending is null;

    // ================================================================= what the other computer allows

    /// <summary>The other computer says what it allows (UI thread): the switches follow.</summary>
    private void ApplyCapabilities(DeskCapabilities capabilities)
    {
        _capabilities = capabilities;
        Allow(_clipboardSwitch, _clipboardWhy, capabilities.Clipboard, _clipboardOn);
        Allow(_soundSwitch, _soundWhy, capabilities.Audio, _soundOn);
        Allow(_filesSwitch, _filesWhy, capabilities.Files, _filesOn);
        _sendFile.IsEnabled = _filesOn && capabilities.Files && _sending is null && !IsViewOnly;
        if (IsViewOnly)
        {
            // "Nur ansehen": nothing of this computer reaches the other one - the clipboard of the other computer still comes here, files cannot go.
            _filesSwitch.IsEnabled = false;
            _filesSwitch.IsChecked = false;
            _filesWhy.Text = "Im Modus „Nur ansehen“ nicht möglich.";
            _filesWhy.IsVisible = true;
            if (capabilities.Clipboard)
            {
                _clipboardWhy.Text = "Nur ansehen: Ihre Zwischenablage geht nicht zum anderen PC – die des anderen PCs kommt zu Ihnen.";
                _clipboardWhy.IsVisible = true;
            }
        }
        if (!capabilities.Audio)
        {
            _audio.Stop();
        }
        else if (_soundOn)
        {
            _backend?.SoundEnabled(true);
        }

        if (_isConnected && capabilities.Clipboard)
        {
            _ = SyncClipboardAsync();
        }
    }

    // A switch that the other computer does not allow: off and greyed out, with the reason below it.
    private void Allow(ToggleSwitch toggle, TextBlock why, bool allowed, bool wanted)
    {
        toggle.IsEnabled = allowed;
        toggle.IsChecked = allowed && wanted;
        why.Text = allowed ? "" : _isConnected
            ? "Der andere PC lässt das nicht zu (dort ausgeschaltet oder zu alt)."
            : "Erst wenn die Sitzung läuft.";
        why.IsVisible = !allowed;
    }

    private void SetClipboard(bool on)
    {
        if (!_capabilities.Clipboard)
        {
            return;
        }

        _clipboardOn = on;
        ClipboardNote = on ? "Zwischenablage wird geteilt" : "Zwischenablage wird nicht geteilt";
        if (on)
        {
            _clipFingerprint = "";
            _ = SyncClipboardAsync();
        }
    }

    private void SetSound(bool on)
    {
        if (!_capabilities.Audio)
        {
            return;
        }

        _soundOn = on;
        _backend?.SoundEnabled(on);
        if (!on)
        {
            _audio.Stop();
        }
    }

    private void SetFiles(bool on)
    {
        if (!_capabilities.Files)
        {
            return;
        }

        _filesOn = on;
        _sendFile.IsEnabled = on && _sending is null && !IsViewOnly;
    }

    /// <summary>The sound of the other computer (any thread): only while it is switched on here.</summary>
    private void PlayAudio(ReadOnlySpan<byte> pcm, int rate, int channels)
    {
        if (_soundOn)
        {
            _audio.Play(pcm, rate, channels);
        }
    }

    // ================================================================= clipboard

    /// <summary>This computer's clipboard to the session, when it changed since both sides last agreed (text, else a picture).</summary>
    internal async Task SyncClipboardAsync()
    {
        if (!_isConnected || IsViewOnly || !IsClipboardOn || _backend is not { } backend || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard
            || Interlocked.Exchange(ref _clipSyncing, 1) == 1)
        {
            return;
        }

        try
        {
            // Text before a picture: Excel, Word and others put a picture of the copied text next to it - the text is what was meant.
            var text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text))
            {
                var fingerprint = "text:" + text;
                if (fingerprint != _clipFingerprint)
                {
                    _clipFingerprint = fingerprint;
                    backend.Clip("screen.clip.set", new JsonObject { ["paste"] = false }, Encoding.UTF8.GetBytes(text));
                    ClipboardNote = "Text in die Zwischenablage des anderen PCs gelegt";
                }

                return;
            }

            if (await clipboard.TryGetBitmapAsync() is { } bitmap)
            {
                using (bitmap)
                {
                    using var png = new MemoryStream();
                    bitmap.Save(png);
                    var fingerprint = $"image:{Convert.ToHexString(SHA256.HashData(png.GetBuffer().AsSpan(0, (int)png.Length)))}";
                    if (fingerprint == _clipFingerprint)
                    {
                        return;
                    }

                    _clipFingerprint = fingerprint;
                    if (png.Length > MaxClipImageBytes)
                    {
                        ClipboardNote = "Das Bild in der Zwischenablage ist zu groß für den anderen PC (über 3 MB)";
                        return;
                    }

                    SendImage(backend, png.ToArray());
                    ClipboardNote = "Bild in die Zwischenablage des anderen PCs gelegt";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Warning($"Desk session {_target.DeskId}: clipboard to the other computer: {exception.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _clipSyncing, 0);
        }
    }

    // A picture as the clipboard's upload: begin, pieces, end (the other computer takes PNG).
    private static void SendImage(DeskScreen backend, byte[] png)
    {
        var id = Guid.NewGuid().ToString("N");
        backend.Clip("screen.clip.begin", new JsonObject { ["id"] = id, ["kind"] = "image", ["paste"] = false, ["files"] = new JsonArray(new JsonObject { ["name"] = "bild.png" }) }, default);
        for (var offset = 0; offset < png.Length; offset += ClipPiece)
        {
            var piece = png.AsMemory(offset, Math.Min(ClipPiece, png.Length - offset));
            backend.Clip("screen.clip.chunk", EngineJson(new JsonObject { ["id"] = id, ["index"] = 0, ["offset"] = offset }), piece);
        }

        backend.Clip("screen.clip.end", new JsonObject { ["id"] = id }, default);
    }

    /// <summary>Something was copied on the other computer (any thread): text and pictures go to this computer's clipboard.</summary>
    private void RemoteClipboard(JsonObject data, ReadOnlyMemory<byte> payload)
    {
        if (!IsClipboardOn)
        {
            return;
        }

        switch (data["kind"]?.GetValue<string>())
        {
            case "text":
                var text = Encoding.UTF8.GetString(payload.Span);
                Ui.Post(() => _ = SetLocalAsync(clipboard => clipboard.SetTextAsync(text), "text:" + text, "Text vom anderen PC in der Zwischenablage"));
                break;
            case "image":
                var png = payload.ToArray();
                Ui.Post(() =>
                {
                    try
                    {
                        var bitmap = new Bitmap(new MemoryStream(png));
                        var fingerprint = $"image:{Convert.ToHexString(SHA256.HashData(png))}";
                        _ = SetLocalAsync(clipboard => clipboard.SetBitmapAsync(bitmap), fingerprint, "Bild vom anderen PC in der Zwischenablage");
                    }
                    catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        Log.Warning($"Desk session {_target.DeskId}: a picture from the other computer could not be read: {exception.Message}");
                    }
                });
                break;
        }
    }

    private async Task SetLocalAsync(Func<IClipboard, Task> set, string fingerprint, string note)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        try
        {
            _clipFingerprint = fingerprint;
            await set(clipboard);
            ClipboardNote = note;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException or IOException)
        {
            Log.Warning($"Desk session {_target.DeskId}: clipboard from the other computer: {exception.Message}");
        }
    }

    /// <summary>The window came to the front again: whatever was copied meanwhile goes to the session.</summary>
    private void WindowActivated(object? sender, EventArgs e)
    {
        if (IsEffectivelyVisible)
        {
            Dispatcher.UIThread.Post(() => _ = SyncClipboardAsync());
        }
    }

    // ================================================================= files

    private async Task PickAndSendAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Dateien an den anderen PC senden", AllowMultiple = true });
        var paths = picked.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
        {
            await SendFilesAsync(paths);
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count == 0)
        {
            return;
        }

        if (!CanSendFiles)
        {
            ShowTransfer(_sending is not null ? "Es läuft schon eine Übertragung." : !_capabilities.Files ? "Der andere PC nimmt keine Dateien an." : "Dateien senden ist in dieser Sitzung ausgeschaltet.", null, false);
            return;
        }

        _ = SendFilesAsync(paths);
    }

    /// <summary>Sends these files to the Downloads folder of the other computer and tells how it went (tests call this directly).</summary>
    internal async Task SendFilesAsync(IReadOnlyList<string> paths)
    {
        if (_backend is not { } backend || !_isConnected)
        {
            return;
        }

        if (!CanSendFiles)
        {
            ShowTransfer(_sending is not null ? "Es läuft schon eine Übertragung." : !_capabilities.Files ? "Der andere PC nimmt keine Dateien an." : "Dateien senden ist in dieser Sitzung ausgeschaltet.", null, false);
            return;
        }

        var stop = _sending = new CancellationTokenSource();
        _sendFile.IsEnabled = false;
        ShowTransfer("Sende …", 0, true);
        var progress = new Progress<DeskTransferProgress>(step =>
        {
            var name = step.Count > 1 ? $"{step.Name} ({step.Index + 1} von {step.Count})" : step.Name;
            ShowTransfer($"Sende „{name}“ …", step.Total == 0 ? 100 : step.Sent * 100.0 / step.Total, true);
        });
        try
        {
            var saved = await backend.SendFilesAsync(paths, progress, stop.Token);
            ShowTransfer(saved.Count == 1
                ? $"„{saved[0]}“ liegt im Ordner Downloads des anderen PCs."
                : $"{saved.Count} Dateien liegen im Ordner Downloads des anderen PCs.", null, false);
        }
        catch (BusinessException exception)
        {
            ShowTransfer(exception.Message, null, false);
        }
        catch (OperationCanceledException)
        {
            ShowTransfer("Das Senden wurde abgebrochen.", null, false);
        }
        finally
        {
            _sending = null;
            _sendFile.IsEnabled = _filesOn && _capabilities.Files && !IsViewOnly;
            stop.Dispose();
        }
    }

    // The bar over the picture: the text, the progress while files go (percent, else none), "Abbrechen" while they go.
    private void ShowTransfer(string text, double? percent, bool running)
    {
        _transferText.Text = text;
        _transferProgress.IsVisible = percent is not null;
        _transferProgress.Value = percent ?? 0;
        _transferCancel.IsVisible = running;
        _transferBar.IsVisible = true;
        _transferHide.Stop();
        if (!running)
        {
            _transferHide.Start();
        }
    }
}
