using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// Step 17 of docs/thixdesk-plan.md in Matgate (QuickDesk on the iPhone and iPad, Mat.Desk.Server 0.11.0): the waiting list names what a host is (<c>device</c>: phone/tablet, absent = PC), its system
/// (<c>os</c>: ios, android, …) and whether it can only be watched (<c>viewOnly</c>). Such a host is asked for in "view" whatever was chosen, is offered nothing but "Ansehen", and its session never asks for
/// control - a request the server answers with "unsupported" anyway is a plain sentence and is not made again.
/// </summary>
public sealed partial class DeskTests
{
    private const string PhoneId = "615204873";
    private const string TabletId = "700300100";

    private static List<DeskSessionEntry> PhoneSessions(DateTimeOffset now) =>
    [
        new("482915307", "MUELLER-PC", "windows", "quick", now.AddMinutes(-2), "K7Q2", false) { ViewMode = true },
        new(PhoneId, "iPhone Frau Müller", DeskApi.OsIos, "quick", now.AddMinutes(-1), "K7Q2", false) { ViewMode = true, Device = DeskDevices.Phone, ViewOnly = true },
        new(TabletId, "Tablet Lager", DeskApi.OsAndroid, "device", now.AddMinutes(-9), null, false) { ViewMode = true, Device = DeskDevices.Tablet },
    ];

    [Fact]
    public async Task The_waiting_list_carries_the_device_the_system_and_view_only_into_my_computers()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { Sessions = PhoneSessions(AppClock.UtcNow) };
        var account = await SignedInAsync(fake);
        DeskFavorites.Save(account.Id, PhoneId, "Handy Frau Müller");
        DeskFavorites.Save(account.Id, "482915307", "");

        // the list as the server writes it: a PC leaves "device" and "viewOnly" out
        var entries = await DeskClient.SessionsAsync(account.Id);
        var pc = entries.Single(entry => entry.DeskId == "482915307");
        Assert.Equal(((string?)null, false, DeskDevices.Pc), (pc.Device, pc.ViewOnly, DeskHosts.DeviceOf(pc)));
        var phone = entries.Single(entry => entry.DeskId == PhoneId);
        Assert.Equal((DeskDevices.Phone, true, "ios"), (phone.Device, phone.ViewOnly, phone.Os));

        var view = await MyComputers.LoadAsync();
        var remembered = view.Computers.Single(computer => computer.DeskId == PhoneId);
        Assert.Equal((ComputerSource.QuickHost, DeskDevices.Phone, true, true), (remembered.Source, remembered.Device, remembered.ViewOnly, remembered.IsMobile));
        Assert.Equal(("iOS", "Handy · iOS"), (remembered.OsName, remembered.SystemText));
        Assert.Equal([DeskModes.View], remembered.Modes);

        // a device of the server that is a tablet (not only to be watched): both modes, its kind in words
        var tablet = view.Computers.Single(computer => computer.DeskId == TabletId);
        Assert.Equal((ComputerSource.SharedDevice, DeskDevices.Tablet, false), (tablet.Source, tablet.Device, tablet.ViewOnly));
        Assert.Equal("Tablet · Android", tablet.SystemText);
        Assert.Equal([DeskModes.Control, DeskModes.View], tablet.Modes);

        // a PC stays a PC
        var mueller = view.Computers.Single(computer => computer.DeskId == "482915307");
        Assert.Equal((DeskDevices.Pc, false, "Windows"), (mueller.Device, mueller.ViewOnly, mueller.SystemText));

