using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// Step 14 A (docs/thixdesk-plan.md, "Abgleich Browser ↔ Desktop-App"): the calls of the saved computers on a desk server that lists the feature <c>computers</c>
/// (<see cref="DeskComputerPaths"/>): the list of the account (computers, groups, profiles), each one made, replaced or deleted, and the one-time import of this computer's
/// earlier MatCloud entries. All with the device token of the account (a 401 signs this computer out there, as every other Desk call does); every refusal of the server comes
/// back as a <see cref="BusinessException"/> in words. Nothing here keeps anything: <see cref="DeskComputerBooks"/> keeps what the server answered.
/// </summary>
public static class DeskComputerClient
{
    /// <summary><c>GET /app/api/desk/computers</c>: the account's whole list.</summary>
    public static async Task<DeskComputerList> ListAsync(Guid serverId, CancellationToken cancellationToken = default) =>
        Whole(await SendAsync<DeskComputerList>(serverId, HttpMethod.Get, DeskComputerPaths.Computers, null, cancellationToken));

    /// <summary><c>PUT /app/api/desk/computers/{id}</c>: makes or replaces the computer; the answer is what the server keeps (name and note cleaned, its stamp).</summary>
    public static async Task<DeskSavedComputer> PutComputerAsync(Guid serverId, DeskSavedComputer computer, CancellationToken cancellationToken = default) =>
        await SendAsync<DeskSavedComputer>(serverId, HttpMethod.Put, $"{DeskComputerPaths.Computers}/{computer.Id:D}", computer, cancellationToken)
            ?? throw new BusinessException(F("„{0}“ hat den Computer nicht zurückgegeben.", "“{0}” didn’t return the computer.", NameOf(serverId)));

    /// <summary><c>DELETE /app/api/desk/computers/{id}</c>. A computer the server does not know (any more) is what was wanted.</summary>
    public static Task DeleteComputerAsync(Guid serverId, Guid id, CancellationToken cancellationToken = default) =>
        DeleteAsync(serverId, $"{DeskComputerPaths.Computers}/{id:D}", cancellationToken);

    /// <summary><c>PUT /app/api/desk/groups/{id}</c>.</summary>
    public static async Task<DeskComputerGroup> PutGroupAsync(Guid serverId, DeskComputerGroup group, CancellationToken cancellationToken = default) =>
        await SendAsync<DeskComputerGroup>(serverId, HttpMethod.Put, $"{DeskComputerPaths.Groups}/{group.Id:D}", group, cancellationToken)
            ?? throw new BusinessException(F("„{0}“ hat die Gruppe nicht zurückgegeben.", "“{0}” didn’t return the group.", NameOf(serverId)));

    /// <summary><c>DELETE /app/api/desk/groups/{id}</c>: its computers go to "Ohne Gruppe" on the server.</summary>
    public static Task DeleteGroupAsync(Guid serverId, Guid id, CancellationToken cancellationToken = default) =>
        DeleteAsync(serverId, $"{DeskComputerPaths.Groups}/{id:D}", cancellationToken);

    /// <summary><c>PUT /app/api/desk/profiles/{id}</c>: a profile that is the default takes that from every other one.</summary>
    public static async Task<DeskProfile> PutProfileAsync(Guid serverId, DeskProfile profile, CancellationToken cancellationToken = default) =>
        await SendAsync<DeskProfile>(serverId, HttpMethod.Put, $"{DeskComputerPaths.Profiles}/{profile.Id:D}", profile, cancellationToken)
            ?? throw new BusinessException(F("„{0}“ hat das Profil nicht zurückgegeben.", "“{0}” didn’t return the profile.", NameOf(serverId)));

    /// <summary><c>DELETE /app/api/desk/profiles/{id}</c>: computers and groups with it fall back to the default.</summary>
    public static Task DeleteProfileAsync(Guid serverId, Guid id, CancellationToken cancellationToken = default) =>
        DeleteAsync(serverId, $"{DeskComputerPaths.Profiles}/{id:D}", cancellationToken);

    /// <summary><c>POST /app/api/desk/computers/import</c>: this computer's earlier entries of the server, once; an entry with a Desk-ID the list has already is skipped. The answer is the whole list.</summary>
    public static async Task<DeskComputerList> ImportAsync(Guid serverId, DeskComputerImport import, CancellationToken cancellationToken = default) =>
        Whole(await SendAsync<DeskComputerList>(serverId, HttpMethod.Post, DeskComputerPaths.Import, import, cancellationToken));

