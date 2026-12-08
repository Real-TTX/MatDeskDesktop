using System.Net;
using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Business;

/// <summary>
/// The calls of ThixDesk to a desk server that are not a session (Desk-API v1): the hosts that wait for this user
/// (<c>/app/api/desk/sessions</c>: their own invitations, devices they may connect to) and a new invitation for a QuickDesk program
/// (<c>/app/api/desk/invites</c>). Both with the device token of the account; a 401 means the server signed this computer out.
/// </summary>
public static class DeskClient
{
    /// <summary>The hosts the signed-in user may see on a server, newest first.</summary>
    public static async Task<IReadOnlyList<DeskSessionEntry>> SessionsAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var (account, token) = DeskServers.RequireSignedIn(serverId);
        var entries = await CallAsync(account, token, http => http.GetFromJsonAsync<List<DeskSessionEntry>>(account.ServerUrl + DeskApi.SessionsPath, DeskApi.Json, cancellationToken), cancellationToken);
        return [.. (entries ?? []).OrderByDescending(entry => entry.Since)];
    }

    /// <summary>
    /// A new invitation: a short code, and where the QuickDesk program comes from for each system. The note is for the supporter
    /// ("Frau Müller"), it shows in the list of waiting hosts.
    /// </summary>
    public static async Task<InviteResponse> CreateInviteAsync(Guid serverId, string? note, CancellationToken cancellationToken = default)
    {
        var (account, token) = DeskServers.RequireSignedIn(serverId);
        note = note?.Trim();
        if (note is { Length: > 80 })
        {
            throw new BusinessException("Die Notiz ist zu lang (höchstens 80 Zeichen).", nameof(InviteRequest.Note));
        }

        var answer = await CallAsync(account, token, async http =>
        {
            using var response = await http.PostAsJsonAsync(account.ServerUrl + DeskApi.InvitesPath, new InviteRequest(note is { Length: > 0 } ? note : null), DeskApi.Json, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json, cancellationToken);
        }, cancellationToken);
        return answer ?? throw new BusinessException($"„{account.Name}“ hat keine Einladung geliefert.");
    }

    /// <summary>The address a QuickDesk program for a system (<c>windows</c> or <c>macos</c>) is loaded from, as the server named it.</summary>
    public static string DownloadAddress(DeskServerAccount account, InviteResponse invite, string os)
    {
        var path = invite.Downloads.TryGetValue(os, out var found) ? found : $"/desk/quick/{invite.Code}/{os}";
        return path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? path : account.ServerUrl + path;
    }

    private static async Task<T?> CallAsync<T>(DeskServerAccount account, string token, Func<HttpClient, Task<T?>> call, CancellationToken cancellationToken)
    {
        try
        {
            using var http = DeskServers.CreateHttp(token);
            http.Timeout = TimeSpan.FromSeconds(30);
            return await call(http);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            DeskServers.MarkSignedOut(account.Id);
            throw new BusinessException($"Dieser Computer ist bei „{account.Name}“ nicht mehr angemeldet – bitte neu anmelden (Einstellungen › Server).");
        }
        catch (HttpRequestException exception) when (exception.StatusCode is { } status)
        {
            throw new BusinessException($"„{account.Name}“ hat die Anfrage abgelehnt ({(int)status}).");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"Desk server {account.Id}: {exception.GetType().Name}: {exception.Message}");
            throw new BusinessException($"Der Server ist unter {account.ServerUrl} nicht erreichbar.");
        }
    }
}
