using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 17 C of docs/thixdesk-plan.md in Matgate: "Text senden" in the session with a phone - there only while the phone and the server take texts; a text goes with "Senden" or Strg+Eingabe and says what
/// became of it; one that comes opens the panel and reaches the clipboard only with "Kopieren"; what came stays to be copied when the session is over.
/// </summary>
public sealed partial class UiTests
{
    private static void SayTexts(System.Net.WebSockets.WebSocket far, string session, bool text, Avalonia.Controls.Window window) =>
        Pump(FakeDeskScreenServer.Send(far, DeskSessionOps.Features, JsonSerializer.SerializeToNode(new DeskSessionFeatures(session, false, false, false, 0, 0) { Text = text }, DeskApi.Json)!.AsObject()), window);

    [AvaloniaFact]
    public void A_session_with_a_phone_sends_and_shows_texts()
    {
        using var data = new TestData();
        var account = SignedInFake(FakeWithPhone());
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        using var screenServer = FakeDeskScreenServer.Install();
        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, WaitingPhoneId, "iPhone Frau Müller") { Mode = DeskModes.View, HostKind = "quick", HostViewOnly = true, HostDevice = DeskDevices.Phone });
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.View }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 390, ["height"] = 844 }), window);
        WaitFor(() => view.IsConnected, window);
        Pump(SendTile(far), window);
        Assert.Equal("screen.ack", Pump(FakeDeskScreenServer.Receive(far), window).Op);

        // not before the phone says that it takes texts
        var (open, panel, input, send) = view.TextControls;
        Assert.False(open.IsVisible);
        SayTexts(far, session, text: true, window);
        WaitFor(() => open.IsEffectivelyVisible, window);
        Assert.False(panel.IsVisible);
        Click(open);
        Settle(window);
        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(input.IsFocused);
        Assert.False(send.IsEnabled);

        // typed, sent, arrived
        input.Text = "https://example.com/hilfe";
        Settle(window);
        Assert.True(send.IsEnabled);
        Click(send);
        var sent = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal((DeskOps.Text, "https://example.com/hilfe"), (sent.Op, sent.Data["text"]!.GetValue<string>()));
        Assert.Equal(["Wird gesendet …: https://example.com/hilfe"], view.TextRows);
        Assert.Equal("", input.Text);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.TextState, new() { ["session"] = session, ["id"] = sent.Data["id"]!.GetValue<string>(), ["state"] = DeskTextStates.Received }), window);
        WaitFor(() => view.TextRows[0].StartsWith("Angekommen", StringComparison.Ordinal), window);
        Assert.False(view.TextActions[0].IsVisible);

        // Strg+Eingabe sends as well; turned down it can go again with the same id
        input.Focus();
        input.Text = "Zweiter Text";
        Settle(window);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        sent = Pump(FakeDeskScreenServer.Receive(far), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.TextState, new() { ["session"] = session, ["id"] = sent.Data["id"]!.GetValue<string>(), ["state"] = DeskTextStates.Refused, ["reason"] = DeskTextRefusals.TooMany }), window);
        WaitFor(() => view.TextRows[1].StartsWith(DeskTextWords.Failed(DeskTextRefusals.TooMany), StringComparison.Ordinal), window);
        Settle(window);
        Click(view.TextActions[1]);
        var again = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal((DeskOps.Text, sent.Data["id"]!.GetValue<string>()), (again.Op, again.Data["id"]!.GetValue<string>()));
        Pump(FakeDeskScreenServer.Send(far, DeskOps.TextState, new() { ["session"] = session, ["id"] = sent.Data["id"]!.GetValue<string>(), ["state"] = DeskTextStates.Received }), window);
        WaitFor(() => view.TextRows[1].StartsWith("Angekommen", StringComparison.Ordinal), window);

        // too long: said, not sent
        input.Text = new string('x', DeskTexts.MaxLength + 3);
        Settle(window);
        Assert.False(send.IsEnabled);
        Assert.Contains("3 Zeichen zu viel", TextOf(panel));
        input.Text = "";

        // Esc closes the panel; a text that comes opens it again, once, and is on no clipboard before the click
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle(window);
        Assert.False(panel.IsVisible);
        Pump(window.Clipboard!.SetTextAsync("vorher"), window);
        for (var time = 0; time < 2; time++)
        {
            Pump(FakeDeskScreenServer.Send(far, DeskOps.Text, new() { ["session"] = session, ["id"] = "p-1", ["text"] = "Seriennummer\n4711" }), window);
            Assert.Equal(DeskOps.TextState, Pump(FakeDeskScreenServer.Receive(far), window).Op);
        }

        WaitFor(() => panel.IsEffectivelyVisible, window);
        Settle(window);
        Assert.Equal("Vom anderen Gerät: Seriennummer\n4711", Assert.Single(view.TextRows.Skip(2)));
        Assert.False(input.IsFocused, "whoever types somewhere goes on there");
        Assert.Equal("vorher", Pump(window.Clipboard!.TryGetTextAsync(), window));
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            Settle(window);
            Save(window, $"session-phone-text-{theme}");
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Click(view.TextActions[2]);
        WaitFor(() => Pump(window.Clipboard!.TryGetTextAsync(), window) == "Seriennummer\n4711", window);

        // the panel stays inside the picture, however much there is in it
        for (var number = 0; number < 12; number++)
        {
            Pump(FakeDeskScreenServer.Send(far, DeskOps.Text, new() { ["session"] = session, ["id"] = $"q-{number}", ["text"] = $"Zeile {number}\nund noch eine" }), window);
            Assert.Equal(DeskOps.TextState, Pump(FakeDeskScreenServer.Receive(far), window).Op);
        }

        WaitFor(() => view.TextRows.Count == 15, window);
        Settle(window);
        var top = panel.TranslatePoint(default, view)!.Value.Y;
        Assert.True(top >= view.BarHost.Bounds.Bottom, $"the panel begins below the bar: {top}");
        Assert.True(send.IsEffectivelyVisible && send.TranslatePoint(new Point(0, send.Bounds.Height), view)!.Value.Y <= view.Bounds.Height);
        Save(window, "session-phone-text-many");

        // the session ends: nothing goes any more, what came can still be copied
        Pump(far.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", CancellationToken.None), window);
        WaitFor(() => view.CanReconnect, window);
        Settle(window);
        input.Text = "zu spät";
        Settle(window);
        Assert.False(send.IsEnabled);
        Assert.True(open.IsVisible);
        Assert.True(view.TextActions[2].IsEnabled);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_with_a_pc_has_no_texts()
    {
        using var data = new TestData();
        var account = SignedInFake(FakeWithPhone());
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        using var screenServer = FakeDeskScreenServer.Install();
        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, WaitingPcId, "MUELLER-PC") { Mode = DeskModes.View });
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.View }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 390, ["height"] = 844 }), window);
        WaitFor(() => view.IsConnected, window);
        Pump(FakeDeskScreenServer.Send(far, DeskSessionOps.Features, new JsonObject { ["session"] = session, ["clipboard"] = true, ["files"] = true, ["audio"] = false, ["maxFileBytes"] = 1, ["maxFiles"] = 1 }), window);
        WaitFor(() => view.Capabilities.Clipboard, window);
        Settle(window);
        Assert.False(view.TextControls.Open.IsVisible);
        Assert.False(view.FullTextButton.IsVisible);
        Assert.False(view.TextControls.Panel.IsVisible);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }
}
