using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>The question "Diesen Computer merken?" after a session: which computer, and the name to offer (the one the server knows, else empty).</summary>
public sealed record RememberQuestion(Guid ServerId, string ServerName, string DeskId, string SuggestedName);

/// <summary>
/// "Diesen Computer merken?" (docs/matdesk-plan.md, step 11 C): after a session with a Desk-ID that is not remembered the start page asks once. "Nicht jetzt" remembers nothing - after the next session
/// the question may come again; "Nie fragen" (here and in Einstellungen › Sitzungen) switches it off. The question is kept here (not in the page) so that it is there when the person comes back to the start page.
/// </summary>
public static class RememberPrompt
{
    private static readonly object Gate = new();
    private static RememberQuestion? _pending;

    /// <summary>The question changed (asked, answered, taken back); raised on any thread.</summary>
    public static event Action? Changed;

    public static RememberQuestion? Pending
    {
        get
        {
            lock (Gate)
            {
                return _pending;
            }
        }
    }

    /// <summary>A session that had run ended: asks, unless the person said "nie fragen", the computer is remembered already, or the server is gone.</summary>
    public static async Task SessionEndedAsync(Guid serverId, string deskId, string? knownName, CancellationToken cancellationToken = default)
    {
        if (!SettingsService.Get().AskToRemember || DeskFavorites.Find(serverId, deskId) is not null || DeskComputerBooks.Find(serverId, deskId) is not null || DeskServers.Find(serverId) is not { } account)
        {
            return;
        }

        var name = knownName?.Trim() ?? "";
        if (name.Length == 0 && account.IsSignedIn)
        {
            name = await NameFromServerAsync(serverId, deskId, cancellationToken);
        }

        // asked in the meantime (a second session): the later one replaces the question - one bar, one computer
        lock (Gate)
        {
            _pending = new RememberQuestion(serverId, account.Name, deskId, name);
        }

        Changed?.Invoke();
    }

    /// <summary>"Merken": the computer is remembered under the name (empty: the server's name, else the ID).</summary>
    public static DeskFavorite Accept(string? name)
    {
        var question = Take() ?? throw new BusinessException(T("Es gibt nichts zu merken.", "There is nothing to remember."));
        return DeskFavorites.Save(question.ServerId, question.DeskId, string.IsNullOrWhiteSpace(name) ? question.SuggestedName : name);
    }

    /// <summary>"Merken" for every server: on a server that keeps the list (step 14 A) the entry goes there (and the MatCloud favourite keeps the name), else as <see cref="Accept"/>.</summary>
    public static async Task AcceptAsync(string? name)
    {
        var question = Take() ?? throw new BusinessException(T("Es gibt nichts zu merken.", "There is nothing to remember."));
        await MyComputers.RememberAsync(question.ServerId, question.DeskId, string.IsNullOrWhiteSpace(name) ? question.SuggestedName : name);
    }

    /// <summary>"Nicht jetzt": nothing is remembered and nothing is kept against it.</summary>
    public static void Dismiss() => Take();

    /// <summary>"Nie fragen": the setting goes off (Einstellungen › Sitzungen brings it back).</summary>
    public static void Never()
    {
        Take();
        SettingsService.Update(settings => settings with { AskToRemember = false });
    }

    /// <summary>The computer was remembered by other means (the page): the question is moot.</summary>
    public static void Withdraw(Guid serverId, string deskId)
    {
        lock (Gate)
        {
            if (_pending is not { } pending || pending.ServerId != serverId || pending.DeskId != deskId)
            {
                return;
            }

            _pending = null;
        }

        Changed?.Invoke();
    }

    private static RememberQuestion? Take()
    {
        RememberQuestion? taken;
        lock (Gate)
        {
            taken = _pending;
            _pending = null;
        }

        if (taken is not null)
        {
            Changed?.Invoke();
        }

        return taken;
    }

    // The name the server knows for that ID (a device or a waiting host), looked for quickly - a name is a nicety, not worth a wait.
    private static async Task<string> NameFromServerAsync(Guid serverId, string deskId, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            var entries = await DeskClient.SessionsAsync(serverId, limit.Token);
            return entries.FirstOrDefault(entry => entry.DeskId == deskId)?.Name ?? "";
        }
        catch (Exception exception) when (exception is BusinessException or OperationCanceledException)
        {
            return "";
        }
    }

    /// <summary>Tests: nothing pending.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _pending = null;
        }
    }
}
