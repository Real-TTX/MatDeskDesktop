using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>What became of a text this computer sent: <paramref name="Arrived"/>, or not - <paramref name="Reason"/> says why (<see cref="DeskTextRefusals"/>; null: nothing answered, or the session ended).</summary>
public sealed record DeskTextAnswer(string Id, bool Arrived, string? Reason = null);

/// <summary>
/// Step 17 C: text to and from the person at a host that can only be watched (<c>desk.text</c>, <c>desk.textState</c>; <see cref="DeskTexts"/>). A message, not a clipboard: the view shows it, and it reaches
/// a clipboard only with a click - there with a tap of the person there. The hello says that this viewer takes texts; one is sent only while <see cref="DeskCapabilities.Text"/> says that both the other
/// device and the server know them. An anonymous session has none. What somebody wrote is never logged.
/// </summary>
public sealed partial class DeskScreen
{
    /// <summary>How long a text waits for its answer before the view says that it did not arrive.</summary>
    internal static TimeSpan TextAnswerTime { get; set; } = DeskTexts.AnswerTime;

    // The texts that wait for their answer; each attempt has a token of its own (a text sent again keeps its id).
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _textsUnderWay = new();

    /// <summary>
    /// Sends a text. The answer - or that none came - is <see cref="DeskScreenCallbacks.TextAnswered"/>. False: nothing was sent (the session is not open, texts are not taken, or this one is empty or too long).
    /// </summary>
    public bool SendText(string id, string text)
    {
        var clean = DeskTexts.Clean(text);
        if (Phase != DeskPhase.Open || !_capabilities.Text || !DeskTexts.IsId(id) || DeskTexts.Refusal(clean) is not null)
        {
            return false;
        }

        var attempt = new CancellationTokenSource();
        _textsUnderWay.AddOrUpdate(id, attempt, (_, former) =>
        {
            former.Cancel();
            return attempt;
        });
        Post(DeskOps.Text, ToData(new DeskText(_session, id, clean)));
        _ = GiveUpTextAsync(id, attempt.Token);
        return true;
    }

    private async Task GiveUpTextAsync(string id, CancellationToken answered)
    {
        try
        {
            await Task.Delay(TextAnswerTime, answered);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        SettleText(id, arrived: false);
    }

    // The first word about a text counts: an answer after the time ran out still says that it arrived (the view takes it), a second one changes nothing here.
    private void SettleText(string id, bool arrived, string? reason = null)
    {
        if (_textsUnderWay.TryRemove(id, out var attempt))
        {
            attempt.Cancel();
        }

        _callbacks.TextAnswered?.Invoke(new DeskTextAnswer(id, arrived, reason));
    }

    // desk.text: answered at once, shown by the view - once, however often it comes (a text whose answer got lost is sent again with the same id).
    private void TextCame(JsonObject data)
    {
        var text = DeskTexts.Clean(DeskTexts.Read(data, "text"));
        if (_target.Anonymous || DeskTexts.Read(data, "id") is not { } id || !DeskTexts.IsId(id) || DeskTexts.Refusal(text) is not null)
        {
            return;
        }

        _callbacks.TextReceived?.Invoke(new DeskText(_session, id, text));
        Post(DeskOps.TextState, ToData(new DeskTextState(_session, id, DeskTextStates.Received)));
    }

    // desk.textState: what became of a text of this computer.
    private void TextAnswered(JsonObject data)
    {
        if (DeskTexts.Read(data, "id") is not { } id || !DeskTexts.IsId(id))
        {
            return;
        }

        var arrived = DeskTexts.Read(data, "state") == DeskTextStates.Received;
        SettleText(id, arrived, arrived ? null : DeskTexts.Read(data, "reason"));
    }

    // The session is over: what still waited did not arrive.
    private void EndTexts()
    {
        foreach (var id in _textsUnderWay.Keys)
        {
            SettleText(id, arrived: false);
        }
    }
}
