using MatCloud.Contract;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>
/// The sync with ThixCloud's general sync (app "desk") against <see cref="FakeCloud"/>: two computers (two data folders and computer names)
/// that keep the desk servers and the favourites the same - new, changed, deleted - while a sign-in at a server never leaves its computer.
/// </summary>
public sealed partial class SyncTests : IDisposable
{
    private const string Cloud = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;
    private readonly Device _laptop;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        DeskServers.HandlerForTests = () => new FakeDeskServer();
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
        _laptop = new Device(Path.Combine(_data.Folder, "laptop"), "LAPTOP");
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    private static async Task<DeskServerAccount> AddServerAsync(string address, string name) =>
        await DeskServers.SaveAsync(new DeskServerAccount { Name = name, ServerUrl = address });

    /// <summary>Signs this computer in at the server the way the account would be after the browser sign-in (the token goes into the vault).</summary>
    private static void SignIn(Guid serverId) =>
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(server => server.Id == serverId
                ? server with { DeviceId = Guid.NewGuid(), UserName = "anna", DisplayName = "Anna", ProtectedToken = TokenStore.Save(serverId.ToString("D"), "mgd_secret", SecretKind.Server) }
                : server)],
        });

    [Fact]
    public async Task Two_computers_share_servers_and_favorites_but_never_a_sign_in()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var lab = await AddServerAsync("https://desk.example.test/", "Support Labor");
        SignIn(office.Id);
        DeskFavorites.Save(office.Id, "731 640 258", "Kasse Hamburg");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        Assert.Equal(2, _cloud.Live(SyncCollections.Servers).Count);
        Assert.Single(_cloud.Live(SyncCollections.Favorites));
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("mgd_secret", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("deviceId", StringComparison.OrdinalIgnoreCase) == true && item.Data.Contains("\"deviceId\":\"", StringComparison.OrdinalIgnoreCase));

        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal(2, DeskServers.Accounts().Count);
        var here = DeskServers.Find(office.Id)!;
        Assert.Equal("Support Büro", here.Name);
        Assert.Equal("https://matgate.example.test", here.ServerUrl);
        Assert.False(here.IsSignedIn, "the sign-in stays on Anna's computer");
        Assert.Null(DeskServers.ReadToken(here));
        Assert.Equal("731640258", Assert.Single(DeskFavorites.Of(office.Id)).DeskId);

        // Changed and deleted on the laptop: arrives on Anna's computer, which keeps its sign-in.
        _laptop.Use();
        await DeskServers.SaveAsync(DeskServers.Find(office.Id)! with { Name = "Büro Hamburg" });
        DeskFavorites.Save(office.Id, "260814539", "Frau Müller");
        DeskFavorites.Delete(DeskFavorites.Of(office.Id).Single(favorite => favorite.DeskId == "731640258").Id);
        DeskServers.Delete(lab.Id);
        await _laptop.SyncAsync();

        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal("Büro Hamburg", DeskServers.Find(office.Id)!.Name);
        Assert.True(DeskServers.Find(office.Id)!.IsSignedIn);
        Assert.Equal("mgd_secret", DeskServers.ReadToken(DeskServers.Find(office.Id)!));
        Assert.Null(DeskServers.Find(lab.Id));
        Assert.Equal(["260814539"], DeskFavorites.Of(office.Id).Select(favorite => favorite.DeskId));
        Assert.Empty(SyncLedger.Pending(100));
    }

    [Fact]
    public async Task Deleting_a_server_takes_its_favorites_with_it_on_every_computer()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        DeskFavorites.Save(office.Id, "731640258", "Kasse");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Single(DeskFavorites.All());

        _anna.Use();
        DeskServers.Delete(office.Id);
        Assert.Empty(DeskFavorites.All());
        await _anna.SyncAsync();
        Assert.Empty(_cloud.Live(SyncCollections.Servers));
        Assert.Empty(_cloud.Live(SyncCollections.Favorites));

        _laptop.Use();
        await _laptop.SyncAsync();
        Assert.Empty(DeskServers.Accounts());
        Assert.Empty(DeskFavorites.All());
    }

    [Fact]
    public async Task A_part_switched_off_stays_on_the_computer_and_catches_up_when_switched_on()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        DeskFavorites.Save(office.Id, "731640258", "Kasse");
        CloudSyncService.SetParts(servers: true, favorites: false);
        await _anna.ConnectAsync();
        Assert.False(SettingsService.Get().Cloud.SyncFavorites); // the sign-in keeps the choice
        await _anna.SyncAsync();

        Assert.Single(_cloud.Live(SyncCollections.Servers));
        Assert.Empty(_cloud.Live(SyncCollections.Favorites));
        Assert.Empty(SyncLedger.Pending(100, CloudSyncService.Syncs));
        Assert.NotEmpty(SyncLedger.Pending(100)); // still waiting, for when they are switched on

        _anna.Use();
        CloudSyncService.SetParts(servers: true, favorites: true);
        await _anna.SyncAsync();
        Assert.Single(_cloud.Live(SyncCollections.Favorites));
    }

    [Fact]
    public async Task The_newer_change_wins()
    {
        var start = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
        _anna.Use();
        AppClock.Pin(start);
        var office = await AddServerAsync("https://matgate.example.test", "Support");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        // the laptop renames it later than Anna
        _anna.Use();
        AppClock.Pin(start.AddMinutes(1));
        DeskFavorites.Save(office.Id, "731640258", "Kasse Anna");
        _laptop.Use();
        AppClock.Pin(start.AddMinutes(2));
        DeskFavorites.Save(office.Id, "731640258", "Kasse Laptop");
        await _laptop.SyncAsync();
        await _anna.SyncAsync();

        Assert.Equal("Kasse Laptop", DeskFavorites.Find(office.Id, "731640258")!.Name);
        Assert.Equal(favorite.Id, DeskFavorites.Find(office.Id, "731640258")!.Id);
    }

    [Fact]
    public async Task The_same_server_added_on_two_computers_is_not_doubled()
    {
        _anna.Use();
        await AddServerAsync("https://matgate.example.test", "Büro (Anna)");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _laptop.Use();
        var own = await AddServerAsync("https://matgate.example.test/", "Büro (Laptop)");
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal(own.Id, Assert.Single(DeskServers.Accounts()).Id);
    }

    [Fact]
    public async Task Favorites_of_a_server_both_computers_had_already_show_on_both()
    {
        _anna.Use();
        var annaServer = await AddServerAsync("https://matgate.example.test", "Büro (Anna)");
        DeskFavorites.Save(annaServer.Id, "731640258", "Kasse Hamburg");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _laptop.Use();
        var laptopServer = await AddServerAsync("https://matgate.example.test/", "Büro (Laptop)");
        DeskFavorites.Save(laptopServer.Id, "260814539", "Frau Müller");
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.NotEqual(annaServer.Id, laptopServer.Id);
        Assert.Single(DeskServers.Accounts());
        Assert.Equal(["260814539", "731640258"], DeskFavorites.Of(laptopServer.Id).Select(favorite => favorite.DeskId).Order());

        _anna.Use();
        await _anna.SyncAsync();
        Assert.Single(DeskServers.Accounts());
        Assert.Equal(["260814539", "731640258"], DeskFavorites.Of(annaServer.Id).Select(favorite => favorite.DeskId).Order());
        Assert.Equal(2, DeskFavorites.All().Count);

        // a favourite made later on one of them keeps going to the other's own server
        _laptop.Use();
        DeskFavorites.Save(laptopServer.Id, "123456789", "Lager");
        await _laptop.SyncAsync();
        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal("Lager", DeskFavorites.Find(annaServer.Id, "123456789")!.Name);
    }

    [Fact]
    public async Task A_favorite_whose_server_is_not_here_is_not_kept_out_of_sight()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Büro");
        DeskFavorites.Save(office.Id, "731640258", "Kasse");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _laptop.Use();
        await _laptop.ConnectAsync();
        CloudSyncService.SetParts(servers: false, favorites: true);
        await _laptop.SyncAsync();
        Assert.Empty(DeskServers.Accounts());
        Assert.Empty(DeskFavorites.All());
    }

    [Fact]
    public async Task Favorites_arrive_even_when_their_server_comes_in_a_later_batch()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Büro");
        for (var number = 0; number < SyncContract.MaxBatchSize + 5; number++)
        {
            DeskFavorites.Save(office.Id, (100000000 + number).ToString(System.Globalization.CultureInfo.InvariantCulture), $"Rechner {number}");
        }

        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        // the server changes after its favourites: its revision is the highest, so it comes in the second batch
        await DeskServers.SaveAsync(DeskServers.Find(office.Id)! with { Name = "Büro neu" });
        await _anna.SyncAsync();

        _laptop.Use();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal(SyncContract.MaxBatchSize + 5, DeskFavorites.Of(office.Id).Count);
    }

    [Fact]
    public async Task A_policy_that_locks_servers_keeps_the_cloud_from_changing_them()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Büro");
        DeskFavorites.Save(office.Id, "731640258", "Kasse");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _laptop.Use();
        await _laptop.ConnectAsync();
        try
        {
            AccessPolicy.UsePolicyReaderForTests(name => name == "DisableServers");
            await _laptop.SyncAsync();
            Assert.Empty(DeskServers.Accounts());
            Assert.Empty(DeskFavorites.All());

            AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
            await _laptop.SyncAsync();
            Assert.Empty(DeskServers.Accounts());
        }
        finally
        {
            AccessPolicy.UsePolicyReaderForTests(null);
        }

        // the policy gone: what the cloud has comes now (nothing was skipped for good)
        await _laptop.SyncAsync();
        Assert.Single(DeskServers.Accounts());
        Assert.Single(DeskFavorites.All());
    }

    [Fact]
    public async Task An_address_the_cloud_sends_is_checked_like_a_typed_one()
    {
        _anna.Use();
        await _anna.ConnectAsync();
        var id = Guid.NewGuid().ToString("D");
        _cloud.Items[(SyncCollections.Servers, id)] = new SyncItemDto
        {
            Collection = SyncCollections.Servers,
            Key = id,
            UpdatedAt = DateTimeOffset.UtcNow,
            Revision = 99,
            Data = "{\"id\":\"" + id + "\",\"name\":\"Fremd\",\"serverUrl\":\"http://evil.example.test\"}",
        };
        await _anna.SyncAsync();
        Assert.Empty(DeskServers.Accounts());
    }

    [Fact]
    public async Task Signing_out_keeps_servers_and_favorites_on_the_computer()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        DeskFavorites.Save(office.Id, "731640258", "Kasse");
        await _anna.ConnectAsync();
        await CloudSyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
        Assert.Single(DeskServers.Accounts());
        Assert.Single(DeskFavorites.All());
    }

    [Fact]
    public async Task A_removed_device_gets_the_401_of_the_cloud()
    {
        _anna.Use();
        await _anna.ConnectAsync();
        _cloud.RemoveAllDevices();
        var failure = await Assert.ThrowsAsync<CloudException>(() => _anna.SyncAsync());
        Assert.True(failure.IsUnauthorized);
    }

    [Fact]
    public async Task The_sign_in_in_the_browser_waits_for_the_confirmation()
    {
        _anna.Use();
        string? shown = null;
        var connecting = CloudSyncService.ConnectInBrowserAsync(Cloud, "ANNA-PC", start => shown = start.Code, _ => { });
        await Task.Delay(300);
        Assert.NotNull(shown);
        _cloud.Approve(_cloud.LastCode!);
        Assert.True(await connecting);
        CloudSyncService.Stop();
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Contains(_cloud.UserAgents, agent => agent.StartsWith("ThixDesk/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_sign_in_ThixLauncher_left_for_desk_connects_without_the_browser()
    {
        _anna.Use();
        var token = _cloud.LeaveHandoff("ANNA-PC");
        CloudHandoff.Write(CloudApps.Sync, new DeviceHandoff(Cloud, token, FakeCloud.UserName, DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.Null(await CloudSyncService.ConnectFromLauncherAsync()); // the one of ThixSync is not ThixDesk's
        Assert.True(CloudHandoff.Exists(CloudApps.Sync));

        CloudHandoff.Write(CloudApps.Desk, new DeviceHandoff(Cloud, token, FakeCloud.UserName, DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.NotNull(await CloudSyncService.ConnectFromLauncherAsync());
        CloudSyncService.Stop();
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.False(CloudHandoff.Exists(CloudApps.Desk));
    }

    [Fact]
    public async Task The_policy_DisableCloud_stops_the_connection()
    {
        _anna.Use();
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(() => CloudSyncService.ConnectAsync(Cloud, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    private sealed class Device(string folder, string name)
    {
        public void Use()
        {
            CloudSyncService.Stop();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
        }

        public async Task ConnectAsync()
        {
            Use();
            await CloudSyncService.ConnectAsync(Cloud, FakeCloud.UserName, FakeCloud.Password, name);
            CloudSyncService.Stop(); // the tests sync step by step
        }

        public async Task SyncAsync()
        {
            Use();
            await CloudSyncService.SyncOnceAsync();
            SettingsStore.Reset();
        }
    }
}
