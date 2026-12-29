using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// The keyboard of Linux in a remote desktop: Avalonia names no sign for ü, @ or € there; it follows its key as text, and an accent with its
/// letter is text alone. Everything arrives, and every key that went down comes up again with the same sign.
/// </summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void The_signs_of_a_keyboard_of_Linux_reach_the_session()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        using var linux = new LinuxKeyboard();
        var (window, view, far, _) = OpenSession(screenServer);
        view.FocusScreen();
        Settle(window);

        // ü has a key and a text; held down it repeats; its release has no sign.
        KeyDown(window, PhysicalKey.BracketLeft, text: "ü");
        KeyDown(window, PhysicalKey.BracketLeft, text: "ü");
        KeyUp(window, PhysicalKey.BracketLeft);
        Assert.Equal(["1A down FC", "1A down FC", "1A up FC"], Sent(far, window, 3));

        // AltGr+Q is @; AltGr goes up first, so the release says "q".
        KeyDown(window, PhysicalKey.AltRight);
        KeyDown(window, PhysicalKey.Q, text: "@");
        KeyUp(window, PhysicalKey.AltRight);
        KeyUp(window, PhysicalKey.Q, symbol: "q");
        Assert.Equal(["38 down FE03", "10 down 40", "38 up FE03", "10 up 40"], Sent(far, window, 4));

        // ´ then e: the desktop makes é of them, without a key of its own; what comes up afterwards never went down there.
        KeyDown(window, PhysicalKey.None, text: "é");
        KeyUp(window, PhysicalKey.Equal);
        KeyUp(window, PhysicalKey.E, symbol: "e");
        Assert.Equal(["text é"], Sent(far, window, 1));

        // A letter Avalonia names, and Ctrl with one it does not: at once, as on every system. A key without any text: the key alone.
        KeyDown(window, PhysicalKey.A, symbol: "a", text: "a");
        KeyUp(window, PhysicalKey.A, symbol: "a");
        KeyDown(window, PhysicalKey.BracketLeft, modifiers: KeyModifiers.Control);
        KeyUp(window, PhysicalKey.BracketLeft, modifiers: KeyModifiers.Control);
        KeyDown(window, PhysicalKey.Equal);
        KeyUp(window, PhysicalKey.Equal);
        Assert.Equal(["1E down 61", "1E up 61", "1A down 0", "1A up 0", "0D down 0", "0D up 0"], Sent(far, window, 6));
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    /// <summary>A key as X11 brings it: the event, and its text only when nobody took the event.</summary>
    private static void KeyDown(Window window, PhysicalKey key, string? symbol = null, string? text = null, KeyModifiers modifiers = KeyModifiers.None)
    {
        var focused = (InputElement)window.FocusManager!.GetFocusedElement()!;
        var press = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, PhysicalKey = key, KeySymbol = symbol, KeyModifiers = modifiers };
        focused.RaiseEvent(press);
        if (!press.Handled && text is not null)
        {
            focused.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static void KeyUp(Window window, PhysicalKey key, string? symbol = null, KeyModifiers modifiers = KeyModifiers.None) =>
        ((InputElement)window.FocusManager!.GetFocusedElement()!).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, PhysicalKey = key, KeySymbol = symbol, KeyModifiers = modifiers });

    /// <summary>The next keys the host gets: scancode, direction, sign - or a text.</summary>
    private static List<string> Sent(System.Net.WebSockets.WebSocket far, Window window, int count)
    {
        var sent = new List<string>();
        while (sent.Count < count)
        {
            var (op, input) = Pump(FakeDeskScreenServer.Receive(far), window);
            if (op == "screen.input" && input["t"]!.GetValue<string>() is "k" or "u")
            {
                sent.Add(input["t"]!.GetValue<string>() == "u" ? $"text {input["text"]}" : $"{Whole(input, "s"):X2} {(input["d"]!.GetValue<bool>() ? "down" : "up")} {Whole(input, "ks"):X}");
            }
        }

        return sent;
    }

    private sealed class LinuxKeyboard : IDisposable
    {
        public LinuxKeyboard() => SessionView.TextFollowsKeys = true;

        public void Dispose() => SessionView.TextFollowsKeys = OperatingSystem.IsLinux();
    }
}
