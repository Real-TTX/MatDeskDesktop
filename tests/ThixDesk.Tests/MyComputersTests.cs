using System.Net;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>"Meine Computer" (step 11 C): the list out of devices, other accounts' devices, waiting QuickDesk hosts and favourites, merged by (server address, Desk-ID); groups, search, order; what is done with an entry.</summary>
public sealed class MyComputersTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeDeskServer _fake = new();

    public void Dispose() => _data.Dispose();

    private DeskServerAccount SignedIn(string name = "Support", string url = "https://matgate.test", FakeDeskServer? server = null)
    {
        var fake = server ?? _fake;
        DeskServers.HandlerForTests = () => fake;
        fake.Info = new DeskInfo(1, DeskApi.KindMatgate, name, "0.72.0", true, [.. DeskApi.Features, DeskApi.FeatureUnattended, DeskApi.FeatureQuickDeskUnattended]);
        var account = DeskServers.SaveAsync(new DeskServerAccount { Name = name, ServerUrl = url }).GetAwaiter().GetResult();
        var token = TokenStore.Save(account.Id.ToString("D"), FakeDeskServer.Token, SecretKind.Server);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == account.Id ? item with { DeviceId = FakeDeskServer.DeviceId, ProtectedToken = token, UserName = "anna", DisplayName = "Anna" } : item)],
        });
        return DeskServers.Require(account.Id);
    }

    [Fact]
    public async Task Devices_other_accounts_devices_waiting_hosts_and_favorites_become_one_list_by_server_and_id()
    {
        var account = SignedIn();
        var now = AppClock.UtcNow;
        _fake.Devices.Add(new DeviceEntry("731640258", "Kasse Hamburg", "windows", true, DeviceAssignment.User, null, "abc") { Origin = DeviceOrigins.ThixDesk, LastSeen = now });
        _fake.Devices.Add(new DeviceEntry("318274650", "Büro-PC Anna", "windows", false, DeviceAssignment.User, null) { LastSeen = now.AddHours(-3) });
        _fake.Devices.Add(new DeviceEntry("604918273", "MacBook Müller", "macos", false, DeviceAssignment.User, null) { Origin = DeviceOrigins.QuickDesk, Supporter = "Anna Schmidt", LastSeen = now.AddDays(-1) });
        _fake.Sessions =
        [
            new("731640258", "Kasse Hamburg", "windows", "device", now.AddHours(-1), null, false) { ViewMode = true },
            new("555111222", "Gruppen-PC", "windows", "device", now.AddHours(-1), null, true) { ViewMode = true, ActiveMode = DeskModes.View },
            new("482915307", "MUELLER-PC", "windows", "quick", now.AddMinutes(-2), "K7Q2", false) { ViewMode = true },
        ];
        DeskFavorites.Save(account.Id, "731640258", "Kasse (mein Name)");
        DeskFavorites.Save(account.Id, "482915307", "");
        DeskFavorites.Save(account.Id, "260814539", "Nur gemerkt");

        var view = await MyComputers.LoadAsync();

        Assert.Equal(6, view.Computers.Count);
        var kasse = view.Computers.Single(computer => computer.DeskId == "731640258");
        Assert.Equal(("Kasse (mein Name)", true, ComputerSource.OwnDevice, DeviceOrigins.ThixDesk), (kasse.Name, kasse.Online, kasse.Source, kasse.Origin));
        Assert.NotNull(kasse.FavoriteId);
        var buero = view.Computers.Single(computer => computer.DeskId == "318274650");
        Assert.Equal((false, ComputerSource.OwnDevice, false), (buero.Online, buero.Source, buero.IsRemembered));
        Assert.Equal(now.AddHours(-3), buero.LastSeen);
        var mac = view.Computers.Single(computer => computer.DeskId == "604918273");
        Assert.Equal(("Anna Schmidt", DeviceOrigins.QuickDesk), (mac.Supporter, mac.Origin));
        var shared = view.Computers.Single(computer => computer.DeskId == "555111222");
        Assert.Equal((ComputerSource.SharedDevice, true, true, false), (shared.Source, shared.Online, shared.Busy, shared.CanRemoveDevice));
        Assert.Equal(DeskModes.View, shared.ActiveMode);

        // a waiting QuickDesk host that is remembered counts as online (the favourite keeps its name; the name the server knows is kept next to it)
        var host = view.Computers.Single(computer => computer.DeskId == "482915307");
        Assert.Equal((ComputerSource.QuickHost, true, "MUELLER-PC"), (host.Source, host.Online, host.ServerSideName));
        // the waiting list keeps the QuickDesk hosts only
        Assert.Equal(["482915307"], view.Waiting.Select(item => item.Entry.DeskId));

        // a favourite nobody listed: state unknown
        var alone = view.Computers.Single(computer => computer.DeskId == "260814539");
        Assert.Equal(("Nur gemerkt", (bool?)null, ComputerSource.Favorite), (alone.Name, alone.Online, alone.Source));
    }

    [Fact]
    public async Task A_server_that_does_not_answer_leaves_its_favorites_as_unknown_and_says_so()
    {
        var account = SignedIn();
        DeskFavorites.Save(account.Id, "731640258", "Kasse");
        _fake.Unreachable = true;
        DeskServers.ForgetInfo();

        var view = await MyComputers.LoadAsync();

        var kasse = Assert.Single(view.Computers);
        Assert.Equal((null, ComputerSource.Favorite), (kasse.Online, kasse.Source));
        Assert.Contains("nicht erreichbar", view.Problems[account.Id], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_takes_no_devices_is_asked_for_sessions_only()
    {
        var account = SignedIn();
        _fake.Info = new DeskInfo(1, DeskApi.KindMatgate, "Alt", "0.66.0", true, DeskApi.Features);
        DeskServers.ForgetInfo();
        _fake.Devices.Add(new DeviceEntry("318274650", "Büro-PC", "windows", true, DeviceAssignment.User, null));

        var view = await MyComputers.LoadAsync();

        Assert.DoesNotContain(view.Computers, computer => computer.DeskId == "318274650");
        Assert.Empty(view.Problems);
        Assert.NotEmpty(_fake.Authorizations); // the sessions were asked
    }

    [Fact]
    public void Sections_follow_the_order_of_the_groups_and_search_name_id_note_and_group()
    {
        var account = SignedIn();
        var kunden = DeskComputers.AddGroup("Kunden");
        var buero = DeskComputers.AddGroup("Büro");
        var kasse = DeskFavorites.Save(account.Id, "731640258", "Kasse Hamburg");
        var mueller = DeskFavorites.Save(account.Id, "260814539", "Frau Müller");
        var lager = DeskFavorites.Save(account.Id, "123456789", "Lager");
        DeskComputers.SetGroup(kasse.Id, kunden.Id);
        DeskComputers.SetGroup(mueller.Id, kunden.Id);
        DeskComputers.SetGroup(lager.Id, buero.Id);
        DeskComputers.SetNote(mueller.Id, "ruft vormittags an");
        var settings = SettingsService.Get();
        var computers = MyComputers.Merge(settings, []).Computers;

        var all = MyComputers.Sections(settings, computers);
        Assert.Equal(["Kunden", "Büro"], all.Select(section => section.Group!.Name));
        Assert.Equal(["Frau Müller", "Kasse Hamburg"], all[0].Computers.Select(computer => computer.Name));

        // search: name, the ID with or without spaces, the note, the group - groups without a hit are left out
        Assert.Equal(["Lager"], MyComputers.Sections(settings, computers, "lag").Single().Computers.Select(computer => computer.Name));
        Assert.Equal(["Kasse Hamburg"], MyComputers.Sections(settings, computers, "731 640").Single().Computers.Select(computer => computer.Name));
        Assert.Equal(["Frau Müller"], MyComputers.Sections(settings, computers, "VORMITTAGS").Single().Computers.Select(computer => computer.Name));
        Assert.Equal(["Lager"], MyComputers.Sections(settings, computers, "büro").Single().Computers.Select(computer => computer.Name));
        Assert.Empty(MyComputers.Sections(settings, computers, "gibt es nicht"));
    }

    [Fact]
    public void Computers_without_a_group_or_with_a_group_that_is_not_known_stand_last_and_the_order_is_by_name_or_by_last_connection_with_online_first()
    {
        var account = SignedIn();
        var a = DeskFavorites.Save(account.Id, "111111111", "Anton");
        var b = DeskFavorites.Save(account.Id, "222222222", "Berta");
        var c = DeskFavorites.Save(account.Id, "333333333", "Caesar");
        var now = AppClock.UtcNow;
        SettingsService.UpdateServers(settings => settings with
        {
            Computers =
            [
                new DeskComputer { Id = a.Id, DeskId = "111111111", GroupId = Guid.NewGuid(), LastConnected = now.AddDays(-3), UpdateDate = now }, // a group this computer does not know
                new DeskComputer { Id = b.Id, DeskId = "222222222", LastConnected = now.AddDays(-1), UpdateDate = now },
                new DeskComputer { Id = c.Id, DeskId = "333333333", LastConnected = now.AddDays(-2), UpdateDate = now },
            ],
        });
        var settings = SettingsService.Get();
        var computers = MyComputers.Merge(settings, []).Computers.Select(computer => computer.DeskId == "333333333" ? computer with { Online = true } : computer).ToList();

        var byName = MyComputers.Sections(settings, computers, null, "name", false).Single();
        Assert.Null(byName.Group);
        Assert.Equal(["Anton", "Berta", "Caesar"], byName.Computers.Select(computer => computer.Name));
        Assert.Equal(["Berta", "Caesar", "Anton"], MyComputers.Sections(settings, computers, null, "recent", false).Single().Computers.Select(computer => computer.Name));
        Assert.Equal(["Caesar", "Anton", "Berta"], MyComputers.Sections(settings, computers, null, "name", true).Single().Computers.Select(computer => computer.Name));
        Assert.Equal(["Caesar", "Berta", "Anton"], MyComputers.Sections(settings, computers, null, "recent", true).Single().Computers.Select(computer => computer.Name));
    }

    [Fact]
    public void What_is_done_with_an_entry_remembers_it_and_a_group_can_be_folded_renamed_moved_and_deleted()
    {
        var account = SignedIn();
        var device = new MyComputer { ServerId = account.Id, ServerName = "Support", ServerUrl = account.ServerUrl, DeskId = "318274650", ServerSideName = "Büro-PC Anna", Name = "Büro-PC Anna", Source = ComputerSource.OwnDevice, Online = false };

        // a note on a device that is not remembered remembers it (under the name the server knows)
        MyComputers.SetNote(device, "  Drucker links  ");
        var favorite = Assert.Single(DeskFavorites.All());
        Assert.Equal(("318274650", "Büro-PC Anna"), (favorite.DeskId, favorite.Name));
        Assert.Equal("Drucker links", DeskComputers.Of(favorite.Id)!.Note);
        Assert.Equal("Die Notiz ist zu lang (höchstens 500 Zeichen).", Assert.Throws<BusinessException>(() => DeskComputers.SetNote(favorite.Id, new string('x', 501))).Message);

        MyComputers.Rename(device, "Anna Büro");
        Assert.Equal("Anna Büro", DeskFavorites.Find(account.Id, "318274650")!.Name);
        Assert.Throws<BusinessException>(() => MyComputers.Rename(device, "  "));

        var group = DeskComputers.AddGroup("Büro");
        Assert.Equal("Eine Gruppe mit diesem Namen gibt es schon.", Assert.Throws<BusinessException>(() => DeskComputers.AddGroup("büro")).Message);
        MyComputers.MoveToGroup(device, group.Id);
        Assert.Equal(group.Id, DeskComputers.Of(favorite.Id)!.GroupId);
        Assert.Throws<BusinessException>(() => MyComputers.MoveToGroup(device, Guid.NewGuid()));
        MyComputers.SetMode(device, DeskModes.View);
        Assert.Equal(DeskModes.View, DeskComputers.Of(favorite.Id)!.Mode);
        MyComputers.SetMode(device, "unsinn");
        Assert.Null(DeskComputers.Of(favorite.Id)!.Mode);

        DeskComputers.SetCollapsed(group.Id, true);
        Assert.True(MyComputers.Sections(SettingsService.Get(), MyComputers.Merge(SettingsService.Get(), []).Computers).Single(section => section.Group is not null).Collapsed);
        DeskComputers.RenameGroup(group.Id, "Alle Büros");
        var second = DeskComputers.AddGroup("Kunden");
        DeskComputers.MoveGroup(second.Id, -1);
        Assert.Equal(["Kunden", "Alle Büros"], DeskComputers.Groups().Select(item => item.Name));

        DeskComputers.DeleteGroup(group.Id);
        Assert.Null(DeskComputers.Of(favorite.Id)!.GroupId);
        Assert.False(DeskComputers.IsCollapsed(group.Id));

        MyComputers.Forget(device with { FavoriteId = favorite.Id });
        Assert.Empty(DeskFavorites.All());
        Assert.Empty(SettingsService.Get().Computers);
    }

    [Fact]
    public async Task Removing_a_device_asks_the_server_forgets_it_and_refuses_what_is_not_the_accounts_own_or_this_PCs_own_agent()
    {
        var account = SignedIn();
        _fake.Devices.Add(new DeviceEntry("318274650", "Büro-PC", "windows", false, DeviceAssignment.User, null));
        var favorite = DeskFavorites.Save(account.Id, "318274650", "Büro");
        var own = new MyComputer { ServerId = account.Id, ServerUrl = account.ServerUrl, ServerName = "Support", DeskId = "318274650", Name = "Büro", Source = ComputerSource.OwnDevice, FavoriteId = favorite.Id };

        await MyComputers.RemoveDeviceAsync(own);
        Assert.Equal(["318274650"], _fake.RemovedDevices);
        Assert.Empty(DeskFavorites.All());

        await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RemoveDeviceAsync(own with { Source = ComputerSource.SharedDevice }));

        // the unattended access of THIS PC is switched off on the left side, not here
        SettingsService.UpdateShare(settings => settings with { Unattended = new UnattendedAccessState { ServerId = account.Id, DeskId = "246813579", Name = "ANNA-PC" } });
        var self = await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RemoveDeviceAsync(own with { DeskId = "246813579" }));
        Assert.Contains("„Zugriff auf diesen PC“ › „Optionen“", self.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_of_the_server_for_a_device_of_somebody_else_is_said()
    {
        var account = SignedIn();
        var handler = new RefusingDelete();
        DeskServers.HandlerForTests = () => handler;
        var own = new MyComputer { ServerId = account.Id, ServerUrl = account.ServerUrl, ServerName = "Support", DeskId = "318274650", Name = "Büro", Source = ComputerSource.OwnDevice };

        var refusal = await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RemoveDeviceAsync(own));

        Assert.Contains("403", refusal.Message, StringComparison.Ordinal);
    }

    private sealed class RefusingDelete : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
    }

    [Fact]
    public void Connecting_notes_the_last_time_only_for_a_remembered_computer()
    {
        var account = SignedIn();
        var favorite = DeskFavorites.Save(account.Id, "731640258", "Kasse");
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        AppClock.Pin(now);
        try
        {
            MyComputers.NoteConnected(account.Id, "731640258");
            MyComputers.NoteConnected(account.Id, "999999999");
            Assert.Equal(now, DeskComputers.Of(favorite.Id)!.LastConnected);
            Assert.Single(SettingsService.Get().Computers);
        }
        finally
        {
            AppClock.Pin(null);
        }
    }

    [Fact]
    public async Task After_a_session_with_an_unknown_ID_the_question_comes_once_and_the_answers_do_what_they_say()
    {
        var account = SignedIn();
        _fake.Sessions = [new("482915307", "MUELLER-PC", "windows", "quick", DateTimeOffset.UtcNow, null, false)];

        await RememberPrompt.SessionEndedAsync(account.Id, "482915307", null);
        var question = RememberPrompt.Pending!;
        Assert.Equal(("482915307", "MUELLER-PC", "Support"), (question.DeskId, question.SuggestedName, question.ServerName));

        // "Nicht jetzt": nothing is remembered, nothing is kept against it - the next session may ask again
        RememberPrompt.Dismiss();
        Assert.Null(RememberPrompt.Pending);
        Assert.Empty(DeskFavorites.All());
        await RememberPrompt.SessionEndedAsync(account.Id, "482915307", "Frau Müller");
        Assert.Equal("Frau Müller", RememberPrompt.Pending!.SuggestedName);

        var saved = RememberPrompt.Accept("Büro Müller");
        Assert.Equal(("482915307", "Büro Müller"), (saved.DeskId, saved.Name));
        Assert.Null(RememberPrompt.Pending);

        // a remembered computer is not asked about again
        await RememberPrompt.SessionEndedAsync(account.Id, "482915307", null);
        Assert.Null(RememberPrompt.Pending);

        // "Nie fragen": the setting goes off
        await RememberPrompt.SessionEndedAsync(account.Id, "111222333", null);
        Assert.NotNull(RememberPrompt.Pending);
        RememberPrompt.Never();
        Assert.False(SettingsService.Get().AskToRemember);
        await RememberPrompt.SessionEndedAsync(account.Id, "444555666", null);
        Assert.Null(RememberPrompt.Pending);
    }
}
