using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Setup;

/// <summary>
/// The Windows setup of MatDesk in MatDesktop's setup window (SETUP-01, SETUP-02): one window for install, update and
/// uninstall, 600 × 560, the footer with "Version x · channel" (SETUP-07). Install: Welcome (per user, no administrator
/// rights, where to: SETUP-03) → Options → Progress → Finish. Update: Welcome with the installed and the new version →
/// Progress → Finish. Uninstall: what goes and "Auch meine Einstellungen und Server löschen" (off) → Progress → Finish (SETUP-04). The work
/// (InstallService, business layer) runs on a background task and reports its steps; the window only steers and cannot be
/// closed halfway through.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MatDeskSetup
{
    /// <summary>Shows the assistant; <paramref name="finished"/> gets true when the program folder has to be removed after this process ended.</summary>
    public static void Run(bool isUninstall, Action<bool> finished)
    {
        var removeProgramFolder = false;
        var isUpdate = !isUninstall && InstallService.IsInstalled;
        var source = App.ExecutablePath;
        MatSetupWindow? window = null;
        window = Create(isUninstall, isUpdate, InstallService.InstalledVersion, InstallService.ProgramFolder, async run =>
        {
            void Report(string step) => run.Progress.Report(new MatSetupReport(step, MatSetupStepState.Done));
            try
            {
                if (isUninstall)
                {
                    // The agent of the unattended access and its device on the server must not stay behind: first (the uninstall may delete the settings that know about them).
                    var left = await Task.Run(() => UnattendedAccess.TearDownForUninstallAsync(Report));
                    removeProgramFolder = await Task.Run(() => InstallService.Uninstall(run.DeleteData, Report));
                    window!.Steps[^1].Text = UninstalledText(run.DeleteData) + (left is null ? "" : "\n\n" + left);
                }
                else
                {
                    var choices = isUpdate ? null : Choices(run.Options);
                    await Task.Run(() => InstallService.Install(source, choices, Report));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(isUninstall ? "Uninstall failed" : "Setup failed", exception);
                throw new InvalidOperationException(F("{0}\n\nDetails stehen im Protokoll ({1}).", "{0}\n\nDetails are in the log ({1}).", exception.Message, AppPaths.LogDirectory), exception);
            }
        });

        window.Finished += (_, _) =>
        {
            if (window.StartNow)
            {
                InstallService.StartInstalled();
            }

            finished(removeProgramFolder);
        };
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// The window for install (or update) or uninstall, with what it shows decided here once: the mode, the installed
    /// version and the program folder. <paramref name="work"/> is the work of the Install, Update or Uninstall button.
    /// The self test and the snapshots pass work that touches nothing.
    /// </summary>
    public static MatSetupWindow Create(bool isUninstall, bool isUpdate, string? installedVersion, string programFolder, Func<MatSetupRun, Task> work)
    {
        var mode = isUninstall ? MatSetupMode.Uninstall : isUpdate ? MatSetupMode.Update : MatSetupMode.Setup;
        IReadOnlyList<MatSetupStep> steps = mode switch
        {
            MatSetupMode.Uninstall =>
            [
                MatSetupStep.Uninstall(T("Programm, Startmenü-Eintrag, Desktop-Verknüpfung und Autostart werden entfernt. Auf deinen Servern und in der MatCloud ändert sich nichts.", "The program, Start menu entry, desktop shortcut and autostart are removed. Nothing changes on your servers or in MatCloud.")),
            ],
            MatSetupMode.Update =>
            [
                MatSetupStep.Welcome(string.Empty, Note(T("Ein laufendes MatDesk wird beendet und danach wieder gestartet. Offene Sitzungen werden dabei getrennt; Einstellungen und Server bleiben erhalten.", "A running MatDesk is closed and started again afterwards. Open sessions are disconnected; settings and servers are kept."))),
            ],
            _ =>
            [
                // SETUP-03: for the user, without administrator rights, and where to. The folder on a line of its own: wrapped
                // inside a sentence the path breaks after "C:".
                MatSetupStep.Welcome(
                    T("MatDesk ist Fernwartung wie TeamViewer: einen anderen PC über seine ID und sein Kennwort sehen und steuern. Verbunden wird über deinen eigenen Server – MatGate oder einen MatDesk-Server.", "MatDesk is remote support like TeamViewer: view and control another PC by its ID and its password. You connect through your own server – MatGate or a MatDesk server."),
                    Note(F("Wird für dein Benutzerkonto installiert – ohne Administratorrechte – nach\n{0}", "Installed for your user account – without administrator rights – to\n{0}", programFolder))),
                MatSetupStep.WithOptions(null, [.. Options()]),
            ],
        };

        var finish = isUninstall
            ? MatSetupStep.Finish(UninstalledText(deleteData: false), offersStart: false)
            : MatSetupStep.Finish(F("{0} {1} ist installiert. Öffne es über das Startmenü oder das Symbol im Infobereich.", "{0} {1} is installed. Open it from the Start menu or the icon in the notification area.", AppInfo.DisplayName, AppInfo.Version));
        var version = isUninstall ? installedVersion ?? AppInfo.Version : AppInfo.Version;
        var window = new MatSetupWindow(new MatSetup(AppInfo.DisplayName, version, AppInfo.Channel, mode, steps, work)
        {
            Logo = Ui.Logo,
            WordMark = WordMark(),
            InstalledVersion = installedVersion ?? T("eine ältere Version", "an older version"),
            Finish = finish,
            DeleteDataText = T("Auch meine Einstellungen und Server löschen", "Also delete my settings and servers"),
            DeleteDataDescription = T("Einstellungen und die eingetragenen Server mit ihren Anmeldungen auf diesem Computer. Ohne Haken bleiben sie für eine spätere Installation erhalten. Auf den Servern und in der MatCloud selbst ändert sich nichts.", "Settings and the added servers with their sign-ins on this computer. Unticked, they are kept for a later installation. Nothing changes on the servers or in MatCloud itself."),
        });
        return window;
    }

    /// <summary>
    /// The switches of the Options step from the install options (installer.json, SETUP-08), each on as its default: the same
    /// questions MatLauncher asks before it installs quietly.
    /// </summary>
    internal static IEnumerable<MatSetupOption> Options()
    {
        var config = InstallerOptions.Config;
        if (config.Autostart is { } autostart)
        {
            yield return MatSetupOption.Autostart(T("Im Infobereich, ohne Fenster – damit Zeitpläne laufen", "In the notification area, without a window – so that schedules run")) with { IsOn = autostart.Default };
        }

        if (config.DesktopShortcut is { } shortcut)
        {
            yield return MatSetupOption.DesktopShortcut(T("Ein Startmenü-Eintrag wird immer angelegt", "A Start menu entry is always created")) with { IsOn = shortcut.Default };
        }

        if (config.AutomaticUpdates is { } updates)
        {
            yield return MatSetupOption.AutomaticUpdates(T("Neue Versionen ohne Rückfrage, MatDesk startet danach neu", "New versions without asking, then MatDesk restarts")) with { IsOn = updates.Default };
        }

        if (config.CliPath is { } cliPath && OperatingSystem.IsWindows())
        {
            yield return new MatSetupOption(CliOptionKey, T("Befehlszeile matdesk-cli zum PATH hinzufügen", "Add the matdesk-cli command line to PATH"),
                T("Damit „matdesk-cli“ in jeder Eingabeaufforderung und PowerShell bereitsteht", "So that “matdesk-cli” is available in every command prompt and PowerShell"), cliPath.Default);
        }

        // MatDesk opens no files: installer.json offers no file types, so there is no switch for them.
    }

    /// <summary>The answers of the Options step as install choices.</summary>
    internal static InstallChoices Choices(IReadOnlyDictionary<string, bool> options) => new(
        options.TryGetValue("shortcut", out var shortcut) ? shortcut : null,
        options.TryGetValue("autostart", out var autostart) ? autostart : null,
        options.TryGetValue("updates", out var updates) ? updates : null,
        CliPath: options.TryGetValue(CliOptionKey, out var cliPath) ? cliPath : null);

    /// <summary>The key of the switch "matdesk-cli on the PATH" in the Options step.</summary>
    internal const string CliOptionKey = "cli";

    /// <summary>The word mark of the title bar ("Mat" and "Desk" in the accent text) for the header of the setup.</summary>
    private static TextBlock WordMark()
    {
        var mark = new TextBlock { FontSize = MatTokens.Type.Fs2xl, FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var accent = new Run("Desk");
        accent.Bind(TextElement.ForegroundProperty, mark.GetResourceObservable("Mat.AccentText"));
        mark.Inlines = [new Run("Mat"), accent];
        return mark;
    }

    /// <summary>A note under the text of a step, in the tint of information.</summary>
    private static InfoBar Note(string text)
    {
        var note = new InfoBar { Margin = new Avalonia.Thickness(0) };
        note.Show(text, InfoSeverity.Info);
        return note;
    }

    private static string UninstalledText(bool deleteData) =>
        deleteData ? T("Programm, Einstellungen und Server wurden entfernt.", "The program, settings and servers have been removed.") : T("Das Programm wurde entfernt. Deine Einstellungen und Server bleiben erhalten.", "The program has been removed. Your settings and servers are kept.");
}
