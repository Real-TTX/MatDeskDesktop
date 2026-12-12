using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using Matgate.Agent.Overlay;
using MatDesk.Core.Business;
using MatDesk.Share;
using QuickDesk.Business;
using static QuickDesk.Tests.QuickDeskWindowTests;

namespace QuickDesk.Tests;

/// <summary>
/// Step 13 at the PC (docs/thixdesk-plan.md, "Anonym verbinden"; the owner: "es wird ANONYME VERBINDUNG bzw in Englisch eingeblendet beim Empfänger"): QuickDesk takes anonymous viewers and
/// says so - the question has the banner on top, names the viewer "Anonym" whatever the server passed on and says that the connection ends after at most 15 minutes; the red bar starts with
/// "ANONYME VERBINDUNG · noch 12:41" and counts down without a new layout; the window names him and the time; the banner, the name, the time and the note follow the system's language
/// (German for "de", else English), the rest stays German. The host ends the session itself after its limit.
/// </summary>
public sealed class QuickDeskAnonymousTests
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    // The words follow CultureInfo.CurrentUICulture of the thread that makes them: set for the test, given back afterwards.
    private static void InCulture(CultureInfo culture, Action action)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    // The countdown runs on a clock the test sets (the host's SessionUntil is a moment of this computer's clock).
    private static void AtClock(DateTimeOffset now, Action action)
    {
        var before = AnonymousWords.Clock;
        AnonymousWords.Clock = () => now;
        try
        {
            action();
        }
        finally
        {
            AnonymousWords.Clock = before;
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);

    private static DeskRequest AnonymousRequest(CancellationToken token, string mode = DeskModes.Control) =>
        new("Microsoft Support", "Support Schmoldt IT", false, token) { Mode = mode, Anonymous = true, Limit = DeskApi.AnonymousLimit };

    [Fact]
    public void TheWordsFollowTheLanguageOfTheSystem()
    {
        InCulture(German, () => AtClock(Now, () =>
        {
            Assert.Equal(("ANONYME VERBINDUNG", "Anonym"), (AnonymousWords.Banner, AnonymousWords.Name));
            Assert.Equal("noch 12:41", AnonymousWords.Left(Now.AddMinutes(12).AddSeconds(41)));
            Assert.Equal("noch 12:41", AnonymousWords.Left(Now.AddMinutes(12).AddSeconds(40.2)));
            Assert.Equal("noch 0:00", AnonymousWords.Left(Now.AddSeconds(-5)));
            Assert.Equal("ANONYME VERBINDUNG · noch 15:00", AnonymousWords.Headline(Now.AddMinutes(15)));
            Assert.Equal("ANONYME VERBINDUNG", AnonymousWords.Headline(null));
            Assert.Contains("15 Minuten", AnonymousWords.LimitNote, StringComparison.Ordinal);
            Assert.Equal("Anonym", AnonymousWords.Who("Microsoft Support", anonymous: true));
            Assert.Equal("Max", AnonymousWords.Who("Max", anonymous: false));
            Assert.Equal("Jemand", AnonymousWords.Who(null, anonymous: false));
            Assert.Equal("Anonym (noch 1:00)", AnonymousWords.WhoWithTime("Microsoft Support", true, Now.AddMinutes(1)));
        }));
        InCulture(English, () => AtClock(Now, () =>
        {
            Assert.Equal(("ANONYMOUS CONNECTION", "Anonymous"), (AnonymousWords.Banner, AnonymousWords.Name));
            Assert.Equal("12:41 left", AnonymousWords.Left(Now.AddMinutes(12).AddSeconds(41)));
            Assert.Equal("ANONYMOUS CONNECTION · 15:00 left", AnonymousWords.Headline(Now.AddMinutes(15)));
            Assert.Contains("15 minutes", AnonymousWords.LimitNote, StringComparison.Ordinal);
        }));
    }

    [AvaloniaFact]
    public void TheQuestionOfAnAnonymousViewerHasTheBannerNamesHimAnonymAndSaysTheLimitInBothLanguages()
    {
        foreach (var (culture, banner, name, note) in new[] { (German, "ANONYME VERBINDUNG", "Anonym", "höchstens 15 Minuten"), (English, "ANONYMOUS CONNECTION", "Anonymous", "at most 15 minutes") })
        {
            InCulture(culture, () =>
            {
                foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
                {
                    Application.Current!.RequestedThemeVariant = theme;
                    using var cancel = new CancellationTokenSource();
                    var dialog = new AccessDialog(AnonymousRequest(cancel.Token), "desk.matcloud.info");
                    dialog.Show();
                    Settle();

                    Assert.Equal(banner, dialog.Banner);
                    Assert.Equal(name, dialog.Who);
                    var text = FindText(dialog);
                    Assert.Contains(banner, text);
                    Assert.DoesNotContain("Microsoft Support", text);
                    Assert.Contains(note, dialog.Body);
                    Assert.Contains("möchte Ihren PC steuern", dialog.Body);
                    Assert.True(dialog.DeclineButton.IsDefault);
                    Assert.True(dialog.DeclineButton.IsCancel);
                    if (culture == German)
                    {
                        Save(dialog, $"question-anonymous-{theme}");
                    }
                    else if (theme == Avalonia.Styling.ThemeVariant.Light)
                    {
                        Save(dialog, "question-anonymous-english-light");
                    }

                    dialog.Close();
                }
            });
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

        // an account's question has no banner
        var plain = new AccessDialog(new DeskRequest("Max Mustermann", "Support", false, CancellationToken.None), "desk.matcloud.info");
        Assert.Null(plain.Banner);
        Assert.Equal("Max Mustermann", plain.Who);
        Assert.DoesNotContain("15 Minuten", plain.Body);
    }

#pragma warning disable CS0618 // Avalonia marks the constructor of Screen as one for platforms: the tests are one.
    private static Screen ScreenOf(int width, int height, double scaling) => new(scaling, new PixelRect(0, 0, width, height), new PixelRect(0, 0, width, height), true);
#pragma warning restore CS0618

    [AvaloniaFact]
    public void TheBarStartsWithTheBannerAndTheTimeLeftAndCountsDownWithoutANewLayout()
    {
        foreach (var (culture, start, later) in new[]
        {
            (German, "ANONYME VERBINDUNG · noch 12:41 – Anonym steuert Ihren PC", "ANONYME VERBINDUNG · noch 12:40 – Anonym steuert Ihren PC"),
            (English, "ANONYMOUS CONNECTION · 12:41 left – Anonymous steuert Ihren PC", "ANONYMOUS CONNECTION · 12:40 left – Anonymous steuert Ihren PC"),
        })
        {
            InCulture(culture, () =>
            {
                var clock = Now;
                var before = AnonymousWords.Clock;
                AnonymousWords.Clock = () => clock;
                try
                {
                    var overlay = new SessionOverlay(() => [ScreenOf(1920, 1080, 1.0)], () => { });
                    overlay.Show("Microsoft Support", DeskModes.Control, anonymous: true, until: Now.AddMinutes(12).AddSeconds(41));
                    Settle();
                    Assert.Equal(start, overlay.BarText);
                    Assert.True(overlay.IsAnonymous);
                    Assert.True(overlay.IsCounting);
                    var layouts = overlay.Layouts;

                    // a second later: only the words change
                    clock = Now.AddSeconds(1);
                    overlay.Tick();
                    Assert.Equal(later, overlay.BarText);
                    Assert.Equal(layouts, overlay.Layouts);
                    if (culture == German)
                    {
                        Save(overlay.Bar!, "bar-anonymous-light");
                    }

                    // not anonymous any more (another session): the plain words, no countdown
                    overlay.Show("Max Mustermann", DeskModes.Control);
                    Assert.Equal("Max Mustermann steuert Ihren PC", overlay.BarText);
                    Assert.False(overlay.IsCounting);
                    overlay.Hide();
                }
                finally
                {
                    AnonymousWords.Clock = before;
                }
            });
        }
    }

    [AvaloniaFact]
    public void ACompactBarStillShowsTheBannerFirstAndTheHintsSayTheSame()
    {
        InCulture(German, () => AtClock(Now, () =>
        {
            // 1366 x 768 at 100 %: the bar is narrower than CompactBelow - the text may end in "…", but it starts with the banner; a second monitor gets the same words
#pragma warning disable CS0618
            var screens = new List<Screen> { new(1.0, new PixelRect(0, 0, 1366, 768), new PixelRect(0, 0, 1366, 768), true), new(1.0, new PixelRect(1366, 0, 1920, 1080), new PixelRect(1366, 0, 1920, 1080), false) };
#pragma warning restore CS0618
            var overlay = new SessionOverlay(() => screens, () => { });
            overlay.Show("Microsoft Support", DeskModes.View, captured: new OverlayRect(0, 0, 1366, 768), anonymous: true, until: Now.AddMinutes(15));
            Settle();
            Assert.True(overlay.IsCompact);
            Assert.StartsWith("ANONYME VERBINDUNG · noch 15:00", overlay.BarText);
            Assert.Equal(overlay.BarText, Assert.Single(overlay.HintTexts));
            Assert.DoesNotContain("Microsoft Support", overlay.BarText);
            overlay.Hide();
            Assert.False(overlay.IsCounting);
        }));
    }

    [AvaloniaFact]
    public void TheHeadlineOfACompactBarIsNeverCutInEitherModeOrLanguage()
    {
        // the bars of common monitors (40 % of the width, at most 8 % of the height): 512 DIP (1920x1080 at 150 %, 1280x1024), 437 x 49 (1366x768 at 125 %), 409 (1024x768, a VM's console),
        // 546 (1366x768), 320 (800x600) - with the revoke button (steering) and without (watching), German and English
        var monitors = new[] { (1920, 1080, 1.5), (1280, 1024, 1.0), (1366, 768, 1.25), (1024, 768, 1.0), (1366, 768, 1.0), (800, 600, 1.0) };
        foreach (var (culture, banner) in new[] { (German, "ANONYME VERBINDUNG"), (English, "ANONYMOUS CONNECTION") })
        {
            InCulture(culture, () => AtClock(Now, () =>
            {
                foreach (var (width, height, scaling) in monitors)
                {
                    foreach (var mode in new[] { DeskModes.Control, DeskModes.View })
                    {
#pragma warning disable CS0618
                        var screens = new List<Screen> { new(scaling, new PixelRect(0, 0, width, height), new PixelRect(0, 0, width, height), true) };
#pragma warning restore CS0618
                        var overlay = new SessionOverlay(() => screens, () => { }, revoke: () => { });
                        overlay.Show("Microsoft Support", mode, anonymous: true, until: Now.AddMinutes(12).AddSeconds(41));
                        overlay.ShowNotice("Datei empfangen: Rechnung.pdf");
                        Settle();
                        var at = $"{culture.Name} {width}x{height} @{scaling} {mode}";
                        Assert.True(overlay.IsCompact, at);
                        var bar = overlay.Bar!;
                        var headline = Descendants(bar).OfType<TextBlock>().Single(block => block.Text?.StartsWith(banner, StringComparison.Ordinal) == true && block.IsVisible);
                        var natural = new TextBlock { Text = headline.Text, FontSize = headline.FontSize, FontWeight = headline.FontWeight, FontFamily = headline.FontFamily };
                        natural.Measure(Size.Infinity);
                        Assert.True(headline.Bounds.Width + 0.5 >= natural.DesiredSize.Width, $"{at}: the headline got {headline.Bounds.Width:0} of {natural.DesiredSize.Width:0} DIP");
                        var box = Box(headline, bar);
                        Assert.True(box.Bottom <= bar.ClientSize.Height + 0.5 && box.Top >= -0.5, $"{at}: the headline {box} is outside the bar ({bar.ClientSize})");

                        // the buttons and the switches stay in the bar, clear of the headline
                        foreach (var control in Descendants(bar).Where(control => control is Button && control.IsEffectivelyVisible))
                        {
                            var place = Box(control, bar);
                            Assert.True(place.Bottom <= bar.ClientSize.Height + 0.5 && place.Right <= bar.ClientSize.Width + 0.5, $"{at}: {control} at {place} leaves the bar ({bar.ClientSize})");
                            Assert.False(place.Intersects(box), $"{at}: {control} at {place} covers the headline {box}");
                        }

                        // the rest of the line and the notice are under the headline and inside the bar (they may end in "…")
                        foreach (var line in Descendants(bar).OfType<TextBlock>().Where(block => block != headline && block.IsEffectivelyVisible && block.Text is { Length: > 0 } text
                            && (text.StartsWith(culture == German ? "Anonym " : "Anonymous ", StringComparison.Ordinal) || text.StartsWith("Datei", StringComparison.Ordinal))))
                        {
                            var place = Box(line, bar);
                            Assert.True(place.Top >= box.Bottom - 0.5 && place.Bottom <= bar.ClientSize.Height + 0.5, $"{at}: \"{line.Text}\" at {place} is not between the headline {box} and the bottom ({bar.ClientSize})");
                        }

                        overlay.Hide();
                    }
                }
            }));
        }
    }

    private static Rect Box(Control control, Visual root) =>
        control.TranslatePoint(default, root) is { } origin ? new Rect(origin, control.Bounds.Size) : default;

    [AvaloniaFact]
    public void TheWindowNamesTheAnonymousViewerWithTheTimeLeftAndCountsDown()
    {
        InCulture(German, () =>
        {
            var clock = DateTimeOffset.UtcNow;
            var before = AnonymousWords.Clock;
            AnonymousWords.Clock = () => clock;
            try
            {
                var (window, host) = Open(Target);

                // asked: the banner and "Anonym", never the name the server passed on
                window.Render(Online(host) with { Phase = QuickDeskPhase.Asking, Viewer = "Microsoft Support", AskedMode = DeskModes.Control, AskedKind = DeskRequestKind.Access, Anonymous = true });
                Assert.Equal("ANONYME VERBINDUNG – Anonym möchte Ihren PC steuern.", window.StatusText);

                // in: the banner, the time left, the name; ticking
                window.Render(Online(host, QuickDeskPhase.Watching, "Microsoft Support", DeskModes.Control) with { Anonymous = true, Until = clock.AddMinutes(12).AddSeconds(41) });
                Settle();
                Assert.Equal("ANONYME VERBINDUNG · noch 12:41 – Anonym steuert gerade Ihren PC.", window.StatusText);
                Assert.StartsWith("ANONYME VERBINDUNG · noch 12:41 – Anonym steuert Ihren PC", window.Overlay.BarText);
                Assert.True(window.IsCounting);
                clock = clock.AddSeconds(2);
                window.Tick();
                window.Overlay.Tick();
                Assert.Equal("ANONYME VERBINDUNG · noch 12:39 – Anonym steuert gerade Ihren PC.", window.StatusText);
                Assert.StartsWith("ANONYME VERBINDUNG · noch 12:39", window.Overlay.BarText);
                Save(window, "watching-anonymous-light");

                // what the support does is told with "Anonym"
                host.RaiseNotice(new DeskNotice(DeskNoticeKind.SoundStarted));
                Settle();
                Assert.Contains("Anonym hört den Ton Ihres Computers mit.", window.NoticeLines[^1]);

                // the session is over: no countdown
                window.Render(Online(host));
                Assert.False(window.IsCounting);
                Assert.False(window.Overlay.IsShown);
                window.Close();
            }
            finally
            {
                AnonymousWords.Clock = before;
            }
        });
    }

    [Fact]
    public async Task TheHostTakesAnAnonymousViewerAsksForThePasswordAndEndsTheSessionAfterItsLimit()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var asked = new List<DeskRequest>();
        QuickDeskState? whileAsked = null;
        QuickDeskHost? host = null;
        host = new QuickDeskHost(QuickDeskName.Create(server.Address, "K7Q2", null), request =>
        {
            asked.Add(request);
            whileAsked = host!.State;
            return Task.FromResult(true);
        }, "ANNA-PC", "1.2.3", TimeSpan.FromMilliseconds(20), () => "Abc234");
        host.Start();

        // the host says it takes anonymous viewers (deskFeatures "anonymous") - QuickDesk shows them as such
        var agentHello = await server.AgentHelloAsync();
        Assert.Contains(DeskApi.HostFeatureAnonymous, agentHello!.Data!["deskFeatures"]!.AsArray().Select(feature => feature!.GetValue<string>()));
        for (var deadline = DateTime.UtcNow.AddSeconds(15); host.State.Phase != QuickDeskPhase.Online; await Task.Delay(10))
        {
            Assert.True(DateTime.UtcNow < deadline, "online");
        }

        // an anonymous viewer: always the password - even though this QuickDesk has an invitation
        var started = DateTimeOffset.UtcNow;
        await server.AnonymousHelloAsync("a1", limit: 2, viewer: "Microsoft Support");
        var auth = await server.NextAnswerAsync();
        Assert.Equal(("desk.auth", true), (auth!.Op, auth.Bool("passwordRequired")));
        await server.PasswordAsync("a1", "Abc234");
        var accepted = await server.NextAnswerAsync();
        Assert.Equal("desk.accepted", accepted!.Op);
        Assert.NotNull(accepted.Text("until"));

        // the question knew: anonymous, "Anonym", the limit
        var request = Assert.Single(asked);
        Assert.True(request.Anonymous);
        Assert.Equal(DeskApi.AnonymousViewer, request.Viewer);
        Assert.Equal(TimeSpan.FromSeconds(2), request.Limit);
        Assert.True(whileAsked!.Anonymous);
        Assert.Equal(QuickDeskPhase.Asking, whileAsked.Phase);

        // in: anonymous with the moment it ends
        for (var deadline = DateTime.UtcNow.AddSeconds(15); host.State.Phase != QuickDeskPhase.Watching; await Task.Delay(10))
        {
            Assert.True(DateTime.UtcNow < deadline, "watching");
        }

        Assert.True(host.State.Anonymous);
        Assert.NotNull(host.State.Until);
        Assert.InRange(host.State.Until!.Value, started, DateTimeOffset.UtcNow.AddSeconds(3));

        // the limit is up: the host ends the session itself - online again, no viewer, no time
        for (var deadline = DateTime.UtcNow.AddSeconds(20); host.State.Phase != QuickDeskPhase.Online; await Task.Delay(20))
        {
            Assert.True(DateTime.UtcNow < deadline, "the session did not end after its limit");
        }

        Assert.False(host.State.Anonymous);
        Assert.Null(host.State.Until);
        host.Stop();
    }
}
