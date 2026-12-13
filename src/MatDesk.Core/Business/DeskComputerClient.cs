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
            ?? throw new BusinessException($"„{NameOf(serverId)}“ hat den Computer nicht zurückgegeben.");

    /// <summary><c>DELETE /app/api/desk/computers/{id}</c>. A computer the server does not know (any more) is what was wanted.</summary>
    public static Task DeleteComputerAsync(Guid serverId, Guid id, CancellationToken cancellationToken = default) =>
        DeleteAsync(serverId, $"{DeskComputerPaths.Computers}/{id:D}", cancellationToken);

    /// <summary><c>PUT /app/api/desk/groups/{id}</c>.</summary>
    public static async Task<DeskComputerGroup> PutGroupAsync(Guid serverId, DeskComputerGroup group, CancellationToken cancellationToken = default) =>
        await SendAsync<DeskComputerGroup>(serverId, HttpMethod.Put, $"{DeskComputerPaths.Groups}/{group.Id:D}", group, cancellationToken)
            ?? throw new BusinessException($"„{NameOf(serverId)}“ hat die Gruppe nicht zurückgegeben.");

    /// <summary><c>DELETE /app/api/desk/groups/{id}</c>: its computers go to "Ohne Gruppe" on the server.</summary>
    public static Task DeleteGroupAsync(Guid serverId, Guid id, CancellationToken cancellationToken = default) =>
        DeleteAsync(serverId, $"{DeskComputerPaths.Groups}/{id:D}", cancellationToken);

    /// <summary><c>PUT /app/api/desk/profiles/{id}</c>: a profile that is the default takes that from every other one.</summary>
    public static async Task<DeskProfile> PutProfileAsync(Guid serverId, DeskProfile profile, CancellationToken cancellationToken = default) =>
        await SendAsync<DeskProfile>(serverId, HttpMethod.Put, $"{DeskComputerPaths.Profiles}/{profile.Id:D}", profile, cancellationToken)
            ?? throw new BusinessException($"„{NameOf(serverId)}“ hat das Profil nicht zurückgegeben.");

    /// <summary><c>DELETE /app/api/desk/profiles/{id}</c>: computers and groups with it fall back to the default.</summary>
    public static Task DeleteProfileAsync(Guid serverId, Guid id, CancellationToken cancellationToken = default) =>
        DeleteAsync(serverId, $"{DeskComputerPaths.Profiles}/{id:D}", cancellationToken);

    /// <summary><c>POST /app/api/desk/computers/import</c>: this computer's earlier entries of the server, once; an entry with a Desk-ID the list has already is skipped. The answer is the whole list.</summary>
    public static async Task<DeskComputerList> ImportAsync(Guid serverId, DeskComputerImport import, CancellationToken cancellationToken = default) =>
        Whole(await SendAsync<DeskComputerList>(serverId, HttpMethod.Post, DeskComputerPaths.Import, import, cancellationToken));

    /// <summary>A refusal of the server (<c>{"error": …}</c> and the status) in words.</summary>
    public static string Refusal(string serverName, string? error, HttpStatusCode status) => error switch
    {
        "too_long" => $"Name oder Notiz sind zu lang für „{serverName}“ (Name höchstens {DeskComputerLimits.MaxName}, Notiz höchstens {DeskComputerLimits.MaxNote} Zeichen).",
        "bad_settings" => $"Diese Einstellungen nimmt „{serverName}“ nicht an.",
        "too_large" => $"Das ist zu viel auf einmal für „{serverName}“ (höchstens {DeskComputerLimits.MaxBodyBytes / 1024} KB je Eintrag, {DeskComputerLimits.MaxImportBytes / (1024 * 1024)} MB beim Übernehmen).",
        "bad_request" => $"„{serverName}“ hat die Angaben nicht angenommen (Name leer oder die Desk-ID ohne neun Ziffern).",
        "unknown_computer" => $"Diesen Computer gibt es bei „{serverName}“ nicht (mehr) – die Liste wird neu geladen.",
        "unknown_group" => $"Diese Gruppe gibt es bei „{serverName}“ nicht (mehr) – die Liste wird neu geladen.",
        "unknown_profile" => $"Dieses Profil gibt es bei „{serverName}“ nicht (mehr) – die Liste wird neu geladen.",
        "too_many" => $"Bei „{serverName}“ ist die Grenze erreicht (höchstens {DeskComputerLimits.MaxComputers} Computer, {DeskComputerLimits.MaxGroups} Gruppen und {DeskComputerLimits.MaxProfiles} Profile je Konto).",
        "not_supported" => $"„{serverName}“ speichert keine Computer.",
        "forbidden" => $"„{serverName}“ lässt diese App die gespeicherten Computer nicht ändern (403).",
        _ when status == HttpStatusCode.NotImplemented => $"„{serverName}“ speichert keine Computer.",
        _ => $"„{serverName}“ hat die Anfrage abgelehnt ({(int)status}).",
    };

    private static DeskComputerList Whole(DeskComputerList? list) =>
        new(list?.Computers ?? [], list?.Groups ?? [], list?.Profiles ?? []);

    private static string NameOf(Guid serverId) => DeskServers.Find(serverId)?.Name ?? "Server";

    private static async Task DeleteAsync(Guid serverId, string path, CancellationToken cancellationToken) =>
        await SendAsync<JsonNode>(serverId, HttpMethod.Delete, path, null, cancellationToken, notFoundIsFine: true);

    private static async Task<T?> SendAsync<T>(Guid serverId, HttpMethod method, string path, object? body, CancellationToken cancellationToken, bool notFoundIsFine = false)
        where T : class
    {
        var (account, token) = DeskServers.RequireSignedIn(serverId);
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
            throw new BusinessException($"Der Server ist unter {account.ServerUrl} nicht erreichbar.");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                DeskServers.MarkSignedOut(account.Id);
                throw new BusinessException($"Dieser Computer ist bei „{account.Name}“ nicht mehr angemeldet – bitte neu anmelden (Einstellungen › Server).");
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
                throw new BusinessException($"„{account.Name}“ hat eine Antwort geschickt, die diese App nicht lesen kann.");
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
