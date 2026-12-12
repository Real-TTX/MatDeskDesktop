using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using QuickDesk.Business;
using QuickDesk.Windows;
using MatDesk.Core.Business;

namespace QuickDesk.Tests;

/// <summary>
/// The master server: a QuickDesk whose file name names no server connects to it at once (no invitation, no name of a support); "Andere Adresse" still lets the person type
/// another one; the master's "invite" mode refuses a host without an invitation, which the window says in words - once, no retry. The master is always a stand-in here
/// (the window takes its address as a parameter): no test reaches desk.matcloud.info.
/// </summary>
public sealed class QuickDeskMasterTests
{
    private static readonly Uri StandIn = new("https://desk.example.net");

    [Fact]
    public void TheMasterIsDeskMatcloudInfoAndAPlainFileNamesNoServer()
    {
        Assert.Equal("https://desk.matcloud.info", QuickDeskName.MasterUrl);
        Assert.Equal("desk.matcloud.info", QuickDeskInfo.AddressOf(new Uri(QuickDeskName.MasterUrl)));

        // the own name stays "none" (the self test prints that): the master is the window's fallback, not a name of the file
        Assert.False(QuickDeskName.TryParse("QuickDesk", out _));
        Assert.Null(Program.ReadTarget([]));

        // a code or --server still wins
        Assert.Equal("https://support.firma.de/", Program.ReadTarget(["--server", "https://support.firma.de"])!.Server.ToString());

        // step 13: a file whose code names the former master keeps working - it connects there (the server keeps that address)
        Assert.Equal(["https://desk.thixapps.de"], QuickDeskName.FormerMasterUrls);
        var code = Convert.ToBase64String("{\"v\":1,\"u\":\"https://desk.thixapps.de\",\"i\":\"K7Q2\"}"u8.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.True(QuickDeskName.TryParse($"QuickDesk_{code}.exe", out var former));
        Assert.Equal(("desk.thixapps.de", "K7Q2"), (QuickDeskInfo.AddressOf(former!.Server), former.Invite));
    }

    [AvaloniaFact]
    public void WithoutAServerInTheNameTheWindowConnectsToTheMasterAtOnce()
    {
        var made = new List<(QuickDeskName Target, FakeHost Host)>();
        var window = new QuickDeskWindow(null, (target, _) =>
        {
            var host = new FakeHost { State = new QuickDeskState(QuickDeskPhase.Connecting, "", QuickDeskInfo.AddressOf(target.Server), null, "", null, null, target.Invite is not null) };
            made.Add((target, host));
            return host;
        }, (_, _) => Task.FromResult<Mat.Remote.Contracts.Desk.DeskInfo?>(new Mat.Remote.Contracts.Desk.DeskInfo(1, "matgate", "Support", "0.1.0", true, Mat.Remote.Contracts.Desk.DeskApi.Features)), master: StandIn);
        window.Show();
        QuickDeskWindowTests.Settle();

        // at once, without an invitation and without a name of a support - nothing to type
        var (target, master) = Assert.Single(made);
        Assert.Equal("https://desk.example.net/", target.Server.ToString());
        Assert.Null(target.Invite);
        Assert.Null(target.Name);
        Assert.Equal(1, master.Starts);
        Assert.False(window.IsAddressPanelVisible);
        Assert.Equal(QuickDeskPhase.Connecting, window.Phase);
        Assert.Equal("desk.example.net", window.ServerHostText);
        Assert.True(window.OtherAddressButton.IsVisible);
        // the master is nobody's support
        Assert.Equal("Verbinde mit dem Server …", window.StatusText);

        // online at the master: another address can still be chosen
        window.Render(master.State = master.State with { Phase = QuickDeskPhase.Online, ServerName = "MatDesk", DeskId = "482915307", Password = "x7k2pq" });
        Assert.Equal(("desk.example.net", "nennt sich „MatDesk“"), (window.ServerHostText, window.ServerClaimText));
        Assert.True(window.OtherAddressButton.IsVisible);

        // but not while somebody is asked or watches
        window.Render(master.State with { Phase = QuickDeskPhase.Watching, Viewer = "Max", ViewerMode = "view" });
        Assert.False(window.OtherAddressButton.IsVisible);
        window.Render(master.State);

        // "Andere Adresse": the master's host stops, the address is asked, a typed one connects
        window.OtherAddressButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.Equal(1, master.Stops);
        Assert.True(window.IsAddressPanelVisible);
        Assert.False(window.OtherAddressButton.IsVisible);

        window.AddressBox.Text = "support.firma.de";
        window.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.Equal(2, made.Count);
        Assert.Equal("https://support.firma.de/", made[1].Target.Server.ToString());
        Assert.False(window.IsAddressPanelVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void ACodeInTheFileNameWinsOverTheMaster()
    {
        QuickDeskName? madeFor = null;
        var window = new QuickDeskWindow(QuickDeskWindowTests.Target, (target, _) =>
        {
            madeFor = target;
            return new FakeHost();
        }, master: StandIn);
        window.Show();
        QuickDeskWindowTests.Settle();

        Assert.Equal("https://desk.rltx.de/", madeFor!.Server.ToString());
        Assert.Equal("K7Q2", madeFor.Invite);
        Assert.False(window.OtherAddressButton.IsVisible);
        window.Close();
    }

    [Fact]
    public async Task AnInviteOnlyServerRefusesAHostWithoutInvitationInWordsAndOnlyOnce()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.InviteOnly = true;
        var host = new QuickDeskHost(QuickDeskName.Create(server.Address, null, null), _ => Task.FromResult(false), "ANNA-PC", "1", TimeSpan.FromMilliseconds(20), () => "Abc234");

        host.Start();
        // no UI here: wait without pumping the dispatcher (only the UI thread may)
        for (var until = DateTime.UtcNow.AddSeconds(15); host.State.Phase != QuickDeskPhase.Failed && DateTime.UtcNow < until;)
        {
            await Task.Delay(20);
        }

        Assert.Equal(QuickDeskPhase.Failed, host.State.Phase);

        Assert.Equal(QuickDeskInfo.InviteRequiredText, host.State.Problem);
        Assert.Null(host.State.DeskId);

        // refused for good: not tried again (a retry every 20 ms would have made many by now)
        await Task.Delay(400);
        Assert.Single(server.Registrations);
        host.Stop();
    }

    [AvaloniaFact]
    public async Task TheInviteOnlyRefusalOfTheMasterIsShownInWordsWithAnotherAddress()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.InviteOnly = true;
        var window = new QuickDeskWindow(null, (target, asks) => new QuickDeskHost(target, asks.Access, "ANNA-PC", "1", TimeSpan.FromMilliseconds(20), () => "Abc234"), master: server.Address);
        window.Show();

        await WaitFor(() => window.Phase == QuickDeskPhase.Failed);

        // refused: the head does not say "verbunden"
        Assert.Equal(("Nicht verbunden mit", "Der Server nimmt dieses Programm nicht an."), (window.ServerLabelText, window.StatusText));
        Assert.Equal("Dieser Server lässt QuickDesk nur mit Einladung zu. Bitten Sie Ihren Support um einen Einladungslink oder geben Sie eine andere Adresse ein.", window.ProblemText);
        Assert.True(window.OtherAddressButton.IsVisible);
        Assert.Single(server.Registrations);
        Assert.Null(server.Registrations[0].Invite);
        window.Close();
    }

    [AvaloniaFact]
    public void PicturesOfTheMaster()
    {
        // what the person sees with a plain QuickDesk: desk.matcloud.info large, then its refusal in words (the host is a stand-in: nothing goes to the real server)
        var window = new QuickDeskWindow(null, (target, _) => new FakeHost { State = new QuickDeskState(QuickDeskPhase.Connecting, "", QuickDeskInfo.AddressOf(target.Server), null, "", null, null, false) },
            master: new Uri(QuickDeskName.MasterUrl));
        window.Show();
        QuickDeskWindowTests.Settle();
        Assert.Equal("desk.matcloud.info", window.ServerHostText);
        QuickDeskWindowTests.Save(window, "master-connecting");

        window.Render(new QuickDeskState(QuickDeskPhase.Failed, "MatDesk", "desk.matcloud.info", null, "", null, QuickDeskInfo.ProblemText(QuickDeskInfo.InviteRequired, QuickDeskPhase.Failed), false));
        Assert.Equal(QuickDeskInfo.InviteRequiredText, window.ProblemText);
        Assert.True(window.OtherAddressButton.IsVisible);
        QuickDeskWindowTests.Save(window, "master-invite-only");
        window.Close();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < until)
        {
            QuickDeskWindowTests.Settle();
            await Task.Delay(20);
        }

        Assert.True(condition(), "the condition was not met in time");
    }
}
