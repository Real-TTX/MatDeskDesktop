using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MatDesktop;
using QuickDesk.Business;
using QuickDesk.Windows;
using MatDesk.Core.Business;

namespace QuickDesk;

/// <summary>QuickDesk: the look of MatDesktop in MatDesk's accent (or a design's, step 16), one window, and the end of the program with it.</summary>
public sealed class App : Application
{
    /// <summary>MatDesk's accent (the same as the app that makes the invitations).</summary>
    public const string Accent = "#9333EA";

    private readonly QuickDeskName? _target;
    private readonly string? _selfTestReport;
    private readonly Task<QuickDeskBrandData?>? _brand;

    public App()
        : this(null, null)
    {
    }

    internal App(QuickDeskName? target, string? selfTestReport, Task<QuickDeskBrandData?>? brand = null)
    {
        _target = target;
        _selfTestReport = selfTestReport;
        _brand = brand;
    }

    public override void Initialize()
    {
        // QuickDesk speaks German, the texts of MatDesktop too.
        MatText.Language = "de";
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // MatDesk's own layer over it: cards with a shadow instead of lines, rows that answer the pointer, quiet buttons (src/Shared/Look)
        MatDesk.Look.DeskLook.Install(this);
        // the menu of the program on macOS (instead of "About Avalonia"): QuickDesk has no About and no settings, only ausblenden and beenden
        MatAppMenu.Install(this, "QuickDesk");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        if (_selfTestReport is not null)
        {
            Dispatcher.UIThread.Post(async () => desktop.Shutdown(await SelfTest.RunAsync(_selfTestReport)));
            return;
        }

        // A window that cannot be shown is no reason to leave the person with nothing: the error is shown once, then the program ends.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            System.Diagnostics.Debug.WriteLine("QuickDesk: " + e.Exception);
            e.Handled = true;
        };

        // without a server in the file name (and without --server) QuickDesk connects to the master at once
        var window = new QuickDeskWindow(_target, MakeHost, master: new Uri(QuickDeskName.MasterUrl));
        // step 16: the design of the invitation or link - waited for at most 3 s before this (Program.Main); applied before the window shows when it is there, else when it arrives
        if (_brand is not null)
        {
            window.UseBrand(_brand);
        }

        desktop.MainWindow = window;
        window.Show();
    }

    private static IQuickDeskHost MakeHost(QuickDeskName target, QuickDeskAsks asks) => new QuickDeskHost(target, asks.Access, confirmPermanent: asks.Permanent, confirmUsb: asks.Usb);
}
