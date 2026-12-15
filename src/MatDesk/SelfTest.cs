using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using MatCloud.Contract;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk;

/// <summary>
/// "MatDesk.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or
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
        // the checks read German texts, also on an English runner of CI
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"MatDesk {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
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
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"MatDeskSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"MatDeskSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "MatDeskSetup.exe", "manifest not read");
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
            Ensure(accounts.Count == 3 && DeskServers.Default()?.Id == SampleData.OfficeServerId, "servers not read back");
            Ensure(DeskServers.Master() is { Name: "desk.matcloud.info", ServerUrl: DeskServers.MasterUrl } master && master.Id == DeskServers.MasterId, "the master server is not there");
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
            Ensure(CloudApps.Find(CloudApps.Desk) is not null, "app id missing in the contract");
            return Task.FromResult($"{SyncLedger.Pending(100).Count} changes for the cloud");
        });

        await Check("groups and computers (sync items keep the fields they do not know)", () =>
        {
            var id = Guid.NewGuid();
            var item = new SyncItemDto { Collection = SyncCollections.Groups, Key = id.ToString("D"), Data = """{"v":2,"name":"Kunden","order":1024,"icon":"star","updateDate":"2026-12-09T10:00:00Z"}""", UpdatedAt = DateTimeOffset.UtcNow };
            Ensure(CloudSyncItems.Apply(item), "the group was not taken over");
            SettingsStore.Reset();
            var group = DeskComputers.FindGroup(id);
            Ensure(group is { Name: "Kunden", Version: 2 } && group.Extra?.ContainsKey("icon") == true, "the group or its extra field did not survive a save");
            var back = CloudSyncItems.ToItem(new PendingRow(SyncCollections.Groups, id, false, group!.UpdateDate));
            Ensure(back?.Data is { } data && data.Contains("\"icon\":\"star\"", StringComparison.Ordinal) && data.Contains("\"v\":2", StringComparison.Ordinal), "the extra field did not go back");
            DeskComputers.DeleteGroup(id);
            return Task.FromResult("");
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

        await Check("devices of the unattended access (JSON, state, agent version)", () =>
        {
            var response = JsonSerializer.Deserialize<DeviceResponse>("""{"deskId":"246813579","agentToken":"x","name":"PC","assigned":"group","groupName":"Büro"}""", DeskApi.Json);
            Ensure(response is { DeskId: "246813579", Assigned: DeviceAssignment.Group, GroupName: "Büro" }, "the device was not read");
            var written = JsonSerializer.Serialize(new DeviceRequest("PC", "windows", "0.1.0", Guid.Empty, null), DeskApi.Json);
            Ensure(written.Contains("\"groupId\"", StringComparison.Ordinal) && !written.Contains("replaceDeskId", StringComparison.Ordinal), "the request was: " + written);
            var entries = JsonSerializer.Deserialize<List<DeviceEntry>>("""[{"deskId":"1","name":"n","os":"windows","online":true,"assigned":"user"}]""", DeskApi.Json);
            Ensure(entries is [{ Online: true }], "the list was not read");
            SettingsService.UpdateShare(settings => settings with { Unattended = new UnattendedAccessState { DeskId = "246813579", AgentVersion = "0.18.0.1", InstalledAt = DateTimeOffset.UtcNow } });
            SettingsStore.Reset();
            Ensure(UnattendedAccess.Current is { DeskId: "246813579", Assigned: "user" }, "the state did not survive a save");
            SettingsService.UpdateShare(settings => settings with { Unattended = null });
            Ensure(Matgate.Agent.Install.AgentPackage.IsNewEnough("0.18.0.57") && !Matgate.Agent.Install.AgentPackage.IsNewEnough("0.17.0.1"), "the agent version check");
            return Task.FromResult("");
        });

        await Check("share this PC (host of Mat.Agent, registration at a server)", async () =>
        {
            using var server = new StandInServer();
            DeskServers.HandlerForTests = null;
            var account = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Stand-in", ServerUrl = server.Address });
            try
            {
                await ShareThisPc.StartAsync(account.Id);
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (ShareThisPc.State.DeskId is null && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50);
                }

                var state = ShareThisPc.State;
                Ensure(state.DeskId == "123456789" && state.Password.Length == 6, "no ID and password: " + state.Phase + " " + state.Problem);
                Ensure(server.LastQuick.Contains(AppInfo.MachineName, StringComparison.Ordinal), "the request was: " + server.LastQuick);
                return $"ID {state.FormattedId}";
            }
            finally
            {
                ShareThisPc.Stop();
                DeskServers.Delete(account.Id);
            }
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "MatDesk.lnk");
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
            await window.StartPage.Computers.LoadAsync();
            Ensure(window.StartPage.Computers.Computers.Count == 4 && window.StartPage.Computers.ShownSections.Count == 3, $"Meine Computer shows {window.StartPage.Computers.Computers.Count} computers in {window.StartPage.Computers.ShownSections.Count} sections");
            Ensure(window.StartPage.Sessions.ItemCount == 2, $"the start page shows {window.StartPage.Sessions.ItemCount} waiting sessions");
            window.ShowSettings(Pages.SettingsPage.ServersTab);
            await Settle();
            Ensure(window.SettingsPage.Servers.List.ItemCount == 3, "the servers are not listed");
            window.ShowServerForm(SampleData.OfficeServerId);
            await Settle();
            window.ShowServerForm(DeskServers.Master()!.Id);
            await Settle();
            Ensure(window.ServerForm.UrlBox.IsReadOnly && !window.ServerForm.Layout.Delete.IsVisible, "the master's form lets its address be changed or offers to remove it");
            window.ShowServerForm(null);
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.MatDeskSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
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

    /// <summary>The two ways of the Desk-API that a host needs without a WebSocket (info and registration), over a TCP socket on this computer.</summary>
    private sealed class StandInServer : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public StandInServer()
        {
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public string Address => $"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}";

        public string LastQuick { get; private set; } = "";

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => AnswerAsync(client));
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {
            }
        }

        private async Task AnswerAsync(System.Net.Sockets.TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[16384];
                    var text = "";
                    while (!text.Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await stream.ReadAsync(buffer);
                        if (read == 0)
                        {
                            return;
                        }

                        text += Encoding.UTF8.GetString(buffer, 0, read);
                    }

                    var split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    var head = text[..split];
                    var body = text[(split + 4)..];
                    var length = 0;
                    foreach (var line in head.Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            length = int.Parse(line[15..].Trim());
                        }
                    }

                    while (Encoding.UTF8.GetByteCount(body) < length)
                    {
                        var read = await stream.ReadAsync(buffer);
                        if (read == 0)
                        {
                            break;
                        }

                        body += Encoding.UTF8.GetString(buffer, 0, read);
                    }

                    string json;
                    var status = "200 OK";
                    if (head.StartsWith("GET " + DeskApi.InfoPath, StringComparison.Ordinal))
                    {
                        json = JsonSerializer.Serialize(new DeskInfo(1, DeskApi.KindMatgate, "Stand-in", "0.0.0", true, DeskApi.Features), DeskApi.Json);
                    }
                    else if (head.StartsWith("POST " + DeskApi.QuickPath, StringComparison.Ordinal))
                    {
                        LastQuick = body;
                        json = JsonSerializer.Serialize(new QuickResponse("123456789", "mdq_selftest", 120), DeskApi.Json);
                    }
                    else
                    {
                        json = "{}";
                        status = "404 Not Found";
                    }

                    var bytes = Encoding.UTF8.GetBytes(json);
                    var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header);
                    await stream.WriteAsync(bytes);
                }
                catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
                {
                }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
