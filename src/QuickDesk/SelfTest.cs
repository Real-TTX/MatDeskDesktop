using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Mat.Remote.Contracts.Desk;
using QuickDesk.Business;
using QuickDesk.Windows;
using MatDesk.Core.Business;

namespace QuickDesk;

/// <summary>
/// "QuickDesk.exe --self-test &lt;report&gt;": the published program checks itself - what trimming or single-file packaging could break silently: the name of the file, the
/// JSON of the Desk-API, the host of Mat.Agent (its screen plugin, the registration at a server - a stand-in on this computer), the windows. Writes the report and ends
/// with 0 (all passed) or 1. CI runs it on every Windows build; nothing leaves this computer.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        // the checks read German texts, also on an English runner of CI
        MatDesktop.MatLanguage.Apply(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"QuickDesk {QuickDeskInfo.Version} self test{Environment.NewLine}");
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

        await Check("name of the file", () =>
        {
            var written = QuickDeskName.TryEncode(new Uri("https://desk.rltx.de"), "k7q2", "Support") ?? throw new InvalidOperationException("not written");
            Ensure(QuickDeskName.TryParse(written + " (1).exe", out var read) && read is { Invite: "K7Q2", Name: "Support" } && read.Server.Host == "desk.rltx.de", "not read back");
            Ensure(!QuickDeskName.TryParse("QuickDesk_" + written["QuickDesk_".Length..].Replace('e', 'x') + ".exe", out _), "a broken code was taken");
            return Task.FromResult("");
        });

        // Where this program was started from: a file or folder named QuickDesk_<code> must be read (CI renames the program and runs this); under any other name there is none.
        await Check("own name", () =>
        {
            var own = QuickDeskName.OwnFileName(Environment.ProcessPath, AppContext.BaseDirectory);
            var read = QuickDeskInfo.FromOwnName();
            Ensure(!(own?.StartsWith(QuickDeskName.Prefix, StringComparison.OrdinalIgnoreCase) == true && read is null), $"the name {own} carries a code that is not read");
            report.AppendLine(read is null ? "own name: none" : $"own name: {read.Server} {read.Code}");

            // without a name the window connects to the master (the own NAME is still none)
            var master = QuickDeskName.Create(new Uri(QuickDeskName.MasterUrl), null, null);
            Ensure(QuickDeskInfo.AddressOf(master.Server) == "desk.matcloud.info" && master.Invite is null, "the master server is not read");
            report.AppendLine(read is null ? $"target: master {QuickDeskInfo.AddressOf(master.Server)}" : $"target: {QuickDeskInfo.AddressOf(read.Server)}");
            return Task.FromResult(own ?? "");
        });

        // A stand-in for the server on this computer: /app/api/desk/info and /api/desk/quick, as JSON the host and the lookup must be able to read.
        using var server = new StandInServer();
        var target = new QuickDeskName(new Uri(server.Address), "K7Q2", null);

        await Check("server's own name (JSON)", async () =>
        {
            var info = await QuickDeskInfo.LookUpAsync(target.Server, CancellationToken.None);
            Ensure(info is { Name: "Stand-in", Api: 1 }, "info not read");
            return "";
        });

        await Check("host registers at the server (JSON, Mat.Agent, screen plugin)", async () =>
        {
            var host = new QuickDeskHost(target, _ => Task.FromResult(false), "SELFTEST-PC", "0.0.0", TimeSpan.FromMilliseconds(50));
            host.Start();
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (host.State.DeskId is null && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50);
                }

                Ensure(host.State.DeskId == "123456789", "no ID: " + host.State.Phase + " " + host.State.Problem);
                Ensure(host.State.Password.Length == 6, "no password");
                Ensure(server.LastQuick.Contains("\"invite\":\"K7Q2\"", StringComparison.Ordinal) && server.LastQuick.Contains("SELFTEST-PC", StringComparison.Ordinal), "the request was: " + server.LastQuick);
                return $"ID {host.State.DeskId}";
            }
            finally
            {
                host.Stop();
            }
        });

        // Step 16: the design's JSON as the server sends it, read and cleaned in the trimmed program; the window takes it and goes back to the normal look.
        await Check("design (JSON, step 16)", () =>
        {
            var json = """{"designId":"design-a","version":2,"name":"Muster IT","accent":{"light":"#0E7C86","dark":"#4FD1C5"},"welcome":"Willkommen","contact":{"phone":"+49 30 1234","web":"https://muster.example"},"logo":"/desk/quick/brand/design-a/2.png"}""";
            var brand = System.Text.Json.JsonSerializer.Deserialize<Mat.Remote.Contracts.Desk.DeskBrand>(json, Mat.Remote.Contracts.Desk.DeskApi.Json)?.Clean();
            Ensure(brand is { Name: "Muster IT", Accent.Light: "#0E7C86", Contact.Phone: "+49 30 1234", Logo: "/desk/quick/brand/design-a/2.png" }, "the design was not read");
            Ensure(QuickDeskName.TryParse(QuickDeskName.TryEncode(new Uri("https://desk.example.com"), null, null, link: "K7Q2M8PX4R"), out var linked) && linked!.Link == "K7Q2M8PX4R", "the link in the name was not read");
            var window = new QuickDeskWindow(target, (_, _) => new SelfTestHost());
            window.ApplyBrand(new QuickDeskBrandData(brand!, null));
            Ensure(window.Title == "Muster IT – QuickDesk" && window.HeadName == "Muster IT", "the window does not show the design");
            window.ApplyBrand(null);
            Ensure(window.Title == "QuickDesk", "the design stays");
            window.Close();
            return Task.FromResult("");
        });

        await Check("windows", () =>
        {
            var fake = new SelfTestHost();
            var window = new QuickDeskWindow(target, (_, _) => fake);
            fake.Set(QuickDeskPhase.Online);
            window.Render(fake.State);
            Ensure(window.IdText == "123 456 789" && window.ServerClaimText == "nennt sich „Stand-in“", "the window does not show the state: " + window.IdText);
            fake.Set(QuickDeskPhase.Watching);
            window.Render(fake.State);
            Ensure(window.Overlay.IsShown && window.Overlay.Windows.Count >= 5, "no frame and bar");
            window.Render(fake.State with { Phase = QuickDeskPhase.Online });
            Ensure(!window.Overlay.IsShown, "the frame stays");
            window.Close();
            var asking = new QuickDeskWindow(null, (_, _) => fake);
            Ensure(asking.IsAddressPanelVisible, "no question for the address");
            asking.Close();
            return Task.FromResult("");
        });

        report.AppendLine(failures == 0 ? "all passed" : $"{failures} failed");
        try
        {
            File.WriteAllText(reportPath, report.ToString());
        }
        catch (IOException)
        {
        }

        Console.Out.Write(report);
        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class SelfTestHost : IQuickDeskHost
    {
        public QuickDeskState State { get; private set; } = new(QuickDeskPhase.Connecting, "Stand-in", "127.0.0.1", null, "", null, null, true);

        public event Action? Changed;

        public void Set(QuickDeskPhase phase)
        {
            State = State with { Phase = phase, DeskId = "123456789", Password = "x7k2pq", Viewer = phase == QuickDeskPhase.Watching ? "Max Mustermann" : null };
            Changed?.Invoke();
        }

        public void Start()
        {
        }

        public void NewPassword()
        {
        }

        public QuickDeskShare Share { get; private set; } = QuickDeskShare.All;

        public Task<bool> RevokeControlAsync() => Task.FromResult(false);

        public event Action<Matgate.Agent.Desk.DeskNotice>? Notice
        {
            add { }
            remove { }
        }

        public void SetShare(bool? clipboard = null, bool? files = null, bool? audio = null, bool? usb = null) =>
            Share = new QuickDeskShare(clipboard ?? Share.Clipboard, files ?? Share.Files, audio ?? Share.Audio, usb ?? Share.Usb);

        public Task<bool> DetachUsbAsync(string id) => Task.FromResult(false);

        public void Stop()
        {
        }
    }

    /// <summary>The two ways of the Desk-API that need no WebSocket, over a TCP socket on this computer.</summary>
    private sealed class StandInServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public StandInServer()
        {
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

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
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }

        private async Task AnswerAsync(TcpClient client)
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
                        json = System.Text.Json.JsonSerializer.Serialize(new DeskInfo(1, DeskApi.KindMatgate, "Stand-in", "0.0.0", true, DeskApi.Features), DeskApi.Json);
                    }
                    else if (head.StartsWith("POST " + DeskApi.QuickPath, StringComparison.Ordinal))
                    {
                        LastQuick = body;
                        json = System.Text.Json.JsonSerializer.Serialize(new QuickResponse("123456789", "mdq_selftest", 120), DeskApi.Json);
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
                catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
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
