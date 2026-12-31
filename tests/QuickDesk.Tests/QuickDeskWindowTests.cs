using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Matgate.Agent.Desk;
using QuickDesk.Business;
using QuickDesk.Windows;
using MatDesk.Core.Business;

[assembly: AvaloniaTestApplication(typeof(QuickDesk.Tests.QuickDeskTestApp))]

namespace QuickDesk.Tests;

/// <summary>
/// The real app (theme, windows) rendered headless with Skia. Avalonia.Headless makes one per test and takes it down after it: the fonts first, then what still
/// waits on the dispatcher. An error of that late work ended the take-down halfway, and every UI test after it got the disposed fonts ("fonts:SystemFonts") or
/// waited forever for a dispatcher that runs nothing any more. So such an error ends there; while the test runs it comes out and fails it, as ever.
/// </summary>
public static class QuickDeskTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null)) // never the one of a test before
            .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += (_, args) => args.Handled |= !args.Dispatcher.SupportsRunLoops); // taken down: it has no loop any more
}

internal sealed class FakeHost : IQuickDeskHost
{
    public QuickDeskState State { get; set; } = new(QuickDeskPhase.Connecting, "Support Schmoldt IT", "desk.rltx.de", null, "", null, null, true);

    public event Action? Changed;

    public int Starts { get; private set; }

    public int Stops { get; private set; }

    public int NewPasswords { get; private set; }

    public void Start() => Starts++;

    public void Stop() => Stops++;

    public void NewPassword() => NewPasswords++;

    public int Revokes { get; private set; }

    public Task<bool> RevokeControlAsync()
    {
        Revokes++;
        return Task.FromResult(true);
    }

    public QuickDeskShare Share { get; private set; } = QuickDeskShare.All;

    public List<(bool? Clipboard, bool? Files, bool? Audio)> ShareCalls { get; } = [];

    public event Action<Matgate.Agent.Desk.DeskNotice>? Notice;

    public List<bool?> UsbCalls { get; } = [];

    public List<string> Detached { get; } = [];

    public void SetShare(bool? clipboard = null, bool? files = null, bool? audio = null, bool? usb = null)
    {
        ShareCalls.Add((clipboard, files, audio));
        UsbCalls.Add(usb);
        Share = new QuickDeskShare(clipboard ?? Share.Clipboard, files ?? Share.Files, audio ?? Share.Audio, usb ?? Share.Usb);
    }

    public Task<bool> DetachUsbAsync(string id)
    {
        Detached.Add(id);
        return Task.FromResult(true);
    }

    public void RaiseNotice(Matgate.Agent.Desk.DeskNotice notice) => Notice?.Invoke(notice);

    public void Raise() => Changed?.Invoke();
}

