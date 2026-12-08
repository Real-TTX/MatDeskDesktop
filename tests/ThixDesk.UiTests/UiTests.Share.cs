using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Sessions;
using ThixDesk.Tests;

namespace ThixDesk.UiTests;

/// <summary>The session's "Austausch": clipboard, sound and files (docs/thixdesk-plan.md, step 9.2 and 9.5) against the fake host.</summary>
public sealed partial class UiTests
{
    // A session with the picture open; the host has said nothing about what it allows yet.
    private static (MainWindow Window, SessionView View, System.Net.WebSockets.WebSocket Far, string Session) OpenSession(FakeDeskScreenServer screenServer)
    {
        SampleData.Create();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC"));
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected, window);
        return (window, view, far, session);
    }

    private static void HostAllows(System.Net.WebSockets.WebSocket far, Window window, string session, bool clipboard, bool files, bool audio) =>
        Pump(FakeDeskScreenServer.Send(far, DeskSessionOps.Features, JsonSerializer.SerializeToNode(
            new DeskSessionFeatures(session, clipboard, files, audio, 1L << 30, 20), DeskApi.Json)!.AsObject()), window);

    [AvaloniaFact]
    public void The_switches_of_a_session_follow_what_the_host_allows_and_start_from_the_settings()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (window, view, far, session) = OpenSession(screenServer);
        var (share, clipboard, sound, files, send) = view.ShareControls;

        // The host has not said anything: nothing can be switched on, and the switches say why.
        Assert.True(share.IsVisible);
        Assert.All(new[] { clipboard, sound, files }, toggle => Assert.False(toggle.IsEnabled));
        Assert.False(send.IsEnabled);
        Assert.Equal(DeskCapabilities.None, view.Capabilities);

        // The host allows all three: the clipboard and files are on (the settings), the sound is off (its default).
        HostAllows(far, window, session, clipboard: true, files: true, audio: true);
        WaitFor(() => view.Capabilities.Clipboard, window);
        Assert.Equal((true, true, true), (clipboard.IsEnabled, sound.IsEnabled, files.IsEnabled));
        Assert.Equal((true, false, true), (clipboard.IsChecked == true, sound.IsChecked == true, files.IsChecked == true));
        Assert.True(send.IsEnabled);
        Assert.True(view.IsClipboardOn);
        Assert.False(view.IsSoundOn);

        // The person at the host switches files off: the switch is greyed out and off, "Datei senden" cannot be used.
        HostAllows(far, window, session, clipboard: true, files: false, audio: true);
        WaitFor(() => !view.Capabilities.Files, window);
        Assert.False(files.IsEnabled);
        Assert.False(files.IsChecked == true);
        Assert.False(send.IsEnabled);

        // And back: the user's own choice (on) is kept.
        HostAllows(far, window, session, clipboard: true, files: true, audio: true);
        WaitFor(() => view.Capabilities.Files, window);
        Assert.True(files.IsChecked == true);
        Assert.True(send.IsEnabled);

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_defaults_of_the_settings_decide_the_switches_of_a_new_session()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { SessionClipboard = false, SessionSound = true, SessionFiles = false });
        var (window, view, far, session) = OpenSession(screenServer);

        // The wish for sound goes to the host as soon as it allows it - as PCM and as a JSON boolean.
        HostAllows(far, window, session, clipboard: true, files: true, audio: true);
        var (op, asked) = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(("screen.audio", true, "pcm"), (op, asked["on"]!.GetValue<bool>(), asked["codec"]!.GetValue<string>()));
        var (_, clipboard, sound, files, send) = view.ShareControls;
        Assert.Equal((false, true, false), (clipboard.IsChecked == true, sound.IsChecked == true, files.IsChecked == true));
        Assert.False(send.IsEnabled);

        // Switching the sound off in the session tells the host.
        sound.IsChecked = false;
        var off = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(("screen.audio", false), (off.Op, off.Data["on"]!.GetValue<bool>()));

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void Files_go_to_the_host_with_a_bar_over_the_picture_and_the_host_confirms_the_names()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (window, view, far, session) = OpenSession(screenServer);
        HostAllows(far, window, session, clipboard: false, files: true, audio: false);
        WaitFor(() => view.Capabilities.Files, window);
        var path = Path.Combine(data.Folder, "Rechnung.pdf");
        File.WriteAllBytes(path, new byte[70_000]);

        var sending = view.SendFilesAsync([path]);
        var begin = Pump(FakeDeskScreenServer.ReceiveWithPayload(far), window);
        Assert.Equal(("screen.clip.begin", DeskSessionOps.ToDownloads), (begin.Op, begin.Data["to"]!.GetValue<string>()));
        var chunk = Pump(FakeDeskScreenServer.ReceiveWithPayload(far), window);
        Assert.Equal(("screen.clip.chunk", 70_000), (chunk.Op, chunk.Payload.Length));
        Assert.Equal("screen.clip.end", Pump(FakeDeskScreenServer.ReceiveWithPayload(far), window).Op);
        Assert.True(view.IsSendingFiles);

        Pump(FakeDeskScreenServer.Send(far, DeskSessionOps.FileDone, new()
        {
            ["session"] = session,
            ["id"] = begin.Data["id"]!.GetValue<string>(),
            ["files"] = new JsonArray(new JsonObject { ["name"] = "Rechnung (2).pdf", ["size"] = 70_000 }),
        }), window);
        Pump(sending, window);

        Assert.Equal("„Rechnung (2).pdf“ liegt im Ordner Downloads des anderen PCs.", view.TransferText);
        Assert.False(view.IsSendingFiles);
        Save(window, "session-files");

        // A refusal is a sentence in the same bar.
        var second = view.SendFilesAsync([path]);
        var again = Pump(FakeDeskScreenServer.ReceiveWithPayload(far), window);
        Pump(FakeDeskScreenServer.Send(far, DeskSessionOps.FileFailed, new() { ["session"] = session, ["id"] = again.Data["id"]!.GetValue<string>(), ["reason"] = DeskFileRefusals.Off, ["message"] = "off" }), window);
        Pump(second, window);
        Assert.Contains("abgeschaltet", view.TransferText);

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void Text_copied_at_the_host_lands_on_this_computers_clipboard_only_while_the_clipboard_is_shared()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (window, view, far, session) = OpenSession(screenServer);
        HostAllows(far, window, session, clipboard: true, files: false, audio: false);
        WaitFor(() => view.Capabilities.Clipboard, window);
        var clipboard = window.Clipboard!;

        Pump(FakeDeskScreenServer.Send(far, "screen.clip", new() { ["session"] = session, ["kind"] = "text" }, "Vom Kunden kopiert"u8.ToArray()), window);
        WaitFor(() => view.ClipboardNote.StartsWith("Text vom anderen PC", StringComparison.Ordinal), window);
        Assert.Equal("Vom Kunden kopiert", Pump(clipboard.TryGetTextAsync(), window));

        // Switched off here: what the host copies stays at the host.
        view.ShareControls.Clipboard.IsChecked = false;
        Pump(FakeDeskScreenServer.Send(far, "screen.clip", new() { ["session"] = session, ["kind"] = "text" }, "Geheim"u8.ToArray()), window);
        Settle(window);
        Assert.Equal("Vom Kunden kopiert", Pump(clipboard.TryGetTextAsync(), window));

        // This computer's own text goes to the host once the switch is on again.
        Pump(clipboard.SetTextAsync("Vom Support kopiert"), window);
        view.ShareControls.Clipboard.IsChecked = true;
        var set = Pump(FakeDeskScreenServer.ReceiveWithPayload(far), window);
        Assert.Equal(("screen.clip.set", "Vom Support kopiert"), (set.Op, System.Text.Encoding.UTF8.GetString(set.Payload)));

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }
}