        // once the phone has gone, the remembered entry is a favourite of unknown state again - and a PC as far as anybody knows
        fake.Sessions = [];
        var gone = (await MyComputers.LoadAsync()).Computers.Single(computer => computer.DeskId == PhoneId);
        Assert.Equal((ComputerSource.Favorite, DeskDevices.Pc, false, (bool?)null), (gone.Source, gone.Device, gone.ViewOnly, gone.Online));
    }

    [Fact]
    public void The_system_and_the_device_are_said_in_words()
    {
        Assert.Equal(["iOS", "Android", "Windows", "macOS", "Linux"], new[] { "ios", "android", "windows", "macos", "linux" }.Select(DeskHosts.OsName));
        Assert.Equal("iOS", DeskHosts.OsName(" IOS "));
        Assert.Equal("", DeskHosts.OsName(null));
        Assert.Equal("", DeskHosts.OsName("  "));
        // a word the app does not know stands as the server sent it - cleaned and short
        Assert.Equal("haiku", DeskHosts.OsName("haiku"));
        Assert.Equal("evil", DeskHosts.OsName("\u202Eevil\u0007"));
        Assert.Equal(DeskHosts.MaxOsLength, DeskHosts.OsName(new string('x', 100)).Length);

        Assert.Equal([DeskDevices.Pc, DeskDevices.Phone, DeskDevices.Tablet, DeskDevices.Pc], new[] { null, "PHONE", " tablet ", "watch" }.Select(DeskHosts.DeviceOf));
        Assert.Equal(["PC", "Handy", "Tablet"], new[] { DeskDevices.Pc, DeskDevices.Phone, DeskDevices.Tablet }.Select(DeskHosts.DeviceName));
        Assert.Equal("Handy · iOS", DeskHosts.Describe("ios", "phone"));
        Assert.Equal("Tablet · Android", DeskHosts.Describe("android", "tablet"));
        Assert.Equal("Windows", DeskHosts.Describe("windows", null));
        Assert.Equal("Handy", DeskHosts.Describe(null, "phone"));
        Assert.Equal("", DeskHosts.Describe(null, null));
    }

    [Fact]
    public void A_host_that_can_only_be_watched_is_offered_nothing_but_watching()
    {
        // whatever was chosen: "view"
        Assert.Equal(DeskModes.View, DeskHosts.ModeFor(DeskModes.Control, viewOnly: true));
        Assert.Equal(DeskModes.View, DeskHosts.ModeFor(null, viewOnly: true));
        Assert.Equal(DeskModes.Control, DeskHosts.ModeFor(DeskModes.Control, viewOnly: false));
        Assert.Equal(DeskModes.View, DeskHosts.ModeFor(DeskModes.View, viewOnly: false));
        Assert.Equal(DeskModes.Control, DeskHosts.ModeFor("steer", viewOnly: false));

        Assert.Equal([DeskModes.View], DeskHosts.Modes(viewOnly: true, canView: true));
        Assert.Equal([DeskModes.View], DeskHosts.Modes(viewOnly: true, canView: false));
        Assert.Equal([DeskModes.Control, DeskModes.View], DeskHosts.Modes(viewOnly: false, canView: true));
        Assert.Equal([DeskModes.Control], DeskHosts.Modes(viewOnly: false, canView: false));

        // "kann „Nur ansehen“ nicht" is for an older program - never for a host that only watches
        Assert.False(DeskHosts.CannotView(DeskModes.View, hostCanView: false, viewOnly: true));
        Assert.True(DeskHosts.CannotView(DeskModes.View, hostCanView: false, viewOnly: false));
        Assert.False(DeskHosts.CannotView(DeskModes.View, hostCanView: null, viewOnly: false));
        Assert.False(DeskHosts.CannotView(DeskModes.Control, hostCanView: false, viewOnly: false));

        Assert.False(DeskHosts.CanRequestControl(viewOnly: true));
        Assert.True(DeskHosts.CanRequestControl(viewOnly: false));
        Assert.Equal([false, false, true, true], new[] { DeskDevices.Phone, DeskDevices.Tablet, DeskDevices.Pc, null }.Select(device => DeskHosts.CanOfferPermanent(device, viewOnly: false)));
        Assert.False(DeskHosts.CanOfferPermanent(DeskDevices.Pc, viewOnly: true));

        // only "unsupported" says that the host can only be watched
        Assert.True(DeskHosts.ShowsViewOnly(new DeskModeChange(DeskModes.View, DeskModeReasons.Unsupported)));
        Assert.All(new[] { DeskModeReasons.Declined, DeskModeReasons.Timeout, DeskModeReasons.NotAllowed, DeskModeReasons.Start, DeskModeReasons.Revoked },
            reason => Assert.False(DeskHosts.ShowsViewOnly(new DeskModeChange(DeskModes.View, reason))));
        Assert.Equal("Dieses Gerät kann man nur ansehen.", DeskModeWords.Message(new DeskModeChange(DeskModes.View, DeskModeReasons.Unsupported), "iPhone"));
        Assert.Equal(("Nur ansehen", "Ansehen"), (DeskHosts.ViewOnlyBadge, DeskHosts.ViewAction));
        Assert.StartsWith("Dieses Gerät kann man nur ansehen", DeskHosts.ViewOnlyTip, StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_without_a_picture_says_what_it_waits_for()
    {
        // allowing the session is not enough on a phone: its person has to share the screen
        Assert.Equal("Warte auf die Freigabe am Handy …", DeskHosts.NoPictureTitle(DeskDevices.Phone, viewOnly: true));
        Assert.Equal("Warte auf die Freigabe am Tablet …", DeskHosts.NoPictureTitle(DeskDevices.Tablet, viewOnly: false));
        // learned in the session (a typed ID): what it is stays unknown
        Assert.Equal("Warte auf die Freigabe am anderen Gerät …", DeskHosts.NoPictureTitle(null, viewOnly: true));

        // nothing known, or a PC: it sends its picture by itself
        Assert.Equal("Warte auf das Bild …", DeskHosts.NoPictureTitle(null, viewOnly: false));
        Assert.Equal("Warte auf das Bild …", DeskHosts.NoPictureTitle(DeskDevices.Pc, viewOnly: false));
    }

    [Fact]
    public async Task An_open_session_has_no_picture_until_the_first_one_arrives()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, _) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DeskPhase.Open, session.Screen.Phase);
        Assert.False(session.Screen.HasPicture);

        for (var seq = 1; seq <= 2; seq++)
        {
            await FakeDeskScreenServer.Send(session.Far, ScreenTiles.Op, new() { ["seq"] = seq, ["format"] = ScreenTiles.Format, ["x"] = 0, ["y"] = 0, ["width"] = 2, ["height"] = 1, ["screenWidth"] = 4, ["screenHeight"] = 2 },
                ScreenTiles.Pack(new byte[8], 8, 0, 0, 2, 1));
            Assert.Equal("screen.ack", (await FakeDeskScreenServer.Receive(session.Far)).Op);
        }

        Assert.True(session.Screen.HasPicture);
        Assert.Equal(1, session.PicturesStarted());
    }

    [Fact]
    public async Task A_session_with_a_host_that_can_only_be_watched_never_asks_for_control()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, hello) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View,
            target => target with { HostViewOnly = true, HostDevice = DeskDevices.Phone });
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DeskModes.View, hello["mode"]!.GetValue<string>());
        Assert.True(session.Screen.HostViewOnly);
        Assert.Equal(DeskModes.View, session.Screen.Mode);
        Assert.False(session.Screen.RequestControl(), "a host that can only be watched is never asked");

        // nothing went: the first message after the handshake is the next one this computer sends
        Assert.True(session.Screen.OfferPermanent());
        Assert.Equal(DeskOps.OfferPermanent, (await FakeDeskScreenServer.Receive(session.Far)).Op);
    }

    [Fact]
    public async Task A_request_the_server_answers_with_unsupported_says_the_host_can_only_be_watched_and_is_not_made_again()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        // a typed ID: nobody said what the host is
        var (session, _) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(session.Screen.HostViewOnly);
        Assert.True(session.Screen.RequestControl());
        Assert.Equal(DeskOps.RequestControl, (await FakeDeskScreenServer.Receive(session.Far)).Op);

        // the server answers itself: the host can only be watched
        await session.Mode(DeskModes.View, DeskModeReasons.Unsupported);
        await session.WaitForAsync(() => session.Changes.Count == 2);
        Assert.True(session.Screen.HostViewOnly);
        Assert.Equal(DeskModes.View, session.Screen.Mode);
        Assert.Equal("Dieses Gerät kann man nur ansehen.", DeskModeWords.Message(session.Changes[^1], "iPhone"));

        // and it is not asked again
        Assert.False(session.Screen.RequestControl());
        Assert.True(session.Screen.OfferPermanent());
        Assert.Equal(DeskOps.OfferPermanent, (await FakeDeskScreenServer.Receive(session.Far)).Op);
    }
}
