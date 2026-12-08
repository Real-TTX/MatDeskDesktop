using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;

namespace ThixDesk.Tests;

/// <summary>
/// A desk server as far as ThixDesk speaks to it over HTTP (Desk-API v1): <c>/app/api/desk/info</c> (anonymous), the sign-in
/// (<c>/app/api/token</c> with PKCE, <c>/app/api/logout</c>), the waiting sessions and the invitations (Bearer <see cref="Token"/>). Shared by the
/// tests of the core and the UI tests (one file, compiled into both).
/// </summary>
internal sealed class FakeDeskServer : HttpMessageHandler
{
    public const string Token = "mgd_test-token";
    public static readonly Guid DeviceId = Guid.Parse("0d000000-0000-4000-8000-000000000001");

    public string? Challenge { get; set; }

    public string Code { get; } = "one-time-code";

    public bool TokenValid { get; set; } = true;

    /// <summary>The answer of /app/api/desk/info; null: the server does not know the path (404).</summary>
    public DeskInfo? Info { get; set; } = new(1, DeskApi.KindMatgate, "Matgate Labor", "0.66.0", true, DeskApi.Features);

    /// <summary>Set: the answer of info is this raw text (not JSON, say).</summary>
    public string? InfoText { get; set; }

    public bool Unreachable { get; set; }

    /// <summary>How long the info answer takes (a server behind a firewall that drops packets).</summary>
    public TimeSpan InfoDelay { get; set; }

    public int LogoutCalls { get; private set; }

    public List<string?> Authorizations { get; } = [];

    public List<InviteRequest?> Invites { get; } = [];

    /// <summary>When set, an invitation is refused with 400 and this error (the server's address cannot go into a QuickDesk file).</summary>
    public string? InviteError { get; set; }

    /// <summary>What was asked at /desk/quick/... (the path, then the Authorization header, in turn).</summary>
    public List<string> Downloads { get; } = [];

    public byte[] QuickDeskFile { get; set; } = [.. "MZ"u8.ToArray(), 1, 2, 3, 4];

    public string QuickDeskFileName { get; set; } = "QuickDesk_eyJ2IjoxLCJ1IjoiaHR0cHM6Ly9tYXRnYXRlLnRlc3QiLCJpIjoiSzdRMiJ9.exe";

    public HttpStatusCode QuickDeskStatus { get; set; } = HttpStatusCode.OK;


    // ---- devices of "Unbeaufsichtigter Zugriff" ----

    /// <summary>The features the info lists: Matgate 0.68 says "unattended".</summary>
    public static IReadOnlyList<string> UnattendedFeatures { get; } = [DeskApi.FeatureScreen, DeskApi.FeatureUnattended];

    public List<DeskGroupEntry> Groups { get; set; } = [];

    public List<DeviceEntry> Devices { get; } = [];

    public List<DeviceRequest> DeviceRequests { get; } = [];

    /// <summary>The ids of the devices that were taken away (DELETE).</summary>
    public List<string> RemovedDevices { get; } = [];

    /// <summary>When set, registering a device is refused with this status and error word.</summary>
    public (HttpStatusCode Status, string Error)? DeviceRefusal { get; set; }

    /// <summary>A registered device shows as online at once (the agent attached itself) - what a working agent does.</summary>
    public bool DevicesComeOnline { get; set; } = true;

    /// <summary>The next Desk-ID the server gives.</summary>
    public string NextDeskId { get; set; } = "246813579";

    /// <summary>Set: removing a device fails as if the server were unreachable.</summary>
    public bool RemoveUnreachable { get; set; }

    public string LastAgentToken { get; private set; } = "";

