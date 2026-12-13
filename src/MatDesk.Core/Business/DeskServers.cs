using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>What a server answered at <c>/app/api/desk/info</c>: a desk server (with its info) or not (with the reason in German).</summary>
public sealed record DeskServerCheck(DeskInfo? Info, string Message)
{
    public bool IsDeskServer => Info is not null;
}

/// <summary>
/// The desk servers this computer knows (Matgate, MatDesk; docs/matdesk-plan.md in Matgate). An account is found by
/// <c>GET /app/api/desk/info</c> (a server without <c>api &gt;= 1</c> is refused), signed in through the browser (<c>/app/authorize</c>
/// with PKCE and <c>client_id=matdesk</c>, back to 127.0.0.1, a device token for this computer) and kept in the settings; the token
/// lives in the vault (<see cref="TokenStore"/>: DPAPI / Keychain). One account is the default.
/// </summary>
public static class DeskServers
{
    public const string ClientId = "thixdesk"; // the id the servers know this app by (MatPhoto, MatPaper, MatDo, MatBill, MatGate/MatDesk register it): it stays

    private static Func<HttpMessageHandler>? _handlerForTests;
    private static readonly Dictionary<string, (long At, DeskInfo Info)> InfoCache = [];
    private static readonly object InfoGate = new();

    internal static Func<HttpMessageHandler>? HandlerForTests
    {
        get => _handlerForTests;
        set
        {
            _handlerForTests = value;
            ForgetInfo();
        }
    }

    /// <summary>What a server said of itself, kept for twenty seconds (the start page asks which modes and features it carries every time it is shown).</summary>
    public static async Task<DeskInfo?> InfoAsync(DeskServerAccount account, CancellationToken cancellationToken = default)
    {
        lock (InfoGate)
        {
            if (InfoCache.TryGetValue(account.ServerUrl, out var known) && Environment.TickCount64 - known.At < 20_000)
            {
                return known.Info;
            }
        }

        var check = await CheckAsync(account.ServerUrl, cancellationToken);
        if (check.Info is { } info)
        {
            lock (InfoGate)
            {
                InfoCache[account.ServerUrl] = (Environment.TickCount64, info);
            }
        }

        return check.Info;
    }

    /// <summary>Whether a server's info lists a feature (<see cref="DeskApi.FeatureViewMode"/>, ...).</summary>
    public static bool Carries(DeskInfo? info, string feature) => info?.Features?.Contains(feature) == true;

    internal static void ForgetInfo()
    {
        lock (InfoGate)
        {
            InfoCache.Clear();
        }
    }

    // ---- The built-in master server ----

    /// <summary>The master server (desk.matcloud.info, a MatDesk; before step 13 desk.thixapps.de) that every MatDesk has as an account; the same constant QuickDesk connects to.</summary>
    public const string MasterUrl = QuickDeskName.MasterUrl;

    /// <summary>The id the master gets when MatDesk adds it: the same on every computer, so MatCloud sees one account and not one per computer.</summary>
    public static readonly Guid MasterId = Guid.Parse("4d3a7c51-6e2b-4f0d-9a1c-de5c0de5a001");

    /// <summary>
    /// The change stamp of a master that MatDesk added by itself: an early, fixed one, so that a rename made on another computer is always newer than
    /// the master a fresh computer adds (a fresh start must not overwrite it in MatCloud).
    /// </summary>
    internal static readonly DateTimeOffset MasterAddedStamp = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The address of the master in use: <see cref="MasterUrl"/>. Tests point it at a fake address (served by their handler) or set it to null - then there is no
    /// master at all, as it would be when it could not be added (the "kein Server" states).
    /// </summary>
    public static string? MasterAddress { get; internal set; } = MasterUrl;

    /// <summary>
    /// The addresses the master had before (<see cref="QuickDeskName.FormerMasterUrls"/>: desk.thixapps.de). An account with one of them IS the master and is moved to <see cref="MasterAddress"/>
    /// by <see cref="EnsureMaster"/>. Tests point it at stand-ins.
    /// </summary>
    public static IReadOnlyList<string> FormerMasterAddresses { get; internal set; } = QuickDeskName.FormerMasterUrls;

