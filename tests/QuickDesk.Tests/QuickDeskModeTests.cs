using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using QuickDesk.Business;
using QuickDesk.Windows;
using ThixDesk.Share;
using static QuickDesk.Tests.QuickDeskWindowTests;

namespace QuickDesk.Tests;

/// <summary>
/// The modes of a session at QuickDesk (docs/thixdesk-plan.md, step 10 B and C): the question names whether the supporter wants to WATCH or to STEER, a watcher's request to steer is a question of its
/// own (default "Ablehnen"), the bar says "sieht" or "steuert" and takes the control back ("Nur noch ansehen lassen"), and the window shows the PC's fixed ID.
/// </summary>
public sealed class QuickDeskModeTests
{
    private static DeskRequest Ask(string mode, DeskRequestKind kind, CancellationToken token) =>
        new("Max Mustermann", "Support Schmoldt IT", true, token) { Mode = mode, Kind = kind };

    [AvaloniaFact]
    public async Task TheQuestionNamesWhetherTheSupporterWantsToWatchOrToSteer()
    {
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var (window, host) = Open(Target);
            window.Render(Online(host));
            using var cancel = new CancellationTokenSource();

            var watch = window.AskAsync(Ask(DeskModes.View, DeskRequestKind.Access, cancel.Token));
            Settle();
            var dialog = window.Dialog!;
            Assert.Equal("Darf jemand Ihren Bildschirm ansehen?", dialog.Question);
            Assert.Contains("Max Mustermann", FindText(dialog));
            Assert.Contains("möchte Ihren Bildschirm ansehen", dialog.Body);
            Assert.Contains("Maus und Tastatur kann er dabei nicht benutzen", dialog.Body);
            Assert.Equal([("möchte Ihren Bildschirm ", false), ("ansehen", true)], AccessDialog.Sentence(Ask(DeskModes.View, DeskRequestKind.Access, cancel.Token)).Take(2));
            Save(dialog, $"question-view-{theme}");
            dialog.DeclineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(await watch.WaitAsync(TimeSpan.FromSeconds(5)));

            var steer = window.AskAsync(Ask(DeskModes.Control, DeskRequestKind.Access, cancel.Token));
            Settle();
            dialog = window.Dialog!;
            Assert.Equal("Darf jemand Ihren PC steuern?", dialog.Question);
            Assert.Contains("möchte Ihren PC steuern", dialog.Body);
            Assert.Equal([("möchte Ihren PC ", false), ("steuern", true)], AccessDialog.Sentence(Ask(DeskModes.Control, DeskRequestKind.Access, cancel.Token)).Take(2));
            Save(dialog, $"question-control-{theme}");
            dialog.AllowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(await steer.WaitAsync(TimeSpan.FromSeconds(5)));
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public async Task ARequestToSteerIsAQuestionOfItsOwnAndTheDefaultIsNo()
    {
        var (window, host) = Open(Target);
        window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann"));
        using var cancel = new CancellationTokenSource();

        var answer = window.AskAsync(Ask(DeskModes.Control, DeskRequestKind.ControlRequest, cancel.Token));
        Settle();

        var dialog = window.Dialog!;
        Assert.Equal("Darf er jetzt steuern?", dialog.Question);
        Assert.Contains("möchte jetzt steuern", dialog.Body);
        Assert.Contains("Ohne Ihre Antwort wird abgelehnt", dialog.Body);
        Assert.Contains("Steuern zulassen", FindText(dialog));
        Assert.True(dialog.Topmost);
        Assert.True(dialog.DeclineButton.IsDefault && dialog.DeclineButton.IsCancel);
        Assert.False(dialog.AllowButton.IsDefault);
        Save(dialog, "request-control");

        // the time is up (the host cancels the question): it closes by itself, the answer is no
        cancel.Cancel();
        Settle();
        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(window.Dialog);
        window.Close();
    }

    [AvaloniaFact]
    public void TheBarAndTheWindowSayWhetherTheSupporterOnlySeesOrSteersAndTakeTheControlBack()
    {
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var (window, host) = Open(Target);

            // he only watches: "sieht", no button to take anything back
            window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann", DeskModes.View));
            Settle();
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", window.Overlay.BarText);
            Assert.Contains("Max Mustermann sieht gerade Ihren Bildschirm", window.StatusText);
            Assert.False(window.Overlay.RevokeButton!.IsVisible);
            Assert.False(window.RevokeButton.IsVisible);
            Save(window.Overlay.Windows.Last(), $"bar-view-{theme}");

            // he asked to steer: said in the bar while the question is open
            window.Render(host.State with { ControlRequested = true });
            Settle();
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm – Steuerung angefragt", window.Overlay.BarText);

            // he steers: "steuert", and both the bar and the window can take the control back
            window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann", DeskModes.Control));
            Settle();
            Assert.Equal("Max Mustermann steuert Ihren PC", window.Overlay.BarText);
            Assert.Contains("Max Mustermann steuert gerade Ihren PC", window.StatusText);
            Assert.True(window.Overlay.RevokeButton!.IsVisible);
            Assert.True(window.RevokeButton.IsVisible);
            Save(window, $"steering-{theme}");
            Save(window.Overlay.Windows.Last(), $"bar-steering-{theme}");

            FindButton(window.Overlay.Windows.Last(), "Nur noch ansehen lassen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.RevokeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.Equal(2, host.Revokes);

            // control taken back: the same session, now only watching
            window.Render(Online(host, QuickDeskPhase.Watching, "Max Mustermann", DeskModes.View));
            Settle();
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", window.Overlay.BarText);
            Assert.False(window.Overlay.RevokeButton!.IsVisible);
            Assert.True(window.Overlay.IsComplete);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public void WhileAQuestionIsOpenTheWindowSaysWhatIsAsked()
    {
        var (window, host) = Open(Target);

        window.Render(Online(host, QuickDeskPhase.Asking, "Max Mustermann") with { AskedMode = DeskModes.View, AskedKind = DeskRequestKind.Access });
        Assert.Equal("Max Mustermann möchte Ihren Bildschirm ansehen.", window.StatusText);
        window.Render(host.State with { AskedMode = DeskModes.Control });
        Assert.Equal("Max Mustermann möchte Ihren PC steuern.", window.StatusText);
        var request = Online(host, QuickDeskPhase.Watching, "Max Mustermann") with { AskedMode = DeskModes.Control, AskedKind = DeskRequestKind.ControlRequest, ControlRequested = true };
        window.Render(request);
        Assert.StartsWith("Max Mustermann sieht gerade Ihren Bildschirm", window.StatusText);
        Assert.Equal("Max Mustermann sieht Ihren Bildschirm – Steuerung angefragt", window.Overlay.BarText);
        Assert.Equal("Max Mustermann sieht Ihren Bildschirm und möchte jetzt steuern.", QuickDeskWindow.AskingText(request));
        window.Close();
    }

    [AvaloniaFact]
    public void TheWindowShowsThatTheIdIsThisComputersAndThatTheFixedIdIsBusyInWords()
    {
        var (window, host) = Open(Target);

        window.Render(Online(host) with { IdIsFixed = true, IdKeptDays = 90 });
        Assert.Equal("482 915 307", window.IdText);
        Assert.Contains("bei jedem Start dieselbe", window.FixedIdNote);
        Assert.Contains("90 Tage", window.FixedIdNote);
        Assert.Contains("Kennwort ist bei jedem Start neu", window.FixedIdNote);
        Save(window, "fixed-id-light");

        // an ID that is random for this run says nothing of the kind
        window.Render(Online(host) with { IdIsFixed = false });
        Assert.Equal("", window.FixedIdNote);

        // the fixed ID is held by another program (409): this start is online with a random ID and the window says so - no "keeps trying", no problem line
        window.Render(Online(host) with { IdIsFixed = false, FixedIdBusy = true });
        Assert.Equal("482 915 307", window.IdText);
        Assert.Contains("Die feste ID dieses Computers ist gerade belegt", window.FixedIdNote);
        Assert.Contains("anderes Programm, anderer Benutzer oder der installierte Agent", window.FixedIdNote);
        Assert.Contains("nur für diesen Start", window.FixedIdNote);
        Assert.DoesNotContain("bei jedem Start dieselbe", window.FixedIdNote);
        Assert.Equal("", window.ProblemText);
        Save(window, "fixed-id-busy-light");
        window.Close();
    }
}
