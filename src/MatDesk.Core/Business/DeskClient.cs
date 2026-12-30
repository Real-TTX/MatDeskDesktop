using System.Net;
using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// The calls of MatDesk to a desk server that are not a session (Desk-API v1): the hosts that wait for this user
/// (<c>/app/api/desk/sessions</c>: their own invitations, devices they may connect to) and a new invitation for a QuickDesk program
/// (<c>/app/api/desk/invites</c>). Both with the device token of the account; a 401 means the server signed this computer out.
/// </summary>
public static class DeskClient
{
    /// <summary>The hosts the signed-in user may see on a server, newest first.</summary>
    public static async Task<IReadOnlyList<DeskSessionEntry>> SessionsAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        var entries = await CallAsync(account, token, http => http.GetFromJsonAsync<List<DeskSessionEntry>>(account.ServerUrl + DeskApi.SessionsPath, DeskApi.Json, cancellationToken), cancellationToken);
        return [.. (entries ?? []).OrderByDescending(entry => entry.Since)];
    }

    /// <summary>
    /// A new invitation: a short code, and where the QuickDesk program comes from for each system. The note is for the supporter
    /// ("Frau Müller"), it shows in the list of waiting hosts. <paramref name="designId"/> (step 16, feature "brand"): the design QuickDesk shows; null = the one the server picks (the
    /// organisation's default) - the app has no list of designs (the Desk-API offers none), so it sends none.
    /// </summary>
    public static async Task<InviteResponse> CreateInviteAsync(Guid serverId, string? note, CancellationToken cancellationToken = default, string? designId = null)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        note = note?.Trim();
        if (note is { Length: > 80 })
        {
            throw new BusinessException(T("Die Notiz ist zu lang (höchstens 80 Zeichen).", "The note is too long (at most 80 characters)."), nameof(InviteRequest.Note));
        }

        var answer = await CallAsync(account, token, async http =>
        {
            using var response = await http.PostAsJsonAsync(account.ServerUrl + DeskApi.InvitesPath, new InviteRequest(note is { Length: > 0 } ? note : null, designId is { Length: > 0 } ? designId : null), DeskApi.Json, cancellationToken);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                throw new BusinessException(await InviteRefusalAsync(account, response, cancellationToken));
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json, cancellationToken);
        }, cancellationToken);
        return answer ?? throw new BusinessException(F("„{0}“ hat keine Einladung geliefert.", "“{0}” didn’t return an invitation.", account.Name));
    }

    /// <summary>
    /// The user's own invitations on a server that still count, newest first (<c>GET /app/api/desk/invites</c>, feature "invites"; a server without it is not asked: empty).
    /// </summary>
    public static async Task<IReadOnlyList<InviteResponse>> InvitesAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        if (!DeskServers.Carries(await DeskServers.InfoAsync(account, cancellationToken), DeskApi.FeatureInvites))
        {
            return [];
        }

        var invites = await CallAsync(account, token, http => http.GetFromJsonAsync<List<InviteResponse>>(account.ServerUrl + DeskApi.InvitesPath, DeskApi.Json, cancellationToken), cancellationToken);
        return [.. (invites ?? []).Where(invite => invite is { Code.Length: > 0 }).OrderByDescending(invite => invite.Created ?? invite.Expires)];
    }

    /// <summary>
    /// Takes one of the user's own invitations back before it runs out (<c>DELETE /app/api/desk/invites/{code}</c>, feature "invites"): its code and its QuickDesk links stop working;
    /// a PC that already waits with it stays in the list. False when the server knows no valid invitation of this user with this code (run out, or deleted elsewhere).
    /// </summary>
    public static async Task<bool> DeleteInviteAsync(Guid serverId, string code, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        var clean = new string(code.Where(char.IsAsciiLetterOrDigit).ToArray());
        if (clean.Length == 0)
        {
            return false;
        }

        return await CallAsync(account, token, async http =>
        {
            using var response = await http.DeleteAsync(account.ServerUrl + DeskApi.InvitesPath + "/" + Uri.EscapeDataString(clean), cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }

            response.EnsureSuccessStatusCode();
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Step 16: the designs the signed-in person may give an invitation (<c>GET /app/api/desk/designs</c>, feature "brand"): ids checked (<see cref="DeskApi.IsDesignId"/>), names cleaned like a
    /// design's name, at most <see cref="DeskApi.MaxDesignChoices"/>, the default first. Empty on a server without designs; a 401 signs this computer out (as every Desk call).
    /// </summary>
    public static async Task<IReadOnlyList<DeskDesignChoice>> DesignsAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        var designs = await CallAsync(account, token, http => http.GetFromJsonAsync<List<DeskDesignChoice>>(account.ServerUrl + DeskApi.DesignsPath, DeskApi.Json, cancellationToken), cancellationToken);
        var clean = new List<DeskDesignChoice>();
        foreach (var design in designs ?? [])
        {
            if (design is null || !DeskApi.IsDesignId(design.Id) || clean.Any(known => known.Id == design.Id))
            {
                continue;
            }

            clean.Add(design with { Name = DeskBrandText.Clean(design.Name, DeskBrandLimits.InternalNameLength) ?? design.Id });
            if (clean.Count == DeskApi.MaxDesignChoices)
            {
                break;
            }
        }

        // one default at most: the first the server marks
        var defaultId = clean.FirstOrDefault(design => design.IsDefault)?.Id;
        return [.. clean.Select(design => design with { IsDefault = design.Id == defaultId }).OrderByDescending(design => design.IsDefault)];
    }

    /// <summary>The server's reason for refusing an invitation, in words: its address cannot go into the name of a QuickDesk file.</summary>
    private static async Task<string> InviteRefusalAsync(DeskServerAccount account, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            error = (await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(cancellationToken))?["error"]?.GetValue<string>();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            // no reason given
        }

        return error switch
        {
            "address_not_https" => F("„{0}“ kann kein QuickDesk-Programm herausgeben: Es braucht die https-Adresse des Servers (beim Server die öffentliche Adresse, MAT_PUBLIC_URL, einstellen).", "“{0}” can’t hand out a QuickDesk program: it needs the server’s https address (set the public address, MAT_PUBLIC_URL, on the server).", account.Name),
            "address_too_long" => F("Die Adresse von „{0}“ ist zu lang für den Namen einer QuickDesk-Datei (beim Server eine kürzere öffentliche Adresse, MAT_PUBLIC_URL, einstellen).", "The address of “{0}” is too long for the name of a QuickDesk file (set a shorter public address, MAT_PUBLIC_URL, on the server).", account.Name),
            "unknown_design" => F("„{0}“ kennt dieses Design nicht (mehr). Erstellen Sie die Einladung ohne Design oder wählen Sie es im Browser neu.", "“{0}” doesn’t know this design (any more). Create the invitation without a design or choose it again in the browser.", account.Name),
            _ => F("„{0}“ hat die Anfrage abgelehnt (400).", "“{0}” refused the request (400).", account.Name),
        };
    }

    /// <summary>The address a QuickDesk program for a system (<c>windows</c>, <c>macos</c> for Apple Silicon, <c>macos-x64</c> for Intel) is loaded from, as the server named it.</summary>
    public static string DownloadAddress(DeskServerAccount account, InviteResponse invite, string os)
    {
        var path = invite.Downloads.TryGetValue(os, out var found) ? found : $"/desk/quick/{invite.Code}/{os}";
        return path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? path : account.ServerUrl + path;
    }


    /// <summary>The longest QuickDesk program that is taken (the Windows program is about 50 MB; a server that sends more is not sending QuickDesk).</summary>
    public const long MaxDownloadBytes = 400L * 1024 * 1024;

    /// <summary>Where a QuickDesk program is saved: the Downloads folder of the user.</summary>
    public static string DownloadsFolder => DownloadsFolderForTests ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Tests save into a folder of their own, never into the user's Downloads.</summary>
    internal static string? DownloadsFolderForTests { get; set; }

    /// <summary>
    /// Loads the QuickDesk program of an invitation for a system into <paramref name="folder"/> and returns the file. The server hands the one signed program out
    /// renamed - its address and the invitation are in the name (<see cref="QuickDeskName"/>) - so the name is kept as the server gave it; a file of that name
    /// that is already there is replaced. The address is open to whoever has the invitation's code, MatDesk's token is not sent along.
    /// </summary>
    public static async Task<string> DownloadQuickDeskAsync(Guid serverId, InviteResponse invite, string os, string folder, CancellationToken cancellationToken = default)
    {
        var account = DeskServers.Require(serverId);
        var address = DownloadAddress(account, invite, os);
        try
        {
            using var http = DeskServers.CreateHttp();
            http.Timeout = TimeSpan.FromMinutes(5);
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new BusinessException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound => F("„{0}“ kennt diese Einladung nicht (mehr) oder dieses System nicht.", "“{0}” doesn’t know this invitation (any more) or this system.", account.Name),
                    HttpStatusCode.Forbidden => F("QuickDesk ist auf „{0}“ ausgeschaltet.", "QuickDesk is turned off on “{0}”.", account.Name),
                    HttpStatusCode.ServiceUnavailable => F("„{0}“ hat das QuickDesk-Programm im Moment nicht (die Veröffentlichung ist nicht erreichbar). Bitte später noch einmal.", "“{0}” doesn’t have the QuickDesk program right now (the release can’t be reached). Please try again later.", account.Name),
                    _ => F("„{0}“ hat das QuickDesk-Programm nicht geliefert ({1}).", "“{0}” didn’t deliver the QuickDesk program ({1}).", account.Name, (int)response.StatusCode),
                });
            }

            var disposition = response.Content.Headers.ContentDisposition;
            var name = Path.GetFileName(disposition?.FileNameStar ?? disposition?.FileName?.Trim('"') ?? "");
            if (!name.StartsWith(QuickDeskName.Prefix, StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new BusinessException(F("„{0}“ hat eine Datei ohne den Namen eines QuickDesk-Programms geliefert.", "“{0}” delivered a file without the name of a QuickDesk program.", account.Name));
            }

            if (response.Content.Headers.ContentLength is > MaxDownloadBytes)
            {
                throw new BusinessException(F("Die Datei von „{0}“ ist zu groß für ein QuickDesk-Programm.", "The file from “{0}” is too large for a QuickDesk program.", account.Name));
            }

            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name);
            var partial = path + ".part";
            await using (var target = File.Create(partial))
            {
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await source.CopyToAsync(target, cancellationToken);
                if (target.Length > MaxDownloadBytes)
                {
                    throw new BusinessException(F("Die Datei von „{0}“ ist zu groß für ein QuickDesk-Programm.", "The file from “{0}” is too large for a QuickDesk program.", account.Name));
                }
            }

            File.Move(partial, path, overwrite: true);
            return path;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"QuickDesk download from {account.ServerUrl}: {exception.GetType().Name}: {exception.Message}");
            throw new BusinessException(exception is IOException or UnauthorizedAccessException
                ? F("Die Datei konnte nicht in {0} gespeichert werden.", "The file couldn’t be saved in {0}.", folder)
                : F("Der Server ist unter {0} nicht erreichbar.", "The server can’t be reached at {0}.", account.ServerUrl));
        }
    }

    // ---- devices of "Unbeaufsichtigter Zugriff" (docs/matdesk-plan.md, step 9.3) ----

    /// <summary>The groups the signed-in user belongs to on a server (for "dieses Gerät gehört der Gruppe ...").</summary>
    public static async Task<IReadOnlyList<DeskGroupEntry>> GroupsAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        return await CallAsync(account, token, http => http.GetFromJsonAsync<List<DeskGroupEntry>>(account.ServerUrl + DeskApi.GroupsPath, DeskApi.Json, cancellationToken), cancellationToken) ?? [];
    }

    /// <summary>The devices this user registered on a server (online or not).</summary>
    public static async Task<IReadOnlyList<DeviceEntry>> DevicesAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        return await CallAsync(account, token, http => http.GetFromJsonAsync<List<DeviceEntry>>(account.ServerUrl + DeskApi.DevicesPath, DeskApi.Json, cancellationToken), cancellationToken) ?? [];
    }

    /// <summary>
    /// Has the server make this computer a device (for the user, or for a group of theirs): the answer carries the Desk-ID and the token the agent attaches with - shown
    /// once, so it goes straight into the setup of the agent and nowhere else. <paramref name="replaceDeskId"/>: the user's own, offline device again (same ID, new token).
    /// </summary>
    public static async Task<DeviceResponse> RegisterDeviceAsync(Guid serverId, string name, string os, Guid? groupId, string? replaceDeskId, string? installId = null, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        var pcKey = PcKeyOf(account);
        var answer = await CallAsync(account, token, async http =>
        {
            using var response = await http.PostAsJsonAsync(account.ServerUrl + DeskApi.DevicesPath, new DeviceRequest(name, os, AppInfo.Version, groupId, replaceDeskId, installId, pcKey), DeskApi.Json, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.NotImplemented or HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
            {
                throw new BusinessException(await DeviceRefusalAsync(account, response, cancellationToken));
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<DeviceResponse>(DeskApi.Json, cancellationToken);
        }, cancellationToken);
        return answer is { AgentToken.Length: > 0 } ? answer : throw new BusinessException(F("„{0}“ hat kein Gerät geliefert.", "“{0}” didn’t return a device.", account.Name));
    }

    /// <summary>Tests: the key of this PC for a server (null: none). The program computes it from the machine id (<see cref="PcKey"/>); nothing is written to the disk for it.</summary>
    internal static Func<Uri, string?>? PcKeyForTests { get; set; }

    /// <summary>The key that makes the server give this PC its fixed Desk-ID (docs/matdesk-plan.md, step 10 C), when the server says <c>pcid</c> - null without a machine id.</summary>
    internal static string? PcKeyOf(DeskServerAccount account) =>
        Uri.TryCreate(account.ServerUrl, UriKind.Absolute, out var server) ? (PcKeyForTests ?? PcKey.Compute)(server) : null;

    /// <summary>Takes a device away on the server (its token stops working). False: the server did not know it (any more) - which is what was wanted.</summary>
    public static async Task<bool> RemoveDeviceAsync(Guid serverId, string deskId, CancellationToken cancellationToken = default)
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        return await CallAsync(account, token, async http =>
        {
            using var response = await http.DeleteAsync(account.ServerUrl + DeskApi.DevicePath(deskId), cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }

            response.EnsureSuccessStatusCode();
            return true;
        }, cancellationToken);
    }

    private static async Task<string> DeviceRefusalAsync(DeskServerAccount account, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            error = (await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(cancellationToken))?["error"]?.GetValue<string>();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            // no reason given
        }

        return error switch
        {
            "too_many_devices" => F("Das Konto hat bei „{0}“ schon so viele PCs für den unbeaufsichtigten Zugriff, wie der Server erlaubt – bitte einen nicht mehr benötigten dort entfernen (Meine Computer › Gerät entfernen).", "The account on “{0}” already has as many PCs for unattended access as the server allows – please remove one you no longer need there (My computers › Remove device).", account.Name),
            "not_allowed" => F("Dein Konto darf bei „{0}“ keinen PC für den unbeaufsichtigten Zugriff einrichten: für den eigenen PC fehlt das Recht „Verbindungen anlegen“, für eine Gruppe „Verbindungen verwalten“ – bitte den Administrator des Servers fragen.", "Your account may not set up a PC for unattended access on “{0}”: for your own PC it lacks the right “Create connections”, for a group “Manage connections” – please ask the server’s administrator.", account.Name),
            "unknown_group" => T("Diese Gruppe gibt es nicht (mehr), oder du gehörst ihr nicht an.", "This group doesn’t exist (any more), or you aren’t a member of it."),
            "unknown_device" => T("Das Gerät kennt der Server nicht (mehr).", "The server doesn’t know this device (any more)."),
            "not_supported" => F("„{0}“ richtet keine PCs für den unbeaufsichtigten Zugriff ein.", "“{0}” doesn’t set up PCs for unattended access.", account.Name),
            _ => F("„{0}“ hat die Anfrage abgelehnt ({1}).", "“{0}” refused the request ({1}).", account.Name, (int)response.StatusCode),
        };
    }

    /// <summary>
    /// Step 13: an anonymous session - <c>POST /api/desk/anonymous</c> WITHOUT a token (this computer is not signed in): the server checks the id (a connected QuickDesk host, never a device), its
    /// setting and its brake, and answers the session, the relay address of its socket and the viewer's ticket (used once, for a minute). Every refusal comes back as a
    /// <see cref="BusinessException"/> in words (<see cref="DeskAnonymousWords.Refusal"/>). Asked anew for every connect: "Neu verbinden" is a new session, with the password again.
    /// </summary>
    public static async Task<AnonymousResponse> AnonymousAsync(Guid serverId, string deskId, string mode, CancellationToken cancellationToken = default)
    {
        var account = DeskServers.Find(serverId) ?? throw new BusinessException(T("Diesen Server gibt es nicht mehr.", "This server no longer exists."));
        try
        {
            using var http = DeskServers.CreateHttp();
            http.Timeout = TimeSpan.FromSeconds(30);
            using var response = await http.PostAsJsonAsync(account.ServerUrl.TrimEnd('/') + DeskApi.AnonymousPath, new AnonymousRequest(deskId, DeskModes.Normalize(mode)), DeskApi.Json, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new BusinessException(DeskAnonymousWords.Refusal(await ErrorOfAsync(response, cancellationToken), response.StatusCode, account.Name));
            }

            var answer = await response.Content.ReadFromJsonAsync<AnonymousResponse>(DeskApi.Json, cancellationToken);
            if (answer is null || string.IsNullOrWhiteSpace(answer.Session) || string.IsNullOrWhiteSpace(answer.Ticket)
                || !Uri.TryCreate(answer.Relay, UriKind.Absolute, out var relay) || relay.Scheme is not ("wss" or "ws"))
            {
                throw new BusinessException(F("„{0}“ hat keine brauchbare Sitzung geliefert.", "“{0}” didn’t return a usable session.", account.Name));
            }

            return answer;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"Desk server {account.Id} (anonymous): {exception.GetType().Name}: {exception.Message}");
            throw new BusinessException(F("Der Server ist unter {0} nicht erreichbar.", "The server can’t be reached at {0}.", account.ServerUrl));
        }
    }

    private static async Task<string?> ErrorOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(cancellationToken))?["error"]?.GetValue<string>();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException or FormatException)
        {
            // no reason given
            return null;
        }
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
            throw new BusinessException(F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden (Einstellungen › Server).", "This computer is no longer signed in to “{0}” – please sign in again (Settings › Server).", account.Name));
        }
        catch (HttpRequestException exception) when (exception.StatusCode is { } status)
        {
            throw new BusinessException(F("„{0}“ hat die Anfrage abgelehnt ({1}).", "“{0}” refused the request ({1}).", account.Name, (int)status));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"Desk server {account.Id}: {exception.GetType().Name}: {exception.Message}");
            throw new BusinessException(F("Der Server ist unter {0} nicht erreichbar.", "The server can’t be reached at {0}.", account.ServerUrl));
        }
    }
}
