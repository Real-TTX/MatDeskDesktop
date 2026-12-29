using Avalonia;
using Avalonia.Controls;
using QuickDesk.Business;
using MatDesk.Core.Business;

namespace QuickDesk;

internal static class Program
{
    /// <summary>
    /// QuickDesk: the server comes from the program's own file name (QuickDesk_&lt;code&gt;.exe, QuickDesk_&lt;code&gt;.app). Without a code it is the master server (desk.matcloud.info); "Andere Adresse" lets the person type another.
    /// For tries: <c>--server https://desk.example.com [--invite K7Q2 | --link K7Q2M8PX4R] [--name "Support"]</c> says the same as a file name would (the same rules: https, http only for this
    /// computer). <c>--self-test &lt;report&gt;</c> checks the published program (CI).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // macOS: only says what it is allowed, for the running QuickDesk (MacAccess) - no window, and nothing is tidied up.
        if (args is [MatDesk.Core.Platform.MacAccess.Argument])
        {
            return MatDesk.Core.Platform.MacAccess.Answer();
        }

        if (args.Length >= 1 && args[0] == SelfTest.Argument)
        {
            return BuildAvaloniaApp(selfTestReport: args.Length > 1 ? args[1] : "self-test.txt").StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }

        // The single file unpacks itself under %TEMP%\.net\<its name> (the name carries the code): the leftovers of earlier runs go now, this run's after the end.
        var unpacked = ExtractFolder.OwnOf(AppContext.BaseDirectory);
        if (unpacked is not null)
        {
            _ = Task.Run(() => ExtractFolder.RemoveStale(unpacked, TimeSpan.FromHours(1)));
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);

        // Step 16: the design of the invitation or link in the name - at most 3 s before the window (else it comes later); kept designs that are stale go first.
        var target = ReadTarget(args);
        var brand = QuickDeskBrand.Begin(target, QuickDeskBrand.StartWait);
        var result = BuildAvaloniaApp(target: target, brand: brand).StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
        if (unpacked is not null)
        {
            ExtractFolder.RemoveAfterExit(unpacked);
        }

        return result;
    }

    /// <summary>The server, the invitation and the support's name: the arguments of a try, else the name of the file; null = none (the window takes the master).</summary>
    internal static QuickDeskName? ReadTarget(string[] args)
    {
        string? Option(string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        if (Option("--server") is { } server && Uri.TryCreate(server, UriKind.Absolute, out var uri) && QuickDeskName.IsAllowedServer(uri))
        {
            return QuickDeskName.Create(uri, Option("--invite"), Option("--name"), Option("--link"));
        }

        return QuickDeskInfo.FromOwnName();
    }

    public static AppBuilder BuildAvaloniaApp(QuickDeskName? target = null, string? selfTestReport = null, Task<QuickDeskBrandData?>? brand = null) =>
        AppBuilder.Configure(() => new App(target, selfTestReport, brand))
            .UsePlatformDetect()
            // macOS: DisableDefaultApplicationMenuItems leaves out Avalonia's English items of the menu of the program, MatAppMenu gives it its own in German
            // (ausblenden, beenden …); not UseMatAppMenu(): Avalonia keeps only the last options of a type
            .With(new MacOSPlatformOptions { ShowInDock = true, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