    /// <summary>"desk.matcloud.info": the host of the master, its first name and the name in its messages.</summary>
    public static string MasterHost => MasterAddress is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : "desk.matcloud.info";

    /// <summary>
    /// Whether an account is the built-in master: the one with the master's address - or one it had before (<see cref="FormerMasterAddresses"/>, until <see cref="EnsureMaster"/> moves it) -,
    /// whatever its id (one typed in by hand before is the master too).
    /// </summary>
    public static bool IsMaster(DeskServerAccount? account) => account is not null && IsMasterAddress(account.ServerUrl);

    /// <summary>The address is the master's or one the master had before (none while there is no master).</summary>
    public static bool IsMasterAddress(string? serverUrl) =>
        MasterAddress is { } url && serverUrl is not null
        && (string.Equals(serverUrl.TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase) || IsFormerMasterAddress(serverUrl));

    /// <summary>The address is one the master had before (desk.thixapps.de).</summary>
    public static bool IsFormerMasterAddress(string? serverUrl) =>
        MasterAddress is not null && serverUrl is not null && FormerMasterAddresses.Any(former => string.Equals(serverUrl.TrimEnd('/'), former.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    public static bool IsMaster(Guid id) => IsMaster(Find(id));

    /// <summary>The master account; null only when it could not be added (or a test left it out).</summary>
    public static DeskServerAccount? Master() => Accounts().FirstOrDefault(IsMaster);

    /// <summary>
    /// Makes sure the master is there - at every start, after a pull of MatCloud. Adds it when no account has its address (kind MatDesk, no network: kind and
    /// version are filled in later by <see cref="RefreshMasterAsync"/>), with <see cref="MasterId"/> and the early <see cref="MasterAddedStamp"/>; an account
    /// with that address under another id IS the master (no second one). A chosen default stays. A default that is missing or points nowhere becomes what
    /// <see cref="Default"/> showed: the master once it is there - but when the master is added now to settings that already have servers (a MatDesk before
    /// the master, whose default was removed), the first account, the one that version showed as "Standard". One rule with <see cref="Default"/> and
    /// <see cref="Delete"/>: what a session shows is what the next start shows. Under every policy: the master is part of the program, not something the user sets up (DisableServers = no NEW servers; LockConfiguration
    /// keeps it from being changed like every account). Never throws: a settings file that cannot be written leaves it for the next start.
    /// </summary>
    public static DeskServerAccount? EnsureMaster()
    {
        if (MasterAddress is not { } url)
        {
            return null;
        }

        try
        {
            var settings = SettingsService.Get();
            var master = settings.Servers.FirstOrDefault(IsMaster);
            if (master is not null && settings.Servers.Any(server => server.Id == settings.DefaultServerId) && !settings.Servers.Any(server => IsFormerMasterAddress(server.ServerUrl))
                && settings.Servers.Count(IsMaster) == 1)
            {
                return master;
            }

            var dropped = new List<DeskServerAccount>();
            var saved = SettingsService.UpdateServers(current =>
            {
                dropped.Clear();
                var next = WithOneMaster(MovedToMasterAddress(current, url), dropped);
                var known = next.Servers.FirstOrDefault(IsMaster);
                var shown = known ?? current.Servers.FirstOrDefault(); // what Default() shows for a default that points nowhere
                if (known is null)
                {
                    // MasterId taken by another address (only an older MatDesk can have changed the master's address): the master gets an id of its own here.
                    var id = current.Servers.Any(server => server.Id == MasterId) ? Guid.NewGuid() : MasterId;
                    var stamp = MasterAddedStamp;
                    var tombstone = current.Sync.Tombstones.FirstOrDefault(entry => entry.Collection == SyncCollections.Servers && entry.Id == id);
                    if (tombstone is not null)
                    {
                        // removed here once (by an older MatDesk): it comes back as a change newer than that removal, so MatCloud has it again too
                        stamp = SyncLedger.NextStamp(tombstone.DeletedAt);
                        next = next with { Sync = next.Sync with { Tombstones = [.. next.Sync.Tombstones.Where(entry => entry != tombstone)] } };
                    }

                    known = new DeskServerAccount
                    {
                        Id = id,
                        Name = MasterHost,
                        ServerUrl = url,
                        Kind = DeskApi.KindMatDesk,
                        QuickDeskMode = DeskApi.QuickInvite,
                        UpdateDate = stamp,
                    };
                    next = next with { Servers = [.. next.Servers, known] };
                    Log.Info($"The master server {url} was added.");
                }

                return next.Servers.Any(server => server.Id == next.DefaultServerId) ? next : next with { DefaultServerId = (shown ?? known).Id };
            });
            foreach (var account in dropped.Where(account => account.IsSignedIn))
            {
                ForgetSignIn(account.Id); // the sign-in of a master account that went: the token belongs to that id
            }

            CloudSyncService.Kick();
            return saved.Servers.FirstOrDefault(IsMaster);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The master server could not be added: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Step 13: the master moved (desk.thixapps.de -> desk.matcloud.info, the same instance under a second address). An account with a former address is moved IN PLACE: its address becomes
    /// <paramref name="url"/>, its id, its device, its user and its protected token stay (the vault keys the token by the account's id; the server is the same, so the sign-in still counts) - never
    /// through <see cref="SaveAsync"/>, which forgets the sign-in on a new address. A name that is just the old host becomes the new one, and the change stamp moves on, so MatCloud carries the
    /// new address to the other computers.
    /// </summary>
    private static AppSettings MovedToMasterAddress(AppSettings settings, string url)
    {
        if (!settings.Servers.Any(server => IsFormerMasterAddress(server.ServerUrl)))
        {
            return settings;
        }

        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : url;
        return settings with
        {
            Servers = [.. settings.Servers.Select(server =>
            {
                if (!IsFormerMasterAddress(server.ServerUrl))
                {
                    return server;
                }

                var oldHost = Uri.TryCreate(server.ServerUrl, UriKind.Absolute, out var old) ? old.IdnHost : server.ServerUrl;
                Log.Info($"The master server moved: the account of {server.ServerUrl} now goes to {url} (sign-in kept).");
                return server with
                {
                    ServerUrl = url,
                    Name = string.Equals(server.Name.Trim(), oldHost, StringComparison.OrdinalIgnoreCase) || server.Name.Trim().Length == 0 ? host : server.Name,
                    UpdateDate = SyncLedger.NextStamp(server.UpdateDate),
                };
            })],
        };
    }

    /// <summary>
    /// Step 13: after the move the master can be there twice - the moved account of the former address and one that had the new address already: a copy an older MatDesk made of the move
    /// (<see cref="CloudSyncItems.MovedMasterId"/>, maybe signed in since), or one the user typed in by hand before. Both would be the master and neither could be removed, so ONE stays: the one
    /// the unattended access hangs on, else a signed-in one, else the one the share goes through, else <see cref="MasterId"/>, else not a moved-master copy, else the first. The others go here
    /// only (no tombstone: other computers skip such an item as the master known under another id); their favourites, the default and the share's server go to the one that stays, and their
    /// sign-in is forgotten (<paramref name="dropped"/>; the token is keyed by their id).
    /// </summary>
    private static AppSettings WithOneMaster(AppSettings settings, List<DeskServerAccount> dropped)
    {
        var masters = settings.Servers.Where(IsMaster).ToList();
        if (masters.Count < 2)
        {
            return settings;
        }

        var keep = masters
            .OrderByDescending(server => settings.Unattended?.ServerId == server.Id)
            .ThenByDescending(server => server.IsSignedIn)
            .ThenByDescending(server => settings.ShareServerId == server.Id)
            .ThenByDescending(server => server.Id == MasterId)
            .ThenByDescending(server => server.Id != CloudSyncItems.MovedMasterId(server.ServerUrl))
            .First();
        var gone = masters.Where(server => server.Id != keep.Id).ToList();
        var ids = gone.Select(server => server.Id).ToHashSet();
        dropped.AddRange(gone);
        Log.Info($"The master server was there {masters.Count} times (after its move) - one account stays, {gone.Count} went.");
        return settings with
        {
            Servers = [.. settings.Servers.Where(server => !ids.Contains(server.Id))],
            Favorites = [.. settings.Favorites.Select(favorite => ids.Contains(favorite.ServerId) ? favorite with { ServerId = keep.Id } : favorite)],
            DefaultServerId = settings.DefaultServerId is { } chosen && ids.Contains(chosen) ? keep.Id : settings.DefaultServerId,
            ShareServerId = settings.ShareServerId is { } share && ids.Contains(share) ? keep.Id : settings.ShareServerId,
            ShareInvite = settings.ShareInvite is { } invite && ids.Contains(invite.ServerId) ? invite with { ServerId = keep.Id } : settings.ShareInvite, // the same server: its invitation still counts
            MonitorChoices = [.. settings.MonitorChoices.Select(choice => ids.Contains(choice.ServerId) ? choice with { ServerId = keep.Id } : choice)],
        };
    }

    /// <summary>
    /// Asks the master what it is (<c>/app/api/desk/info</c>) and keeps kind, version and QuickDesk mode - in the background after the start, never in its way. Only
    /// this computer's knowledge (no change stamp: nothing goes to MatCloud for it). Nothing happens when the server does not answer.
    /// </summary>
    public static async Task RefreshMasterAsync(CancellationToken cancellationToken = default)
    {
        if (Master() is not { } master)
        {
            return;
        }

        try
        {
            var check = await CheckAsync(master.ServerUrl, cancellationToken);
            if (check.Info is not { } info)
            {
                return;
            }

            SettingsService.UpdateServers(settings => settings with
            {
                Servers = [.. settings.Servers.Select(item => item.Id == master.Id
                    ? item with { Kind = info.Kind, Version = info.Version, QuickDeskMode = info.QuickDesk ? info.QuickDeskMode : DeskApi.QuickOff, LastChecked = AppClock.UtcNow }
                    : item)],
            });
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The master server was not asked: {exception.Message}");
        }
    }

    private static string MasterFixedText => $"Der Hauptserver {MasterHost} ist fest eingebaut und kann nicht entfernt werden.";

    public static IReadOnlyList<DeskServerAccount> Accounts() => SettingsService.Get().Servers;

    public static DeskServerAccount? Find(Guid id) => Accounts().FirstOrDefault(account => account.Id == id);

    /// <summary>
    /// The server used when none is chosen: the one marked as default, else the master, else the first (the rule <see cref="EnsureMaster"/> pins at the next start,
    /// so the "Standard" mark does not move after a restart).
    /// </summary>
    public static DeskServerAccount? Default()
    {
        var settings = SettingsService.Get();
        return settings.Servers.FirstOrDefault(account => account.Id == settings.DefaultServerId) ?? settings.Servers.FirstOrDefault(IsMaster) ?? settings.Servers.FirstOrDefault();
    }

    /// <summary>The default once the default account <paramref name="id"/> is removed: the master (null only without one - then <see cref="Default"/> shows the first).</summary>
    internal static Guid? DefaultAfterRemoving(AppSettings settings, Guid id) =>
        settings.Servers.FirstOrDefault(server => server.Id != id && IsMaster(server))?.Id;

    public static void SetDefault(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        Require(id);
        SettingsService.UpdateServers(settings => settings with { DefaultServerId = id });
    }

    /// <summary>
    /// Adds or changes an account: the address is normalised, the server must speak the Desk-API v1 (asked now), the name falls back to the
    /// server's own. Another address ends the sign-in (the token belongs to the old one).
    /// </summary>
    public static async Task<DeskServerAccount> SaveAsync(DeskServerAccount account, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureServersAllowed();
        var url = NormalizeServerUrl(account.ServerUrl);
        var existing = Accounts();
        if (existing.Any(item => item.Id != account.Id && string.Equals(item.ServerUrl, url, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException("Dieser Server ist schon eingerichtet.", nameof(DeskServerAccount.ServerUrl));
        }

        // The master's address and the ones it had before (desk.thixapps.de) are ONE server: a second account of it would be the master a second time, which cannot be removed.
        if (IsMasterAddress(url) && existing.Any(item => item.Id != account.Id && IsMaster(item)))
        {
            throw new BusinessException($"Dieser Server ist schon eingerichtet (Hauptserver {MasterHost}).", nameof(DeskServerAccount.ServerUrl));
        }

        if (Find(account.Id) is { } master && IsMaster(master) && !string.Equals(master.ServerUrl, url, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException($"Die Adresse des Hauptservers {MasterHost} ist fest eingebaut und lässt sich nicht ändern.", nameof(DeskServerAccount.ServerUrl));
        }

        var check = await CheckAsync(url, cancellationToken);
        if (check.Info is not { } info)
        {
            throw new BusinessException(check.Message, nameof(DeskServerAccount.ServerUrl));
        }

        var name = account.Name.Trim();
        if (name.Length > 80)
        {
            throw new BusinessException("Der Name ist zu lang (höchstens 80 Zeichen).", nameof(DeskServerAccount.Name));
        }

        var saved = account with
        {
            Name = name.Length > 0 ? name : info.Name,
            ServerUrl = url,
            Kind = info.Kind,
            Version = info.Version,
            QuickDeskMode = info.QuickDesk ? info.QuickDeskMode : DeskApi.QuickOff,
            LastChecked = AppClock.UtcNow,
            UserName = account.UserName.Trim(),
            UpdateDate = SyncLedger.NextStamp(Find(account.Id)?.UpdateDate),
        };
        if (Find(account.Id) is { } before && !string.Equals(before.ServerUrl, url, StringComparison.OrdinalIgnoreCase) && before.IsSignedIn)
        {
            ForgetSignIn(before.Id);
            saved = saved with { DeviceId = null, ProtectedToken = "", DisplayName = "" };
        }

        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Where(item => item.Id != saved.Id), saved],
            DefaultServerId = settings.DefaultServerId ?? saved.Id,
        });
        CloudSyncService.Kick();
        return saved;
    }

    /// <summary>Removes an account (its token goes with it).</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var account = Require(id);
        if (IsMaster(account))
        {
            throw new BusinessException(MasterFixedText);
        }

        EnsureNotUnattendedThrough(account, "entfernen");
        if (ShareThisPc.State.ServerId == id || SettingsService.Get().ShareServerId == id)
        {
            // The share goes through this server: it ends with it (the switch is off then).
            ShareThisPc.Stop();
        }

        ForgetSignIn(id);
        SettingsService.UpdateServers(settings =>
        {
            var removed = SyncLedger.WithTombstone(settings, SyncCollections.Servers, id);

            // the favourites on this server go with it
            foreach (var favorite in settings.Favorites.Where(item => item.ServerId == id))
            {
                removed = DeskComputers.WithoutComputer(SyncLedger.WithTombstone(removed, SyncCollections.Favorites, favorite.Id), favorite.Id);
            }

            return removed with
            {
                Servers = [.. settings.Servers.Where(item => item.Id != id)],
                Favorites = [.. settings.Favorites.Where(item => item.ServerId != id)],
                DefaultServerId = settings.DefaultServerId == id ? DefaultAfterRemoving(settings, id) : settings.DefaultServerId,
            };
        });
        CloudSyncService.Kick();
        DeskComputerBooks.Forget(id);
    }

    /// <summary>Asks a server what it is. Never throws for an unreachable or foreign server: the message says why it does not count.</summary>
    public static async Task<DeskServerCheck> CheckAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var url = NormalizeServerUrl(serverUrl);
        try
        {
            using var http = CreateHttp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await http.GetAsync(url + DeskApi.InfoPath, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new DeskServerCheck(null, $"Unter {url} antwortet kein Desk-Server (MatGate ab 0.66 oder MatDesk).");
            }

            var info = await response.Content.ReadFromJsonAsync<DeskInfo>(DeskApi.Json, timeout.Token);
            if (info is null || string.IsNullOrWhiteSpace(info.Kind))
            {
                return new DeskServerCheck(null, $"Unter {url} antwortet kein Desk-Server (MatGate ab 0.66 oder MatDesk).");
            }

            if (info.Api < DeskApi.Version)
            {
                return new DeskServerCheck(null, $"Dieser Server spricht die Desk-API {info.Api}; diese App braucht mindestens Version {DeskApi.Version}. Bitte den Server aktualisieren.");
            }

            return new DeskServerCheck(info, $"{DisplayKind(info.Kind)} {info.Version} ist erreichbar.");
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
        {
            // Something answers, but it is no desk server (a web page, say).
            return new DeskServerCheck(null, $"Unter {url} antwortet kein Desk-Server (MatGate ab 0.66 oder MatDesk).");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new DeskServerCheck(null, $"Der Server ist unter {url} nicht erreichbar.");
        }
    }

    /// <summary>"Matgate" or "MatDesk" for the kind a server reports.</summary>
    public static string DisplayKind(string kind) => kind switch
    {
        DeskApi.KindMatgate => "MatGate",
        DeskApi.KindMatDesk => "MatDesk",
        _ => kind,
    };

    /// <summary>The address that opens the account's server in the browser.</summary>
    public static string BrowserAddress(Guid id) => Require(id).ServerUrl + "/";

    /// <summary>
    /// "desk.example.com" or "https://desk.example.com/" to <c>https://desk.example.com</c>. Only https - unencrypted http only for this
    /// computer (the device token and the sessions go over it).
    /// </summary>
    public static string NormalizeServerUrl(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            throw new BusinessException("Bitte die Adresse des Servers eingeben.", nameof(DeskServerAccount.ServerUrl));
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "https://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            throw new BusinessException("Das ist keine Adresse (zum Beispiel https://desk.example.com).", nameof(DeskServerAccount.ServerUrl));
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !IsThisComputer(uri))
        {
            throw new BusinessException("Unverschlüsselte Adressen (http) gehen nur für diesen Computer – bitte https verwenden.", nameof(DeskServerAccount.ServerUrl));
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    // ---- Sign-in ----

    /// <summary>
    /// Signs this computer in: opens the server's question "MatDesk auf … zulassen?" in the browser (<paramref name="openBrowser"/>), where the
    /// user signs in as always; the server sends a one-time code back to 127.0.0.1, which is traded - with the PKCE verifier only this
    /// process knows - for the device token. Waits at most five minutes.
    /// </summary>
    public static async Task<DeskServerAccount> SignInAsync(Guid id, Action<string> openBrowser, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureServersAllowed();
        var account = Require(id);
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var callback = new LoopbackCallback();
        var authorize = $"{account.ServerUrl}/app/authorize?client_id={ClientId}"
            + $"&redirect_uri={Uri.EscapeDataString(callback.RedirectUri)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256"
            + $"&state={state}&device={Uri.EscapeDataString(AppInfo.MachineName)}";
        openBrowser(authorize);

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waiting.CancelAfter(TimeSpan.FromMinutes(5));
        IReadOnlyDictionary<string, string> answer;
        try
        {
            answer = await callback.WaitAsync(AppInfo.DisplayName, "Fertig – du kannst dieses Fenster schließen und zur App MatDesk zurückkehren.", waiting.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BusinessException("Die Anmeldung im Browser wurde nicht abgeschlossen (nach fünf Minuten abgebrochen).");
        }

        if (!answer.TryGetValue("state", out var returned) || returned != state)
        {
            throw new BusinessException("Die Antwort aus dem Browser passt nicht zu dieser Anmeldung.");
        }

        if (answer.TryGetValue("error", out var error))
        {
            throw new BusinessException(error == "access_denied" ? $"Die Anmeldung wurde bei „{account.Name}“ abgebrochen." : $"„{account.Name}“ hat die Anmeldung abgelehnt ({error}).");
        }

        if (!answer.TryGetValue("code", out var code) || code.Length == 0)
        {
            throw new BusinessException($"„{account.Name}“ hat keinen Anmeldecode geschickt.");
        }

        TokenAnswer token;
        try
        {
            using var http = CreateHttp();
            using var response = await http.PostAsJsonAsync(account.ServerUrl + "/app/api/token",
                new { code, codeVerifier = verifier, redirectUri = callback.RedirectUri }, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new BusinessException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "Zu viele Anmeldungen in kurzer Zeit – bitte in ein paar Minuten noch einmal."
                    : $"„{account.Name}“ hat den Anmeldecode nicht angenommen. Bitte noch einmal anmelden.");
            }

            token = await response.Content.ReadFromJsonAsync<TokenAnswer>(cancellationToken) ?? throw new BusinessException($"„{account.Name}“ hat nicht geantwortet.");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new BusinessException($"Der Server ist unter {account.ServerUrl} nicht erreichbar.");
        }

        if (string.IsNullOrEmpty(token.Token) || token.User is null)
        {
            throw new BusinessException($"„{account.Name}“ hat keinen Geräteschlüssel geschickt.");
        }

        var protectedToken = TokenStore.Save(id.ToString("D"), token.Token, SecretKind.Server);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == id
                ? item with
                {
                    DeviceId = token.DeviceId,
                    ProtectedToken = protectedToken,
                    UserName = token.User.UserName ?? "",
                    DisplayName = token.User.DisplayName ?? "",
                }
                : item)],
        });
        Log.Info($"Desk server {id}: signed in as device {token.DeviceId}.");
        return Require(id);
    }

    /// <summary>Signs this computer out: tells the server (its device goes there too) and forgets the token here.</summary>
    public static async Task SignOutAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var account = Require(id);
        EnsureNotUnattendedThrough(account, "abmelden");
        if (ReadToken(account) is { } token)
        {
            try
            {
                using var http = CreateHttp(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var _ = await http.PostAsync(account.ServerUrl + "/app/api/logout", content: null, timeout.Token);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // Not reachable: the device stays listed on the server until it is removed there; here it is gone.
                Log.Warning($"Desk server {id}: sign-out not delivered ({exception.GetType().Name}).");
            }
        }

        MarkSignedOut(id);
    }

    /// <summary>
    /// The unattended access of this computer hangs on this account (its device is registered there, switching off needs the sign-in to take it away again): signing out or removing the
    /// account would leave the device on the server and the agent here, with nobody able to remove them from MatDesk. A device that is only waiting to be taken away does not count.
    /// </summary>
    internal static bool IsUnattendedThrough(Guid id) =>
        SettingsService.Get().Unattended is { ServerRemovalPending: false } state && state.ServerId == id;

    private static void EnsureNotUnattendedThrough(DeskServerAccount account, string what)
    {
        if (IsUnattendedThrough(account.Id))
        {
            throw new BusinessException($"Der unbeaufsichtigte Zugriff dieses PCs läuft über „{account.Name}“. Bitte ihn erst auf der Startseite ausschalten (dafür braucht diese App die Anmeldung dort) und dann {what}.");
        }
    }

    /// <summary>The server said 401: the device was signed out over there. Forgets the token here; the next use asks to sign in again.</summary>
    internal static void MarkSignedOut(Guid id)
    {
        ForgetSignIn(id);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == id
                ? item with { DeviceId = null, ProtectedToken = "", DisplayName = "" }
                : item)],
        });
    }

    /// <summary>The device token of a signed-in account (for the calls and the screen socket).</summary>
    internal static string? ReadToken(DeskServerAccount account) =>
        account.IsSignedIn ? TokenStore.Read(account.Id.ToString("D"), account.ProtectedToken, SecretKind.Server) : null;

    /// <summary>The account and its token for a call; a message when this computer is not signed in there.</summary>
    internal static (DeskServerAccount Account, string Token) RequireSignedIn(Guid id)
    {
        var account = Require(id);
        var token = ReadToken(account) ?? throw new BusinessException($"Dieser Computer ist bei „{account.Name}“ nicht angemeldet (Einstellungen › Server › Anmelden).");
        return (account, token);
    }

    internal static HttpClient CreateHttp(string? token = null)
    {
        var handler = HandlerForTests?.Invoke();
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Http.UserAgent);
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return http;
    }

    internal static DeskServerAccount Require(Guid id) => Find(id) ?? throw new BusinessException("Diesen Server gibt es nicht mehr.");

    private static bool IsThisComputer(Uri uri) =>
        uri.IsLoopback || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    private static void ForgetSignIn(Guid id) => TokenStore.Delete(id.ToString("D"), SecretKind.Server);

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record TokenAnswer(
        [property: JsonPropertyName("token")] string? Token,
        [property: JsonPropertyName("deviceId")] Guid DeviceId,
        [property: JsonPropertyName("user")] TokenUser? User);

    private sealed record TokenUser(
        [property: JsonPropertyName("userName")] string? UserName,
        [property: JsonPropertyName("displayName")] string? DisplayName);
}
