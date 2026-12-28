using System.Net;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// Step 14 A (docs/thixdesk-plan.md, "Abgleich Browser ↔ Desktop-App (entschieden)"): a server that lists "computers" keeps "Meine Computer" of the account - the client of its ways, the
/// one-time import of this computer's MatCloud entries, the merge with devices and the MatCloud groups, the writes (and the MatCloud favourite that keeps the name), the settings that
/// count for a session, the list kept here while the server cannot be reached, and a server without "computers" as before.
/// </summary>
public sealed class SavedComputersTests : IDisposable
{
    private const string KasseId = "731640258";
    private const string BueroId = "318274650";
    private const string MuellerId = "260814539";

    private readonly TestData _data = new();
    private readonly FakeDeskServer _fake = new();

    public void Dispose() => _data.Dispose();

    private DeskServerAccount SignedIn(IReadOnlyList<string>? features = null, string name = "Support", string url = "https://matdesk.test")
    {
        DeskServers.HandlerForTests = () => _fake;
        _fake.Info = new DeskInfo(1, DeskApi.KindMatDesk, name, "0.6.0", true, features ?? FakeDeskServer.ComputersFeatures);
        var account = DeskServers.SaveAsync(new DeskServerAccount { Name = name, ServerUrl = url }).GetAwaiter().GetResult();
        var token = TokenStore.Save(account.Id.ToString("D"), FakeDeskServer.Token, SecretKind.Server);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == account.Id ? item with { DeviceId = FakeDeskServer.DeviceId, ProtectedToken = token, UserName = "anna", DisplayName = "Anna" } : item)],
        });
        return DeskServers.Require(account.Id);
    }

    // The import is done (so that a test starts from the server's list alone).
    private static void Imported(DeskServerAccount account) =>
        SettingsService.Remember(settings => settings with { ComputersImported = [.. settings.ComputersImported, account.Id] });

    [Fact]
    public async Task The_matcloud_entries_of_the_server_go_up_once_and_an_entry_the_server_has_wins()
    {
        var account = SignedIn();
        var group = DeskComputers.AddGroup("Büro");
        DeskComputers.AddGroup("Leer");
        var kasse = DeskFavorites.Save(account.Id, KasseId, "Kasse (mein Name)");
        DeskComputers.SetGroup(kasse.Id, group.Id);
        DeskComputers.SetNote(kasse.Id, "Kasse 2 hakt");
        DeskComputers.SetMode(kasse.Id, DeskModes.View);
        DeskMonitorChoices.Remember(account.Id, KasseId, 1);
        DeskFavorites.Save(account.Id, MuellerId, "Frau Müller");
        DeskFavorites.Save(account.Id, BueroId, "");
        // the server knows the Büro-PC already (the browser saved it): its entry wins
        _fake.ComputerList = new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), BueroId, "Büro-PC (Server)")], [], []);

        var view = await MyComputers.LoadAsync();

        var import = Assert.Single(_fake.Imports);
        Assert.Equal(3, import.Computers.Count);
        var up = import.Computers.Single(computer => computer.DeskId == KasseId);
        Assert.Equal((kasse.Id, "Kasse (mein Name)", group.Id, "Kasse 2 hakt"), (up.Id, up.Name, up.GroupId, up.Note));
        Assert.Equal((DeskModes.View, 1), (up.Settings!.Mode, up.Settings.Monitor));
        Assert.Null(import.Computers.Single(computer => computer.DeskId == MuellerId).Settings);
        // only the groups its computers use
        Assert.Equal(["Büro"], import.Groups.Select(item => item.Name));
        Assert.Contains(account.Id, SettingsService.Get().ComputersImported);

        Assert.All(view.Computers, computer => Assert.True(computer.FromServerList));
        Assert.Equal("Büro-PC (Server)", view.Computers.Single(computer => computer.DeskId == BueroId).Name);
        var listed = view.Computers.Single(computer => computer.DeskId == KasseId);
        Assert.Equal((DeskModes.View, "Kasse 2 hakt"), (listed.Mode, listed.Note));
        Assert.NotNull(listed.SavedId);

        // the next time only the list is read
        _fake.ComputerCalls.Clear();
        await MyComputers.LoadAsync();
        Assert.Single(_fake.Imports);
        Assert.Equal([$"GET {DeskComputerPaths.Computers}"], _fake.ComputerCalls);
    }

    [Fact]
    public async Task Nothing_to_take_over_is_no_import_but_counts_as_done()
    {
        var account = SignedIn();
        await MyComputers.LoadAsync();
        Assert.Empty(_fake.Imports);
        Assert.Contains(account.Id, SettingsService.Get().ComputersImported);
        Assert.True(DeskComputerBooks.KeepsList(account.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task All_monitors_go_only_to_a_server_that_takes_them(bool takes)
    {
        var account = SignedIn();
        if (!takes)
        {
            _fake.Info = _fake.Info! with { Features = [.. _fake.Info.Features.Where(feature => feature != DeskApi.FeatureAllMonitors)] };
        }

        DeskFavorites.Save(account.Id, KasseId, "Kasse");
        DeskMonitorChoices.Remember(account.Id, KasseId, ScreenFrames.AllMonitors);
        await MyComputers.LoadAsync();

        Assert.Equal(takes ? ScreenFrames.AllMonitors : null, Assert.Single(_fake.Imports).Computers.Single().Settings?.Monitor);
        Assert.Equal(takes, DeskComputerBooks.TakesAllMonitors(account.Id));
        Assert.Null(new DeskConnectionSettings { Monitor = ScreenFrames.AllMonitors }.Problem());
        Assert.NotNull(new DeskConnectionSettings { Monitor = -1 }.Problem());
        Assert.Equal("Alle Bildschirme", DeskSettingsWords.Value("monitor", ScreenFrames.AllMonitors));

        // The kept list still knows it when it is only read again.
        await DeskComputerBooks.RefreshAsync(DeskServers.Find(account.Id)!);
        Assert.Equal(takes, DeskComputerBooks.TakesAllMonitors(account.Id));
    }

    [Fact]
    public void The_import_takes_the_entries_of_its_server_only()
    {
        var account = SignedIn();
        var other = SignedIn(name: "Andere", url: "https://other.test");
        DeskFavorites.Save(account.Id, KasseId, "Kasse");
        DeskFavorites.Save(other.Id, MuellerId, "Müller");
        var import = DeskComputerBooks.ImportOf(SettingsService.Get(), account.Id);
        Assert.Equal([KasseId], import.Computers.Select(computer => computer.DeskId));
    }

    [Fact]
    public async Task The_list_of_the_server_replaces_its_favorites_and_groups_of_one_name_are_one_on_the_page()
    {
        var account = SignedIn();
        Imported(account);
        var localOffice = DeskComputers.AddGroup("Büro");
        DeskComputers.AddGroup("Privat");
        DeskFavorites.Save(account.Id, MuellerId, "Alter Favorit");
        var serverOffice = new DeskComputerGroup(Guid.NewGuid(), "büro", 1024);
        var viewOnly = new DeskProfile(Guid.NewGuid(), "Nur schauen", new DeskConnectionSettings { Mode = DeskModes.View, Quality = "low" }, IsDefault: true);
        _fake.ComputerList = new DeskComputerList(
            [
                new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse", serverOffice.Id, "Notiz"),
                new DeskSavedComputer(Guid.NewGuid(), BueroId, "Anna-PC", Settings: new DeskConnectionSettings { Mode = DeskModes.Control }),
            ],
            [serverOffice],
            [viewOnly]);
        _fake.Devices.Add(new DeviceEntry(KasseId, "KASSE-01", "windows", true, DeviceAssignment.User, null) { LastSeen = AppClock.UtcNow });

        var view = await MyComputers.LoadAsync();

        // the old favourite of this server is not in the list (the server's list counts); the device and the saved computer are one entry
        Assert.Equal([BueroId, KasseId], view.Computers.Select(computer => computer.DeskId).Order());
        var kasse = view.Computers.Single(computer => computer.DeskId == KasseId);
        Assert.Equal(("Kasse", true, ComputerSource.OwnDevice, "KASSE-01"), (kasse.Name, kasse.Online, kasse.Source, kasse.ServerSideName));
        // the default profile says "Nur ansehen"; Anna's PC's own setting says "Steuern"
        Assert.Equal(DeskModes.View, kasse.Mode);
        Assert.Equal(DeskModes.Control, view.Computers.Single(computer => computer.DeskId == BueroId).Mode);

        var sections = MyComputers.Sections(SettingsService.Get(), view.Computers);
        Assert.Equal(["Büro", "Privat", null], sections.Select(section => section.Group?.Name));
        var office = sections[0];
        Assert.Equal(localOffice.Id, office.View!.LocalId);
        Assert.Equal([serverOffice.Id], office.View.Parts.Select(part => part.GroupId));
        Assert.Equal(["Kasse"], office.Computers.Select(computer => computer.Name));
        Assert.Equal(["Anna-PC"], sections[2].Computers.Select(computer => computer.Name));
        // the search finds the server's group by its name too
        Assert.Equal(["Kasse"], MyComputers.Sections(SettingsService.Get(), view.Computers, "büro").SelectMany(section => section.Computers).Select(computer => computer.Name));
    }

    [Fact]
    public async Task What_counts_for_a_session_is_the_computer_over_its_profile_over_its_groups_over_the_default()
    {
        var account = SignedIn();
        Imported(account);
        var standard = new DeskProfile(Guid.NewGuid(), "Standard", new DeskConnectionSettings { Quality = "low", Sound = true, Monitor = 0 }, IsDefault: true);
        var dongle = new DeskProfile(Guid.NewGuid(), "Dongle", new DeskConnectionSettings { Quality = "high", Resolution = "1920x1080" });
        var team = new DeskProfile(Guid.NewGuid(), "Team", new DeskConnectionSettings { Picture = DeskApi.PictureTiles, Quality = "balanced" });
        var group = new DeskComputerGroup(Guid.NewGuid(), "Kunden", 1024, team.Id);
        _fake.ComputerList = new DeskComputerList(
            [
                new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse", group.Id, ProfileId: dongle.Id, Settings: new DeskConnectionSettings { Monitor = 2 }),
                new DeskSavedComputer(Guid.NewGuid(), BueroId, "Büro", group.Id),
                new DeskSavedComputer(Guid.NewGuid(), MuellerId, "Müller"),
            ],
            [group],
            [standard, dongle, team]);
        await MyComputers.LoadAsync();

        var kasse = DeskComputerBooks.EffectiveFor(account.Id, KasseId)!;
        Assert.Equal((2, "high", "1920x1080", true), (kasse.Monitor, kasse.Quality, kasse.Resolution, kasse.Sound));
        Assert.Null(kasse.Picture);
        var buero = DeskComputerBooks.EffectiveFor(account.Id, BueroId)!;
        Assert.Equal((DeskApi.PictureTiles, "balanced", true), (buero.Picture, buero.Quality, buero.Sound));
        Assert.Equal("low", DeskComputerBooks.EffectiveFor(account.Id, MuellerId)!.Quality);
        // a computer that is not saved gets the default profile; a server without a list nothing
        Assert.Equal("low", DeskComputerBooks.EffectiveFor(account.Id, "999888777")!.Quality);
        Assert.Null(DeskComputerBooks.EffectiveFor(Guid.NewGuid(), KasseId));

        // what the dialog shows as "wie Profil": what counts without the computer's own values
        var saved = DeskComputerBooks.Find(account.Id, KasseId)!;
        Assert.Equal(0, DeskComputerBooks.BelowOwn(account.Id, saved, dongle.Id).Monitor);
        Assert.Equal("balanced", DeskComputerBooks.BelowOwn(account.Id, saved, null).Quality);
        Assert.Equal("low", DeskComputerBooks.BelowProfile(account.Id, dongle).Quality);
        Assert.Null(DeskComputerBooks.BelowProfile(account.Id, standard).Quality);
    }

    [Fact]
    public async Task The_list_shows_from_this_computer_while_the_server_cannot_be_reached()
    {
        var account = SignedIn();
        Imported(account);
        _fake.ComputerList = new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse")], [], []);
        await MyComputers.LoadAsync();

        // as after a new start: only the file is left
        DeskComputerBooks.ForgetMemoryForTests();
        DeskServers.ForgetInfo();
        _fake.Unreachable = true;
        var view = await MyComputers.LoadAsync();
        var kasse = Assert.Single(view.Computers);
        Assert.Equal(("Kasse", (bool?)null, true), (kasse.Name, kasse.Online, kasse.FromServerList));
        Assert.True(view.Problems.ContainsKey(account.Id));

        // only the list cannot be read: the devices answer, the list stays as it was and says why
        _fake.Unreachable = false;
        _fake.ComputersUnreachable = true;
        DeskServers.ForgetInfo();
        view = await MyComputers.LoadAsync();
        Assert.Equal(["Kasse"], view.Computers.Select(computer => computer.Name));
        Assert.Contains("nicht erreichbar", view.Problems[account.Id], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_without_computers_again_brings_the_favorites_back()
    {
        var account = SignedIn();
        DeskFavorites.Save(account.Id, KasseId, "Kasse");
        await MyComputers.LoadAsync();
        Assert.True(DeskComputerBooks.KeepsList(account.Id));

        _fake.Info = _fake.Info! with { Features = [.. DeskApi.Features, DeskApi.FeatureUnattended] };
        DeskServers.ForgetInfo();
        var view = await MyComputers.LoadAsync();
        Assert.False(DeskComputerBooks.KeepsList(account.Id));
        var kasse = Assert.Single(view.Computers);
        Assert.Equal((false, "Kasse"), (kasse.FromServerList, kasse.Name));
    }

    [Fact]
    public async Task Every_change_goes_to_the_server_and_the_matcloud_favorite_keeps_the_name()
    {
        var account = SignedIn();
        Imported(account);
        var localGroup = DeskComputers.AddGroup("Büro");
        _fake.Devices.Add(new DeviceEntry(KasseId, "KASSE-01", "windows", true, DeviceAssignment.User, null));
        var device = (await MyComputers.LoadAsync()).Computers.Single();
        Assert.False(device.IsRemembered);

        // remember: an entry on the server and the favourite (for older versions) with the same name
        await MyComputers.RememberAsync(device, "Kasse Hamburg");
        var saved = Assert.Single(_fake.ComputerList.Computers);
        Assert.Equal(("Kasse Hamburg", KasseId), (saved.Name, saved.DeskId));
        Assert.Equal("Kasse Hamburg", DeskFavorites.Find(account.Id, KasseId)!.Name);
        var entry = MyComputers.Merge(SettingsService.Get(), []).Computers.Single();
        Assert.Equal((saved.Id, true), (entry.SavedId, entry.IsRemembered));

        await MyComputers.RenameAsync(entry, "Kasse HH");
        Assert.Equal("Kasse HH", _fake.ComputerList.Computers.Single().Name);
        Assert.Equal("Kasse HH", DeskFavorites.Find(account.Id, KasseId)!.Name);
        await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RenameAsync(entry, " "));
        await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RenameAsync(entry, new string('x', 61)));

        // into the page's group "Büro": the server gets a group of that name (with the id of the MatCloud group), and the computer is in it
        var office = MyComputers.GroupViews(SettingsService.Get()).Single();
        await MyComputers.MoveToGroupAsync(entry, office);
        var serverGroup = Assert.Single(_fake.ComputerList.Groups);
        Assert.Equal((localGroup.Id, "Büro"), (serverGroup.Id, serverGroup.Name));
        Assert.Equal(serverGroup.Id, _fake.ComputerList.Computers.Single().GroupId);
        Assert.Equal(["Büro"], MyComputers.Sections(SettingsService.Get(), MyComputers.Merge(SettingsService.Get(), []).Computers).Where(section => section.Computers.Count > 0).Select(section => section.Group?.Name));

        entry = MyComputers.Merge(SettingsService.Get(), []).Computers.Single();
        await MyComputers.MoveToNewGroupAsync(entry, "Kunden");
        Assert.Equal(["Büro", "Kunden"], _fake.ComputerList.Groups.Select(group => group.Name).Order());
        Assert.Equal("Kunden", _fake.ComputerList.Groups.Single(group => group.Id == _fake.ComputerList.Computers.Single().GroupId).Name);

        await MyComputers.SetNoteAsync(entry, "  Drucker links ");
        Assert.Equal("Drucker links", _fake.ComputerList.Computers.Single().Note);
        await MyComputers.SetModeAsync(entry, DeskModes.View);
        Assert.Equal(DeskModes.View, _fake.ComputerList.Computers.Single().Settings!.Mode);
        await MyComputers.SetModeAsync(entry, null);
        Assert.Null(_fake.ComputerList.Computers.Single().Settings);

        // the dialog: profile and own settings; the session bar: what the session shows, the rest stays
        var profile = await DeskComputerBooks.SaveProfileAsync(account.Id, new DeskProfile(Guid.NewGuid(), "Wartung", new DeskConnectionSettings { Quality = "high" }));
        entry = MyComputers.Merge(SettingsService.Get(), []).Computers.Single();
        await MyComputers.SaveSettingsAsync(entry, profile.Id, new DeskConnectionSettings { Mode = DeskModes.View, Resolution = "auto" });
        Assert.Equal((profile.Id, DeskModes.View, "auto"), (_fake.ComputerList.Computers.Single().ProfileId, _fake.ComputerList.Computers.Single().Settings!.Mode, _fake.ComputerList.Computers.Single().Settings!.Resolution));
        await MyComputers.RememberSessionSettingsAsync(account.Id, KasseId, "egal", new DeskConnectionSettings { Monitor = 1, Quality = "low", Clipboard = false, Sound = true, Files = true });
        var remembered = _fake.ComputerList.Computers.Single();
        Assert.Equal((profile.Id, "Kasse HH"), (remembered.ProfileId, remembered.Name));
        Assert.Equal((DeskModes.View, "auto", 1, "low", false, true, true), (remembered.Settings!.Mode, remembered.Settings.Resolution, remembered.Settings.Monitor, remembered.Settings.Quality, remembered.Settings.Clipboard, remembered.Settings.Sound, remembered.Settings.Files));

        // forget: away on the server and in MatCloud
        entry = MyComputers.Merge(SettingsService.Get(), []).Computers.Single(computer => computer.SavedId is not null);
        await MyComputers.ForgetAsync(entry);
        Assert.Empty(_fake.ComputerList.Computers);
        Assert.Null(DeskFavorites.Find(account.Id, KasseId));
        Assert.Empty(MyComputers.Merge(SettingsService.Get(), []).Computers);
    }

    [Fact]
    public async Task A_session_that_ends_asks_to_remember_unless_the_server_has_the_computer_and_the_answer_goes_there()
    {
        var account = SignedIn();
        Imported(account);
        _fake.ComputerList = new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse")], [], []);
        await MyComputers.LoadAsync();

        await RememberPrompt.SessionEndedAsync(account.Id, KasseId, null);
        Assert.Null(RememberPrompt.Pending);
        await RememberPrompt.SessionEndedAsync(account.Id, MuellerId, "Frau Müller");
        await RememberPrompt.AcceptAsync(null);
        Assert.Equal("Frau Müller", _fake.ComputerList.Computers.Single(computer => computer.DeskId == MuellerId).Name);
        Assert.Equal("Frau Müller", DeskFavorites.Find(account.Id, MuellerId)!.Name);
    }

    [Fact]
    public async Task Groups_and_profiles_change_on_the_server()
    {
        var account = SignedIn();
        Imported(account);
        var first = new DeskComputerGroup(Guid.NewGuid(), "Erste", 1024);
        var second = new DeskComputerGroup(Guid.NewGuid(), "Zweite", 2048);
        _fake.ComputerList = new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse", second.Id)], [first, second], []);
        await MyComputers.LoadAsync();

        var views = MyComputers.GroupViews(SettingsService.Get());
        await MyComputers.MoveGroupAsync(views[1], -1);
        Assert.Equal(["Zweite", "Erste"], MyComputers.GroupViews(SettingsService.Get()).Select(view => view.Name));
        Assert.Equal(["Zweite", "Erste"], _fake.ComputerList.Groups.OrderBy(group => group.Order).Select(group => group.Name));

        var zweite = MyComputers.GroupViews(SettingsService.Get())[0];
        await MyComputers.RenameGroupAsync(zweite, "Kunden");
        Assert.Contains(_fake.ComputerList.Groups, group => group.Name == "Kunden");
        await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RenameGroupAsync(MyComputers.GroupViews(SettingsService.Get())[0], "erste"));

        // a profile for the group; deleting the profile takes it from the group; the default goes from one to the other
        var team = await DeskComputerBooks.SaveProfileAsync(account.Id, new DeskProfile(Guid.NewGuid(), "Team", new DeskConnectionSettings { Sound = true }, IsDefault: true));
        var other = await DeskComputerBooks.SaveProfileAsync(account.Id, new DeskProfile(Guid.NewGuid(), "Anders", DeskConnectionSettings.Empty));
        await Assert.ThrowsAsync<BusinessException>(() => DeskComputerBooks.SaveProfileAsync(account.Id, new DeskProfile(Guid.NewGuid(), "team", DeskConnectionSettings.Empty)));
        await MyComputers.SetGroupProfileAsync(MyComputers.GroupViews(SettingsService.Get())[0].Parts.Single(), team.Id);
        Assert.Equal(team.Id, _fake.ComputerList.Groups.Single(group => group.Name == "Kunden").ProfileId);
        Assert.True(DeskComputerBooks.EffectiveFor(account.Id, KasseId)!.Sound);
        await DeskComputerBooks.SetDefaultProfileAsync(account.Id, other.Id);
        Assert.Equal(["Anders"], DeskComputerBooks.Profiles(account.Id).Where(profile => profile.IsDefault).Select(profile => profile.Name));
        await DeskComputerBooks.DeleteProfileAsync(account.Id, team.Id);
        Assert.Null(DeskComputerBooks.Of(account.Id)!.Groups.Single(group => group.Name == "Kunden").ProfileId);
        Assert.Equal(["Anders"], DeskComputerBooks.Profiles(account.Id).Select(profile => profile.Name));
        await DeskComputerBooks.SetDefaultProfileAsync(account.Id, null);
        Assert.DoesNotContain(DeskComputerBooks.Profiles(account.Id), profile => profile.IsDefault);

        await MyComputers.DeleteGroupAsync(MyComputers.GroupViews(SettingsService.Get())[0]);
        Assert.Null(_fake.ComputerList.Computers.Single().GroupId);
        Assert.Null(DeskComputerBooks.Find(account.Id, KasseId)!.GroupId);
    }

    [Fact]
    public async Task The_client_says_every_refusal_in_words_and_reads_the_list_again_when_it_is_old()
    {
        var account = SignedIn();
        Imported(account);
        _fake.ComputerList = new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse")], [], []);
        var list = await DeskComputerClient.ListAsync(account.Id);
        Assert.Equal("Kasse", list.Computers.Single().Name);
        Assert.Contains($"Bearer {FakeDeskServer.Token}", _fake.Authorizations);
        await MyComputers.LoadAsync();

        _fake.ComputerRefusal = (HttpStatusCode.Conflict, "too_many");
        var tooMany = await Assert.ThrowsAsync<DeskListRefusedException>(() => DeskComputerBooks.SaveComputerAsync(account.Id, new DeskSavedComputer(Guid.NewGuid(), BueroId, "Büro")));
        Assert.Contains("Grenze erreicht", tooMany.Message, StringComparison.Ordinal);
        Assert.False(tooMany.ListIsStale);

        // the server does not know a group this computer still has: said, and the list is read again
        _fake.ComputerRefusal = null;
        _fake.ComputerCalls.Clear();
        var stale = await Assert.ThrowsAsync<DeskListRefusedException>(() => DeskComputerBooks.SaveComputerAsync(account.Id, new DeskSavedComputer(Guid.NewGuid(), BueroId, "Büro", Guid.NewGuid())));
        Assert.True(stale.ListIsStale);
        Assert.Contains("Gruppe", stale.Message, StringComparison.Ordinal);
        for (var tries = 0; tries < 100 && !_fake.ComputerCalls.Contains($"GET {DeskComputerPaths.Computers}"); tries++)
        {
            await Task.Delay(20);
        }

        Assert.Contains($"GET {DeskComputerPaths.Computers}", _fake.ComputerCalls);
        Assert.Equal("„Support“ speichert keine Computer.", DeskComputerClient.Refusal("Support", null, HttpStatusCode.NotImplemented));
        Assert.Contains("403", DeskComputerClient.Refusal("Support", "forbidden", HttpStatusCode.Forbidden), StringComparison.Ordinal);
        Assert.Equal("Das ist zu viel auf einmal für „Support“ (höchstens 64 KB je Eintrag, 2 MB beim Übernehmen).", DeskComputerClient.Refusal("Support", "too_large", HttpStatusCode.RequestEntityTooLarge));
        await Assert.ThrowsAsync<BusinessException>(() => DeskComputerBooks.SaveProfileAsync(account.Id, new DeskProfile(Guid.NewGuid(), "Kaputt", new DeskConnectionSettings { Quality = "ultra" })));

        // a 401 signs this computer out there, as every Desk call does
        _fake.TokenValid = false;
        var signedOut = await Assert.ThrowsAsync<BusinessException>(() => DeskComputerClient.ListAsync(account.Id));
        Assert.Contains("nicht mehr angemeldet", signedOut.Message, StringComparison.Ordinal);
        Assert.False(DeskServers.Require(account.Id).IsSignedIn);
    }

    [Fact]
    public async Task Removing_the_account_takes_its_list_with_it()
    {
        var account = SignedIn();
        Imported(account);
        _fake.ComputerList = new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), KasseId, "Kasse")], [], []);
        await MyComputers.LoadAsync();
        Assert.True(File.Exists(Path.Combine(AppPaths.ComputersDirectory, account.Id.ToString("N") + ".json")));
        await DeskServers.SignOutAsync(account.Id);
        DeskServers.Delete(account.Id);
        Assert.False(File.Exists(Path.Combine(AppPaths.ComputersDirectory, account.Id.ToString("N") + ".json")));
        Assert.Null(DeskComputerBooks.Of(account.Id));
    }

    [Fact]
    public async Task A_usb_device_remembered_in_the_session_becomes_a_rule_of_the_computers_own_settings()
    {
        var account = SignedIn();
        Imported(account);
        var dongle = new DeskUsbRule(0x096e, 0x0006, null, "Dongle", true);
        _fake.ComputerList = new DeskComputerList([], [], [new DeskProfile(Guid.NewGuid(), "Wartung", new DeskConnectionSettings { Usb = [dongle] }, IsDefault: true)]);
        await MyComputers.LoadAsync();
        var stick = new Core.Business.Usb.UsbDeviceInfo("1-2", 0x0781, 0x5567, "SanDisk Stick", Core.Business.Usb.UsbShareState.NotShared) { Serial = "4C53" };

        // a computer that is not saved yet is saved by it; its own list starts from the one that counts (the default profile's dongle stays)
        await MyComputers.RememberUsbAsync(account.Id, KasseId, "Kasse", stick, auto: false);
        var saved = _fake.ComputerList.Computers.Single();
        Assert.Equal((KasseId, "Kasse"), (saved.DeskId, saved.Name));
        Assert.Equal([dongle, new DeskUsbRule(0x0781, 0x5567, "4C53", "SanDisk Stick", false)], saved.Settings!.Usb!);
        Assert.Equal("Kasse", DeskFavorites.Find(account.Id, KasseId)!.Name);

        // "automatisch anbieten": the same rule, now Auto - in the place it had; the session's effective rules follow
        await MyComputers.RememberUsbAsync(account.Id, KasseId, "egal", stick, auto: true);
        saved = _fake.ComputerList.Computers.Single();
        Assert.Equal([dongle, new DeskUsbRule(0x0781, 0x5567, "4C53", "SanDisk Stick", true)], saved.Settings!.Usb!);
        Assert.Equal("Kasse", saved.Name);
        Assert.True(DeskComputerBooks.EffectiveFor(account.Id, KasseId)!.Usb!.Single(rule => rule.Vid == 0x0781).Auto);

        // the tick taken off: the rule goes, the rest stays
        await MyComputers.ForgetUsbAsync(account.Id, KasseId, "Kasse", stick);
        Assert.Equal([dongle], _fake.ComputerList.Computers.Single().Settings!.Usb!);

        // a server that keeps no list: said in words
        var plain = SignedIn(DeskApi.Features, "Alt", "https://alt.test");
        await Assert.ThrowsAsync<BusinessException>(() => MyComputers.RememberUsbAsync(plain.Id, KasseId, "Kasse", stick, auto: false));
    }

    [Fact]
    public void The_rule_of_a_device_keeps_its_serial_and_a_short_name_and_a_list_holds_twenty()
    {
        var device = new Core.Business.Usb.UsbDeviceInfo("1-2", 0x0781, 0x5567, "  " + new string('S', 70) + " ", Core.Business.Usb.UsbShareState.Shared) { Serial = new string('9', 129) };
        var rule = Core.Business.Usb.UsbRuleEdits.RuleFor(device, auto: true);
        Assert.Equal((0x0781, 0x5567, (string?)null, true), (rule.Vid, rule.Pid, rule.Serial, rule.Auto));
        Assert.Equal(DeskComputerLimits.MaxName, rule.Name!.Length);
        Assert.Null(new DeskConnectionSettings { Usb = [rule] }.Problem());

        // a rule without a serial means the device too: it is replaced, not doubled
        var stick = device with { Name = "Stick", Serial = "4C53" };
        var list = Core.Business.Usb.UsbRuleEdits.Put([new DeskUsbRule(0x0001, 0x0001), new DeskUsbRule(0x0781, 0x5567, null, "alt")], stick, auto: false);
        Assert.Equal([new DeskUsbRule(0x0001, 0x0001), new DeskUsbRule(0x0781, 0x5567, "4C53", "Stick")], list);
        Assert.Same(list[1], Core.Business.Usb.UsbRuleEdits.Find(list, stick));
        Assert.Equal([new DeskUsbRule(0x0001, 0x0001)], Core.Business.Usb.UsbRuleEdits.Remove(list, stick));
        Assert.Equal([new DeskUsbRule(0x0001, 0x0001, null, null, true), list[1]], Core.Business.Usb.UsbRuleEdits.SetAuto(list, 0, true));
        Assert.Equal([list[1]], Core.Business.Usb.UsbRuleEdits.RemoveAt(list, 0));

        // twenty at most (the server's limit), said in words; replacing one in a full list is fine
        var full = Enumerable.Range(1, DeskComputerLimits.MaxUsbRules).Select(pid => new DeskUsbRule(0x1234, pid)).ToList();
        var refusal = Assert.Throws<BusinessException>(() => Core.Business.Usb.UsbRuleEdits.Put(full, stick, auto: false));
        Assert.Equal("Für einen Computer lassen sich höchstens 20 USB-Geräte merken.", refusal.Message);
        Assert.Equal(DeskComputerLimits.MaxUsbRules, Core.Business.Usb.UsbRuleEdits.Put(full, stick with { Vid = 0x1234, Pid = 3 }, auto: true).Count);
    }

    [Fact]
    public void The_words_are_there_in_german_and_english_for_every_key()
    {
        Assert.Equal(DeskSettingsWords.German.Keys.Order(), DeskSettingsWords.English.Keys.Order());
        Assert.All(DeskSettingsWords.English.Values, text => Assert.False(string.IsNullOrWhiteSpace(text)));
        try
        {
            Assert.Equal("wie Profil (Nur ansehen)", DeskSettingsWords.Say("likeProfile", DeskSettingsWords.Value("mode", DeskModes.View)));
            Assert.Equal("Bildschirm 2", DeskSettingsWords.Value("monitor", 1));
            Assert.Equal("1920 × 1080", DeskSettingsWords.Value("resolution", "1920x1080"));
            DeskSettingsWords.Language = "en";
            Assert.Equal("as profile (View only)", DeskSettingsWords.Say("likeProfile", DeskSettingsWords.Value("mode", DeskModes.View)));
            Assert.Equal("Monitor 1 (main screen)", DeskSettingsWords.Value("monitor", 0));
        }
        finally
        {
            DeskSettingsWords.Language = "de";
        }
    }
}