    public List<DeskSessionEntry> Sessions { get; set; } =
    [
        new("482915307", "MUELLER-PC", "windows", "quick", DateTimeOffset.UtcNow.AddMinutes(-2), "K7Q2", false),
        new("731640258", "Kasse Hamburg", "windows", "device", DateTimeOffset.UtcNow.AddHours(-5), null, false),
        new("905312674", "MacBook Anna", "macos", "quick", DateTimeOffset.UtcNow.AddMinutes(-18), null, true),
    ];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unreachable)
        {
            throw new HttpRequestException("no route to host");
        }

        var path = request.RequestUri!.AbsolutePath;
        if (path == DeskApi.InfoPath)
        {
            if (InfoDelay > TimeSpan.Zero)
            {
                await Task.Delay(InfoDelay, cancellationToken);
            }

            if (InfoText is { } text)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/html") };
            }

            return Info is { } info ? Json(info) : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (path == "/app/api/token")
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            var verifier = body.GetProperty("codeVerifier").GetString()!;
            var computed = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (body.GetProperty("code").GetString() != Code || computed != Challenge || !body.GetProperty("redirectUri").GetString()!.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            return Json(new { token = Token, deviceId = DeviceId, user = new { userName = "anna", displayName = "Anna Schmidt" } });
        }

        // The program of an invitation is open to whoever has the code (no token): renamed for the server, as Matgate does.
        if (path.StartsWith("/desk/quick/", StringComparison.Ordinal))
        {
            Downloads.Add(path);
            Downloads.Add("Authorization: " + request.Headers.Authorization);
            if (QuickDeskStatus != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(QuickDeskStatus);
            }

            var file = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(QuickDeskFile) };
            file.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = QuickDeskFileName };
            return file;
        }

        Authorizations.Add(request.Headers.Authorization?.ToString());
        if (request.Headers.Authorization?.Parameter != Token || !TokenValid)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (path.StartsWith(DeskApi.DevicesPath + "/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
        {
            if (RemoveUnreachable)
            {
                throw new HttpRequestException("no route to host");
            }

            var id = path[(DeskApi.DevicesPath.Length + 1)..];
            RemovedDevices.Add(id);
            return Devices.RemoveAll(entry => entry.DeskId == id) > 0 ? new HttpResponseMessage(HttpStatusCode.NoContent) : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        switch (path)
        {
            case DeskApi.SessionsPath:
                return Json(Sessions);
            case DeskApi.InvitesPath:
                var invite = await request.Content!.ReadFromJsonAsync<InviteRequest>(DeskApi.Json, cancellationToken);
                Invites.Add(invite);
                if (InviteError is not null)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = InviteError }) };
                }

                return Json(new InviteResponse("K7Q2", invite?.Note, DateTimeOffset.UtcNow.AddDays(7), new Dictionary<string, string>
                {
                    ["windows"] = "/desk/quick/K7Q2/windows",
                    ["macos"] = "/desk/quick/K7Q2/macos",
                    ["macos-x64"] = "/desk/quick/K7Q2/macos-x64",
                }));
            case DeskApi.GroupsPath:
                return Json(Groups);
            case DeskApi.DevicesPath when request.Method == HttpMethod.Get:
                return Json(Devices);
            case DeskApi.DevicesPath:
                var device = (await request.Content!.ReadFromJsonAsync<DeviceRequest>(DeskApi.Json, cancellationToken))!;
                DeviceRequests.Add(device);
                if (DeviceRefusal is { } refusal)
                {
                    return new HttpResponseMessage(refusal.Status) { Content = JsonContent.Create(new { error = refusal.Error }) };
                }

                if (device.GroupId is { } groupId && Groups.All(group => group.Id != groupId))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "unknown_group" }) };
                }

                var group = Groups.FirstOrDefault(candidate => candidate.Id == device.GroupId);
                var deskId = device.ReplaceDeskId ?? NextDeskId;
                Devices.RemoveAll(entry => entry.DeskId == deskId);
                Devices.Add(new DeviceEntry(deskId, device.Name!, device.Os ?? "", DevicesComeOnline, group is null ? DeviceAssignment.User : DeviceAssignment.Group, group?.Name, device.InstallId));
                LastAgentToken = "agent-token-" + Guid.NewGuid().ToString("N");
                return Json(new DeviceResponse(deskId, LastAgentToken, device.Name!, group is null ? DeviceAssignment.User : DeviceAssignment.Group, group?.Name));
            case "/app/api/logout":
                LogoutCalls++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: DeskApi.Json) };
}

/// <summary>
/// The server end of the screen socket (<c>/app/api/desk/&lt;id&gt;/screen</c>): <see cref="Install"/> makes ThixDesk's connection a WebSocket
/// pair whose other end the test drives - hello, auth, accepted, ready, tiles - exactly as Matgate's DeskRelay passes the host's messages on.
/// </summary>
internal sealed class FakeDeskScreenServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource<WebSocket> _far = new();

    /// <summary>The address ThixDesk opened.</summary>
    public Uri? Asked { get; private set; }

    public string? Token { get; private set; }

    /// <summary>When set, ThixDesk's connect fails as if the server answered with this status.</summary>
    public HttpStatusCode? Refuse { get; set; }

    public static FakeDeskScreenServer Install()
    {
        var server = new FakeDeskScreenServer();
        server._listener.Start();
        ServerSocket.ConnectForTests = server.ConnectAsync;
        return server;
    }

    /// <summary>The server's end of the socket, once ThixDesk connected.</summary>
    public Task<WebSocket> Far => _far.Task.WaitAsync(TimeSpan.FromSeconds(10));

    private async Task<WebSocket> ConnectAsync(Uri uri, string token, CancellationToken cancellationToken)
    {
        Asked = uri;
        Token = token;
        if (Refuse is { } status)
        {
            throw new ServerSocketException(status, "refused");
        }

        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port, cancellationToken);
        var far = await _listener.AcceptTcpClientAsync(cancellationToken);
        _far.TrySetResult(WebSocket.CreateFromStream(far.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero));
        return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
    }

    public static Task Send(WebSocket socket, string op, JsonObject data, byte[]? payload = null) =>
        socket.SendAsync(DeskWire.Encode(op, data, payload), WebSocketMessageType.Binary, true, CancellationToken.None);

    public static async Task<(string Op, JsonObject Data)> Receive(WebSocket socket)
    {
        var (op, data, _) = await ReceiveWithPayload(socket);
        return (op, data);
    }

    /// <summary>The next message with its bytes (a piece of a file is bigger than one read).</summary>
    public static async Task<(string Op, JsonObject Data, byte[] Payload)> ReceiveWithPayload(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        var (op, data, payload) = DeskWire.Decode(message.GetBuffer().AsMemory(0, (int)message.Length));
        return (op, data, payload.ToArray());
    }

    public void Dispose()
    {
        ServerSocket.ConnectForTests = null;
        _listener.Stop();
    }
}
