using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using MatCloud.Contract;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk;

/// <summary>
/// "ThixDesk.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or
/// single-file packaging could break silently: JSON of settings, the servers and the update manifest, the Desk-API types and the
/// picture format "tiles", the protected token store, Windows shortcuts (COM) and every window of the app with its bindings (from the
/// sample data). It runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report and ends
/// with exit code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        var report = new StringBuilder($"ThixDesk {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { ConfirmCloseSession = false, Theme = ThemeChoice.Dark, OpenSessionIn = OpenSessionIn.FullScreen });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { ConfirmCloseSession: false, Theme: ThemeChoice.Dark, OpenSessionIn: OpenSessionIn.FullScreen }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixDeskSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixDeskSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixDeskSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("Desk-API types (JSON) and tiles", () =>
        {
            var info = JsonSerializer.Deserialize<DeskInfo>("""{"api":1,"kind":"matgate","name":"Matgate","version":"0.66.0","quickDesk":true,"features":["screen"]}""", DeskApi.Json);
            Ensure(info is { Api: 1, Kind: DeskApi.KindMatgate, QuickDesk: true }, "info not read");
            var hello = JsonSerializer.SerializeToNode(new DeskHello("dabc"), DeskApi.Json)!.AsObject();
            Ensure(hello["session"]?.GetValue<string>() == "dabc" && !hello.ContainsKey("viewer"), "hello not written");
            var pixels = new byte[4 * 4 * 4];
            Random.Shared.NextBytes(pixels);
            var packed = ScreenTiles.Pack(pixels, 16, 0, 0, 4, 4);
            Ensure(ScreenTiles.Unpack(packed, 4, 4).AsSpan().SequenceEqual(pixels), "a tile did not survive packing");
            var wire = DeskWire.Decode(DeskWire.Encode(DeskOps.Hello, new JsonObject { ["session"] = "dabc" }, packed));
            Ensure(wire.Op == DeskOps.Hello && wire.Payload.Length == packed.Length, "the wire did not survive");
            return Task.FromResult("");
        });

        await Check("H.264 decoder (Cisco's OpenH264: fetch, unpack, decode)", async () =>
        {
            // The trimmed program must be able to unpack Cisco's .bz2 and to bind the library; the network may be missing where this runs: then it is only said.
            SettingsService.Update(settings => settings with { SessionH264 = true });
            var library = await H264Codec.PrepareAsync(CancellationToken.None);
            if (library is null)
            {
                return $"not checked: {H264Codec.Problem ?? "no binary for this system"}";
            }

            using var decoder = H264Codec.Open(library, out var problem) ?? throw new InvalidOperationException(problem);
            var stream = new Matgate.Display.Video.H264PcmStream(32, 16);
            var grey = new byte[32 * 16];
            Array.Fill(grey, (byte)126);
            var chroma = new byte[16 * 8];
            Array.Fill(chroma, (byte)128);
            var picture = new Matgate.Display.Video.BgrxPicture();
            Ensure(decoder.Decode(stream.KeyPicture(grey, chroma, chroma), picture) == Matgate.Display.Video.H264Result.Picture && picture is { Width: 32, Height: 16 }, "a test picture was not decoded");
            return $"OpenH264 {decoder.Version}";
        });

        await Check("servers (settings, vault, Desk-API calls)", async () =>
        {
            SampleData.Create();
            SettingsStore.Reset();
            var accounts = DeskServers.Accounts();
            Ensure(accounts.Count == 2 && DeskServers.Default()?.Id == SampleData.OfficeServerId, "servers not read back");
            Ensure(DeskServers.ReadToken(DeskServers.Find(SampleData.OfficeServerId)!) == "mgd_sample", "the token is not in the vault");
            var check = await DeskServers.CheckAsync(SampleData.OfficeUrl);
            Ensure(check.IsDeskServer, check.Message);
            var sessions = await DeskClient.SessionsAsync(SampleData.OfficeServerId);
            Ensure(sessions.Count == 3, "sessions not read");
            return $"{sessions.Count} waiting sessions";
        });

        await Check("MatCloud contract (JSON) and the sync items", () =>
        {
            var item = new SyncItemDto { Collection = SyncCollections.Favorites, Key = Guid.NewGuid().ToString("D"), Data = "{}", UpdatedAt = DateTimeOffset.UtcNow };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items.Count == 1 && back.Items[0].Key == item.Key, "the sync items did not survive JSON");
            Ensure(CloudApps.Find(CloudApps.Desk)?.Name == "ThixDesk", "app id missing in the contract");
            return Task.FromResult($"{SyncLedger.Pending(100).Count} changes for the cloud");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var stored = TokenStore.Save("self-test", "geheim");
            Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
            TokenStore.Delete("self-test");
            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixDesk.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            SampleData.Create();
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle();
            await window.StartPage.LoadSessionsAsync();
            Ensure(window.StartPage.Sessions.ItemCount == 3, $"the start page shows {window.StartPage.Sessions.ItemCount} waiting sessions");
            window.ShowSettings(Pages.SettingsPage.ServersTab);
            await Settle();
            Ensure(window.SettingsPage.Servers.List.ItemCount == 2, "the servers are not listed");
            window.ShowServerForm(SampleData.OfficeServerId);
            await Settle();
            window.ShowServerForm(null);
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixDeskSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