/// <summary>
/// The windows of QuickDesk: the address that is asked for when the file's name has none, the ID and the password, the question before an access (it can be answered, and it
/// closes by itself), the red bar while somebody watches ("Beenden" closes the program), and that nothing stays when the window goes.
/// </summary>
public sealed class QuickDeskWindowTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("MATDESK_SCREENSHOTS");

    internal static readonly QuickDeskName Target = QuickDeskName.Create(new Uri("https://desk.rltx.de"), "K7Q2", null);

    internal static void Settle() => Dispatcher.UIThread.RunJobs();

    internal static void Save(Window window, string name)
    {
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        for (var round = 0; round < 4; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        window.CaptureRenderedFrame()?.Save(Path.Combine(ShotFolder, $"quickdesk-{name.ToLowerInvariant()}.png"));
    }

    internal static (QuickDeskWindow Window, FakeHost Host) Open(QuickDeskName? target = null)
    {
        var host = new FakeHost();
        var window = new QuickDeskWindow(target, (_, _) => host);
        window.Show();
        Settle();
        return (window, host);
    }

    // A watcher only looks (the mode "view") unless a test says it steers.
    internal static QuickDeskState Online(FakeHost host, QuickDeskPhase phase = QuickDeskPhase.Online, string? viewer = null, string mode = "view") =>
        host.State = host.State with { Phase = phase, DeskId = "482915307", Password = "x7k2pq", Viewer = viewer, ViewerMode = phase == QuickDeskPhase.Watching ? mode : null };

    [AvaloniaFact]
    public void TheWindowShowsTheServersAddressLargeTheIdAndThePasswordInLightAndDark()
    {
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var (window, host) = Open(Target);

            Assert.Equal(1, host.Starts);
            Assert.Equal(QuickDeskPhase.Connecting, window.Phase);
            Assert.Equal("Verbinde mit Ihrem Support …", window.StatusText);
            Assert.Equal("––– ––– –––", window.IdText);
            Save(window, $"connecting-{theme}");

            window.Render(Online(host));
            Assert.Equal(("desk.rltx.de", "nennt sich „Support Schmoldt IT“", "482 915 307", "x7k2pq"), (window.ServerHostText, window.ServerClaimText, window.IdText, window.PasswordText));
            Assert.StartsWith("Bereit.", window.StatusText);
            Assert.False(window.Overlay.IsShown);
            Save(window, $"online-{theme}");

            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public void TheAddressIsTheLargeLineAndAFalseNameOnlyAClaimUnderIt()
    {
        var (window, host) = Open(Target);
        host.State = host.State with { ServerName = "Ihre Bank", ServerAddress = "boese.example" };

        window.Render(Online(host));

        // what nobody can choose freely is big; what the server (or the file) calls itself is small and says so
        Assert.Equal(("boese.example", "nennt sich „Ihre Bank“"), (window.ServerHostText, window.ServerClaimText));
        var large = Descendants(window).OfType<TextBlock>().First(block => block.Text == "boese.example");
        var claim = Descendants(window).OfType<TextBlock>().First(block => block.Text == "nennt sich „Ihre Bank“");
        Assert.True(large.FontSize > claim.FontSize * 1.8);

        // a long claim cannot push the address out of the window: it is held to two lines
        host.State = host.State with { ServerName = string.Concat(Enumerable.Repeat("Microsoft Support ", 3)).Trim() };
        window.Render(Online(host));
        Settle();
        Assert.Equal(2, Descendants(window).OfType<TextBlock>().First(block => block.Text!.StartsWith("nennt sich")).MaxLines);
        Assert.Equal("boese.example", window.ServerHostText);

        // no name, or the address as the name: no claim line at all
        host.State = host.State with { ServerName = "" };
        window.Render(Online(host));
        Assert.Equal("", window.ServerClaimText);
        host.State = host.State with { ServerName = "boese.example" };
        window.Render(Online(host));
        Assert.Equal("", window.ServerClaimText);
        window.Close();
    }

    [Fact]
    public void TheAddressIsShownAsItIsReachedWithoutAPathAndInPunycodeForOtherScripts()
    {
        Assert.Equal("desk.rltx.de", QuickDeskInfo.AddressOf(new Uri("https://desk.rltx.de")));
        Assert.Equal("localhost:18300", QuickDeskInfo.AddressOf(new Uri("http://localhost:18300")));
        // a path after the host is no part of the host: it is not shown where it could be taken for one
        Assert.Equal("evil.xyz", QuickDeskInfo.AddressOf(new Uri("https://evil.xyz/support.microsoft.com")));
        // a Cyrillic "o" looks like the Latin one - the way it is reached does not
        var homograph = QuickDeskInfo.AddressOf(new Uri("https://micrоsoft.com"));
        Assert.StartsWith("xn--", homograph);
        Assert.NotEqual("microsoft.com", homograph);
    }

    [AvaloniaFact]
    public void WithoutAServerInTheNameTheWindowAsksForTheAddressAndRemembersNothing()
    {
        FakeHost? made = null;
        QuickDeskName? madeFor = null;
        var window = new QuickDeskWindow(null, (target, _) =>
        {
            madeFor = target;
            return made = new FakeHost();
        }, KnownServer);
        window.Show();
        Settle();

        Assert.True(window.IsAddressPanelVisible);
        Assert.Null(made);
        Save(window, "address");

        // Not an address, http to a foreign server: the error stands at the field, nothing connects.
        foreach (var wrong in new[] { "", "kein Server", "http://desk.example.com", "ftp://x.y" })
        {
            window.AddressBox.Text = wrong;
            window.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.Contains("keine gültige Adresse", window.AddressError.Text);
            Assert.Null(made);
        }

        window.AddressBox.Text = " support.firma.de ";
        window.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();

        Assert.Equal("https://support.firma.de/", madeFor!.Server.ToString());
        Assert.Null(madeFor.Invite);
        Assert.Equal(1, made!.Starts);
        Assert.False(window.IsAddressPanelVisible);
        window.Close();
    }

    private static Task<Mat.Remote.Contracts.Desk.DeskInfo?> KnownServer(Uri server, CancellationToken cancellation) =>
        Task.FromResult<Mat.Remote.Contracts.Desk.DeskInfo?>(new Mat.Remote.Contracts.Desk.DeskInfo(1, Mat.Remote.Contracts.Desk.DeskApi.KindMatgate, "Support", "0.1.0", true, Mat.Remote.Contracts.Desk.DeskApi.Features));

    [AvaloniaFact]
    public async Task ATypedAddressWhereNoQuickDeskServerAnswersGoesBackToTheAddressAndAnOtherOneCanBeChosenLater()
    {
        var known = false;
        FakeHost? made = null;
        var window = new QuickDeskWindow(null, (_, _) => made = new FakeHost(), (server, cancellation) => known ? KnownServer(server, cancellation) : Task.FromResult<Mat.Remote.Contracts.Desk.DeskInfo?>(null));
        window.Show();
        Settle();

        // a typing error / a parked page: not a QuickDesk server - the person is told and can type again, nothing waits for ever
        window.AddressBox.Text = "support.firma.dee";
        window.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => window.AddressError.Text!.Contains("kein QuickDesk-Server"));
        Assert.Null(made);
        Assert.True(window.IsAddressPanelVisible);
        Assert.True(window.ConnectButton.IsEnabled);

        // the right address connects; while it is not online yet (or never will be) "Andere Adresse" goes back
        known = true;
        window.AddressBox.Text = "support.firma.de";
        window.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => made is not null);
        Assert.False(window.IsAddressPanelVisible);
        Assert.True(window.OtherAddressButton.IsVisible);

        window.OtherAddressButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.Equal(1, made!.Stops);
        Assert.True(window.IsAddressPanelVisible);
        Assert.False(window.OtherAddressButton.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void ForAnAddressFromTheFileNameThereIsNoOtherAddress()
    {
        var (window, host) = Open(Target);
        Assert.False(window.OtherAddressButton.IsVisible);
        window.Render(host.State with { Phase = QuickDeskPhase.Failed, Problem = "Der Server nimmt kein QuickDesk an." });
        Assert.False(window.OtherAddressButton.IsVisible);

        // an invite-only server without an invitation (a hand-made code, --server): the words name no other address, because there is no way to type one
        window.Render(host.State with { Phase = QuickDeskPhase.Failed, Problem = QuickDeskInfo.ProblemText(QuickDeskInfo.InviteRequired, QuickDeskPhase.Failed) });
        Assert.False(window.OtherAddressButton.IsVisible);
        Assert.Equal("Dieser Server lässt QuickDesk nur mit Einladung zu. Bitten Sie Ihren Support um einen Einladungslink.", window.ProblemText);
        Assert.Equal("Nicht verbunden mit", window.ServerLabelText);
        window.Close();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < until)
        {
            Settle();
            await Task.Delay(20);
        }

        Assert.True(condition(), "the condition was not met in time");
    }

    [Fact]
    public void TheAddressThatIsTypedIsReadLikeThatOfAFileName()
    {
        Assert.Equal("https://desk.example.com/", QuickDeskInfo.FromTypedAddress("desk.example.com")!.Server.ToString());
        Assert.Equal("https://desk.example.com/", QuickDeskInfo.FromTypedAddress("https://desk.example.com/")!.Server.ToString());
        Assert.Equal("https://desk.example.com:8443/x", QuickDeskInfo.FromTypedAddress("desk.example.com:8443/x")!.Server.ToString());
        Assert.Equal("http://localhost:18300/", QuickDeskInfo.FromTypedAddress("localhost:18300")!.Server.ToString());
        Assert.Equal("http://127.0.0.1:18300/", QuickDeskInfo.FromTypedAddress("127.0.0.1:18300")!.Server.ToString());
        Assert.Null(QuickDeskInfo.FromTypedAddress("http://desk.example.com"));
        Assert.Null(QuickDeskInfo.FromTypedAddress("http://192.168.0.5"));
        Assert.Null(QuickDeskInfo.FromTypedAddress("two words"));
        Assert.Null(QuickDeskInfo.FromTypedAddress(""));
        Assert.Null(QuickDeskInfo.FromTypedAddress(null));
    }

    [AvaloniaFact]
    public async Task TheQuestionIsAskedAtTheScreenAndAnsweredWithYes()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host));
        using var cancel = new CancellationTokenSource();

        var answer = window.AskAsync(new DeskRequest("Max Mustermann", "Support Schmoldt IT", true, cancel.Token));
        Settle();

        var dialog = window.Dialog!;
        Assert.NotNull(dialog);
        Assert.True(dialog.Topmost);
        Assert.False(answer.IsCompleted);
        // The question names who asks and which server - and the address of the server, which a name cannot fake.
        Assert.Contains("Max Mustermann", FindText(dialog));
        Assert.Contains("über desk.rltx.de (nennt sich „Support Schmoldt IT“)", FindText(dialog));
        Save(dialog, "question");

        dialog.AllowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();

        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(window.Dialog);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DeclineClosingTheQuestionAndTheSupporterLeavingAreAllNo()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host));
        using var cancel = new CancellationTokenSource();

        var declined = window.AskAsync(new DeskRequest("Max", "Support", false, cancel.Token));
        Settle();
        window.Dialog!.DeclineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.False(await declined.WaitAsync(TimeSpan.FromSeconds(5)));

        var closed = window.AskAsync(new DeskRequest("Max", "Support", false, cancel.Token));
        Settle();
        window.Dialog!.Close();
        Settle();
        Assert.False(await closed.WaitAsync(TimeSpan.FromSeconds(5)));

        // The supporter left while the question stood: it closes by itself, the answer is no.
        using var left = new CancellationTokenSource();
        var withdrawn = window.AskAsync(new DeskRequest("Max", "Support", false, left.Token));
        Settle();
        Assert.NotNull(window.Dialog);
        left.Cancel();
        Settle();
        Assert.False(await withdrawn.WaitAsync(TimeSpan.FromSeconds(5)));
        window.Close();
    }

    [AvaloniaFact]
    public void WhileSomebodyWatchesTheScreenHasARedBarAndItGoesWithTheSession()
    {
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var (window, host) = Open(Target);
            window.Render(Online(host, QuickDeskPhase.Asking, "Max Mustermann"));
            Assert.False(window.Overlay.IsShown);

            window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
            Settle();
            // the bar alone, no frame (one screen in the headless platform)
            Assert.Same(window.Overlay.Bar, Assert.Single(window.Overlay.Windows));
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", window.Overlay.BarText);
            Assert.All(window.Overlay.Windows, overlay => Assert.True(overlay.Topmost && !overlay.ShowInTaskbar));
            Assert.Contains("Max Mustermann sieht gerade Ihren Bildschirm", window.StatusText);
            Save(window, $"watching-{theme}");

            window.Render(Online(host, QuickDeskPhase.Online));
            Settle();
            Assert.False(window.Overlay.IsShown);
            Assert.Empty(window.Overlay.Windows);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public void TheBarCannotBeClosedByWhoWatchesAndIsBuiltAgainWhenOneIsMissing()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
        Settle();
        var count = window.Overlay.Windows.Count;

        // Alt+F4 / the task bar: the window refuses
        foreach (var overlay in window.Overlay.Windows.ToList())
        {
            overlay.Close();
        }

        Settle();
        Assert.True(window.Overlay.IsComplete);
        Assert.Equal(count, window.Overlay.Windows.Count);
        Assert.All(window.Overlay.Windows, overlay => Assert.True(overlay.IsVisible));

        // if one is gone nevertheless, the next state puts everything up again
        window.Overlay.Windows[0].Hide();
        Assert.False(window.Overlay.IsComplete);
        window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
        Settle();
        Assert.True(window.Overlay.IsComplete);
        Assert.Equal(count, window.Overlay.Windows.Count);

        // and the end of the session takes them down, as before
        window.Render(Online(host, QuickDeskPhase.Online));
        Settle();
        Assert.Empty(window.Overlay.Windows);
        window.Close();
    }

    [AvaloniaFact]
    public void BeendenInTheBarClosesQuickDeskAndNothingStaysBehind()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
        Settle();
        var bar = window.Overlay.Windows.Last();
        var closed = false;
        window.Closed += (_, _) => closed = true;

        FindButton(bar, "Beenden").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();

        Assert.True(closed);
        Assert.False(window.Overlay.IsShown);
        Assert.Equal(1, host.Stops);
    }

    [AvaloniaFact]
    public void ClosingTheWindowStopsTheHostAndTakesTheFrameDown()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host, QuickDeskPhase.Watching, "Max"));
        Settle();
        Assert.True(window.Overlay.IsShown);

        window.Close();
        Settle();

        Assert.False(window.Overlay.IsShown);
        Assert.Equal(1, host.Stops);
    }

    [AvaloniaFact]
    public void ANewPasswordIsAskedOfTheHostAndTheStateChangesAreTakenFromItsThread()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host));

        window.NewPasswordButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, host.NewPasswords);

        // The host reports from its own thread; the window shows the new state on the UI thread.
        Online(host);
        host.State = host.State with { Password = "Zz9876" };
        Task.Run(host.Raise).GetAwaiter().GetResult();
        Settle();
        Assert.Equal("Zz9876", window.PasswordText);
        window.Close();
    }

    [AvaloniaFact]
    public void AProblemOfTheServerIsShownWhereTheIdWouldBe()
    {
        var (window, host) = Open(Target);

        window.Render(host.State with { Phase = QuickDeskPhase.Failed, Problem = QuickDeskInfo.ProblemText("invite_unknown", QuickDeskPhase.Failed) });

        Assert.Equal("Der Server nimmt dieses Programm nicht an.", window.StatusText);
        Assert.Contains("unbekannt oder abgelaufen", window.ProblemText);
        Assert.Equal("––– ––– –––", window.IdText);
        Save(window, "failed");
        window.Close();
    }

    [AvaloniaFact]
    public void NoWindowOfQuickDeskWritesAColourOfItsOwn()
    {
        var sources = Directory.GetFiles(FindSourceFolder(), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("Color.Parse", text);
            Assert.DoesNotContain("Colors.", text);
            Assert.DoesNotContain("Color.FromRgb", text);
            Assert.DoesNotContain("Color.FromArgb", text);
            Assert.DoesNotContain("Brushes.", text);
        }
    }

    // ---- clipboard, sound and files (docs/matdesk-plan.md, step 9.2 and 9.5)

    [AvaloniaFact]
    public void TheWindowSaysWhatTheSupportMayDoBesidesLookingAndSwitchesItAtTheHost()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host));

        // All allowed to begin with - and said in words, with the Downloads folder named as the one place for files.
        Assert.Equal((true, true, true), (window.ShareSwitches.Clipboard.IsChecked == true, window.ShareSwitches.Files.IsChecked == true, window.ShareSwitches.Audio.IsChecked == true));
        Assert.Contains("Ordner Downloads", FindText(window));
        Save(window, "share");

        window.ShareSwitches.Files.IsChecked = false;
        Assert.Equal((true, false, true), (host.ShareCalls[^1].Clipboard, host.ShareCalls[^1].Files, host.ShareCalls[^1].Audio));

        // The host changes by itself (the bar): the window follows, and does not send it back.
        var calls = host.ShareCalls.Count;
        host.State = host.State with { Share = new QuickDeskShare(false, false, true) };
        window.Render(host.State);
        Assert.Equal((false, false, true), (window.ShareSwitches.Clipboard.IsChecked == true, window.ShareSwitches.Files.IsChecked == true, window.ShareSwitches.Audio.IsChecked == true));
        Assert.Equal(calls, host.ShareCalls.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void TheBarShowsTheSwitchesAndEveryUseOfTheClipboardTheSoundAndFilesAndTheSwitchesWorkThere()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
        Settle();
        var overlay = window.Overlay;
        Assert.Equal("Max Mustermann sieht Ihren Bildschirm", overlay.BarText);
        Assert.True(overlay.Switches.Clipboard.IsVisible);

        // Every use is a line: in the bar over the screen and in the list of the window.
        host.RaiseNotice(new Matgate.Agent.Desk.DeskNotice(Matgate.Agent.Desk.DeskNoticeKind.ClipboardFromViewer, "text"));
        host.RaiseNotice(new Matgate.Agent.Desk.DeskNotice(Matgate.Agent.Desk.DeskNoticeKind.FileIncoming, "Treiber.zip", 5_242_880, 1));
        Settle();
        Assert.Equal("Max Mustermann sendet die Datei „Treiber.zip“ (5 MB) in Ihren Ordner Downloads.", overlay.NoticeText);
        host.RaiseNotice(new Matgate.Agent.Desk.DeskNotice(Matgate.Agent.Desk.DeskNoticeKind.FileReceived, "Treiber.zip", 5_242_880, Path: @"C:\Users\Anna\Downloads\Treiber.zip"));
        Settle();
        Assert.Equal("Datei gespeichert: „Treiber.zip“ im Ordner Downloads.", overlay.NoticeText);
        Assert.Equal(3, window.NoticeLines.Count);
        Assert.Contains("Max Mustermann hat Text in Ihre Zwischenablage gelegt.", window.NoticeLines[0]);
        Assert.Contains("Datei gespeichert", FindText(window));
        Save(window, "notices");

        // The switches of the bar switch the host.
        overlay.Switches.Files.IsChecked = false;
        Assert.Equal((true, false, true), (host.ShareCalls[^1].Clipboard, host.ShareCalls[^1].Files, host.ShareCalls[^1].Audio));
        overlay.Switches.Audio.IsChecked = false;
        Assert.Equal((true, false, false), (host.ShareCalls[^1].Clipboard, host.ShareCalls[^1].Files, host.ShareCalls[^1].Audio));

        // The session ends: the line is gone with the bar.
        window.Render(Online(host));
        Settle();
        window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
        Settle();
        Assert.True(string.IsNullOrEmpty(window.Overlay.NoticeText));
        window.Close();
    }

    [Theory]
    [InlineData(Matgate.Agent.Desk.DeskNoticeKind.ClipboardToViewer, "image", "Ein Bild aus Ihrer Zwischenablage ging an Ihr Support.", 1)]
    [InlineData(Matgate.Agent.Desk.DeskNoticeKind.FileIncoming, "a.txt", "Ihr Support sendet 3 Dateien (1 KB) in Ihren Ordner Downloads.", 3)]
    [InlineData(Matgate.Agent.Desk.DeskNoticeKind.SoundStarted, null, "Ihr Support hört den Ton Ihres Computers mit.", 1)]
    [InlineData(Matgate.Agent.Desk.DeskNoticeKind.SoundStopped, null, "Ihr Support hört den Ton nicht mehr mit.", 1)]
    [InlineData(Matgate.Agent.Desk.DeskNoticeKind.FileRefused, "off", "Eine Datei von Ihrem Support wurde abgewiesen – Sie haben Dateien ausgeschaltet.", 1)]
    [InlineData(Matgate.Agent.Desk.DeskNoticeKind.FileRefused, "failed", "Eine Datei konnte nicht gespeichert werden – nichts wurde behalten.", 1)]
    public void EveryNoticeIsToldInWords(Matgate.Agent.Desk.DeskNoticeKind kind, string? detail, string expected, int count)
    {
        Assert.Equal(expected, QuickDeskNotices.Describe(new Matgate.Agent.Desk.DeskNotice(kind, detail, 1024, count)));
    }

    private static string FindSourceFolder()
    {
        var folder = AppContext.BaseDirectory;
        while (folder is not null && !Directory.Exists(Path.Combine(folder, "src", "QuickDesk")))
        {
            folder = Path.GetDirectoryName(folder);
        }

        return Path.Combine(folder ?? throw new DirectoryNotFoundException("src/QuickDesk"), "src", "QuickDesk");
    }

    internal static string FindText(Control root) =>
        string.Join("\n", Descendants(root).OfType<TextBlock>().Select(block => block.Text));

    internal static Button FindButton(Control root, string text) =>
        Descendants(root).OfType<Button>().First(button => Descendants(button).OfType<TextBlock>().Any(block => block.Text == text));

    internal static IEnumerable<Control> Descendants(Control root)
    {
        yield return root;
        foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<Control>())
        {
            yield return child;
        }
    }
}