    /// <summary>A refusal of the server (<c>{"error": …}</c> and the status) in words.</summary>
    public static string Refusal(string serverName, string? error, HttpStatusCode status) => error switch
    {
        "too_long" => F("Name oder Notiz sind zu lang für „{0}“ (Name höchstens {1}, Notiz höchstens {2} Zeichen).", "The name or note is too long for “{0}” (name at most {1}, note at most {2} characters).", serverName, DeskComputerLimits.MaxName, DeskComputerLimits.MaxNote),
        "bad_settings" => F("Diese Einstellungen nimmt „{0}“ nicht an.", "“{0}” doesn’t accept these settings.", serverName),
        "too_large" => F("Das ist zu viel auf einmal für „{0}“ (höchstens {1} KB je Eintrag, {2} MB beim Übernehmen).", "That is too much at once for “{0}” (at most {1} KB per entry, {2} MB when importing).", serverName, DeskComputerLimits.MaxBodyBytes / 1024, DeskComputerLimits.MaxImportBytes / (1024 * 1024)),
        "bad_request" => F("„{0}“ hat die Angaben nicht angenommen (Name leer oder die Desk-ID ohne neun Ziffern).", "“{0}” didn’t accept the details (the name is empty or the Desk ID doesn’t have nine digits).", serverName),
        "unknown_computer" => F("Diesen Computer gibt es bei „{0}“ nicht (mehr) – die Liste wird neu geladen.", "This computer doesn’t exist on “{0}” (any more) – the list is being reloaded.", serverName),
        "unknown_group" => F("Diese Gruppe gibt es bei „{0}“ nicht (mehr) – die Liste wird neu geladen.", "This group doesn’t exist on “{0}” (any more) – the list is being reloaded.", serverName),
        "unknown_profile" => F("Dieses Profil gibt es bei „{0}“ nicht (mehr) – die Liste wird neu geladen.", "This profile doesn’t exist on “{0}” (any more) – the list is being reloaded.", serverName),
        "too_many" => F("Bei „{0}“ ist die Grenze erreicht (höchstens {1} Computer, {2} Gruppen und {3} Profile je Konto).", "The limit on “{0}” has been reached (at most {1} computers, {2} groups and {3} profiles per account).", serverName, DeskComputerLimits.MaxComputers, DeskComputerLimits.MaxGroups, DeskComputerLimits.MaxProfiles),
        "not_supported" => F("„{0}“ speichert keine Computer.", "“{0}” doesn’t store computers.", serverName),
        "forbidden" => F("„{0}“ lässt diese App die gespeicherten Computer nicht ändern (403).", "“{0}” doesn’t let this app change the saved computers (403).", serverName),
        _ when status == HttpStatusCode.NotImplemented => F("„{0}“ speichert keine Computer.", "“{0}” doesn’t store computers.", serverName),
        _ => F("„{0}“ hat die Anfrage abgelehnt ({1}).", "“{0}” refused the request ({1}).", serverName, (int)status),
    };

    private static DeskComputerList Whole(DeskComputerList? list) =>
        new(list?.Computers ?? [], list?.Groups ?? [], list?.Profiles ?? []);

    private static string NameOf(Guid serverId) => DeskServers.Find(serverId)?.Name ?? "Server";

    private static async Task DeleteAsync(Guid serverId, string path, CancellationToken cancellationToken) =>
        await SendAsync<JsonNode>(serverId, HttpMethod.Delete, path, null, cancellationToken, notFoundIsFine: true);

    private static async Task<T?> SendAsync<T>(Guid serverId, HttpMethod method, string path, object? body, CancellationToken cancellationToken, bool notFoundIsFine = false)
        where T : class
    {
        var (account, token) = await DeskServers.RequireSignedInAsync(serverId, cancellationToken);
        HttpResponseMessage response;
        try
        {
            using var http = DeskServers.CreateHttp(token);
            http.Timeout = TimeSpan.FromSeconds(30);
            using var request = new HttpRequestMessage(method, account.ServerUrl.TrimEnd('/') + path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType(), options: DeskApi.Json);
            }

            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"Desk server {account.Id} ({method} {path}): {exception.GetType().Name}: {exception.Message}");
            throw new BusinessException(F("Der Server ist unter {0} nicht erreichbar.", "The server can’t be reached at {0}.", account.ServerUrl));
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                DeskServers.MarkSignedOut(account.Id);
                throw new BusinessException(F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden (Einstellungen › Server).", "This computer is no longer signed in to “{0}” – please sign in again (Settings › Server).", account.Name));
            }

            if (response.StatusCode == HttpStatusCode.NotFound && notFoundIsFine)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                var error = await ErrorOfAsync(response, cancellationToken);
                throw new DeskListRefusedException(Refusal(account.Name, error, response.StatusCode), error);
            }

            if (response.StatusCode == HttpStatusCode.NoContent || typeof(T) == typeof(JsonNode))
            {
                return null;
            }

            try
            {
                return await response.Content.ReadFromJsonAsync<T>(DeskApi.Json, cancellationToken);
            }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or HttpRequestException or TaskCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Log.Warning($"Desk server {account.Id} ({method} {path}): unreadable answer: {exception.Message}");
                throw new BusinessException(F("„{0}“ hat eine Antwort geschickt, die diese App nicht lesen kann.", "“{0}” sent an answer this app can’t read.", account.Name));
            }
        }
    }

    private static async Task<string?> ErrorOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken))?["error"]?.GetValue<string>();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
