using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace MatDesk.Sessions;

/// <summary>
/// The character of a key on Linux. Avalonia 11.3 names none (<see cref="KeyEventArgs.KeySymbol"/>) for a sign without a <see cref="Avalonia.Input.Key"/> of its own: ü, ö, ä, ß, @, €, Cyrillic. It follows
/// the key as text at once, but only while nobody took the key; an accent and its letter (´ then e) come as text alone, without a key.
/// </summary>
public sealed partial class SessionView
{
    private WaitingKey? _waitingKey;

    /// <summary>Whether this keyboard is one of Linux; tests play it on every system.</summary>
    internal static bool TextFollowsKeys { get; set; } = OperatingSystem.IsLinux();

    /// <summary>True: this key goes to the session with the text that follows it (<see cref="TypeText"/>), or without one when none comes.</summary>
    private bool WaitsForText(KeyEventArgs e)
    {
        if (!TextFollowsKeys || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 || KeyMap.KeysymOf(e.PhysicalKey, e.KeySymbol) != 0)
        {
            return false;
        }

        var waiting = _waitingKey = new WaitingKey(e.PhysicalKey);
        Dispatcher.UIThread.Post(() =>
        {
            if (_waitingKey == waiting)
            {
                PressWaitingKey(null);
            }
        }, DispatcherPriority.Send); // before the next key
        return true;
    }

    private void PressWaitingKey(string? text)
    {
        var waiting = _waitingKey!;
        _waitingKey = null;
        SendKey(waiting.Key, text, down: true);
    }

    private void TypeText(TextInputEventArgs e)
    {
        if (!TextFollowsKeys || !_isConnected || _textPanel.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        e.Handled = true;
        if (_waitingKey is not null)
        {
            PressWaitingKey(e.Text);
        }
        else
        {
            Send(new JsonObject { ["t"] = "u", ["text"] = e.Text });
        }
    }

    private sealed class WaitingKey(PhysicalKey key)
    {
        public PhysicalKey Key => key;
    }
}
