using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;

namespace MatDesk.Tests;

/// <summary>
/// A desk server as far as MatDesk speaks to it over HTTP (Desk-API v1): <c>/app/api/desk/info</c> (anonymous), the sign-in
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

    /// <summary>The invitations that still count (GET /app/api/desk/invites); a new one goes in, DELETE takes one out.</summary>
    public List<InviteResponse> ValidInvites { get; } = [];

    /// <summary>The codes DELETE was asked for.</summary>
    public List<string> DeletedInvites { get; } = [];

    /// <summary>Step 16: the designs the person may give an invitation (GET /app/api/desk/designs).</summary>
    public List<DeskDesignChoice> Designs { get; set; } = [];

    /// <summary>When set, an invitation is refused with 400 and this error (the server's address cannot go into a QuickDesk file).</summary>
    public string? InviteError { get; set; }

    /// <summary>What was asked at /desk/quick/... (the path, then the Authorization header, in turn).</summary>
    public List<string> Downloads { get; } = [];

    public byte[] QuickDeskFile { get; set; } = [.. "MZ"u8.ToArray(), 1, 2, 3, 4];

    public string QuickDeskFileName { get; set; } = "QuickDesk_eyJ2IjoxLCJ1IjoiaHR0cHM6Ly9tYXRnYXRlLnRlc3QiLCJpIjoiSzdRMiJ9.exe";

    public HttpStatusCode QuickDeskStatus { get; set; } = HttpStatusCode.OK;

    // ---- step 13: anonymous sessions (POST /api/desk/anonymous, no token) ----

    /// <summary>What was asked for, with the Authorization header (there must be none).</summary>
    public List<(AnonymousRequest? Request, string? Authorization)> AnonymousRequests { get; } = [];

    /// <summary>When set, an anonymous session is refused with this status and error word (null: no body).</summary>
    public (HttpStatusCode Status, string? Error)? AnonymousRefusal { get; set; }

    /// <summary>The relay node the answer names (the session's socket is <c>&lt;RelayBase&gt;/r/&lt;session&gt;</c>).</summary>
    public string RelayBase { get; set; } = "wss://server1.desk.example.net";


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

        // Step 13: an anonymous session is asked for WITHOUT a token.
        if (path == DeskApi.AnonymousPath && request.Method == HttpMethod.Post)
        {
            var asked = await request.Content!.ReadFromJsonAsync<AnonymousRequest>(DeskApi.Json, cancellationToken);
            AnonymousRequests.Add((asked, request.Headers.Authorization?.ToString()));
            if (AnonymousRefusal is { } refused)
            {
                return new HttpResponseMessage(refused.Status) { Content = refused.Error is null ? new StringContent("") : JsonContent.Create(new { error = refused.Error }) };
            }

            var session = "a" + AnonymousRequests.Count.ToString("x32");
            return Json(new AnonymousResponse(session, $"{RelayBase}/r/{session}", $"ticket-{AnonymousRequests.Count}.sig", DateTimeOffset.UtcNow.AddSeconds(60), 900));
        }

        Authorizations.Add(request.Headers.Authorization?.ToString());
        if (request.Headers.Authorization?.Parameter != Token || !TokenValid)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        if (path.StartsWith(DeskComputerPaths.Computers, StringComparison.Ordinal) || path.StartsWith(DeskComputerPaths.Groups + "/", StringComparison.Ordinal) || path.StartsWith(DeskComputerPaths.Profiles + "/", StringComparison.Ordinal))
        {
            return await ComputersAsync(request, path, cancellationToken);
        }

        if (path.StartsWith(DeskApi.InvitesPath + "/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
        {
            var code = Uri.UnescapeDataString(path[(DeskApi.InvitesPath.Length + 1)..]);
            DeletedInvites.Add(code);
            return ValidInvites.RemoveAll(known => string.Equals(known.Code, code, StringComparison.OrdinalIgnoreCase)) > 0 ? new HttpResponseMessage(HttpStatusCode.NoContent) : new HttpResponseMessage(HttpStatusCode.NotFound);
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
            case DeskApi.DesignsPath:
                return Json(Designs);
            case DeskApi.SessionsPath:
                return Json(Sessions);
            case DeskApi.InvitesPath when request.Method == HttpMethod.Get:
                return Json(ValidInvites);
            case DeskApi.InvitesPath:
                var invite = await request.Content!.ReadFromJsonAsync<InviteRequest>(DeskApi.Json, cancellationToken);
                Invites.Add(invite);
                if (InviteError is not null)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = InviteError }) };
                }

                var made = new InviteResponse("K7Q2", invite?.Note, DateTimeOffset.UtcNow.AddDays(7), new Dictionary<string, string>
                {
                    ["windows"] = "/desk/quick/K7Q2/windows",
                    ["macos"] = "/desk/quick/K7Q2/macos",
                    ["macos-x64"] = "/desk/quick/K7Q2/macos-x64",
                }) { Created = DateTimeOffset.UtcNow };
                ValidInvites.RemoveAll(known => known.Code == made.Code);
                ValidInvites.Insert(0, made);
                return Json(made);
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

    // ---- step 14 A: the saved computers of the account (DeskComputerPaths), as Mat.Desk.Server's DeskComputerBook keeps them ----

    /// <summary>Features of a server that keeps the saved computers.</summary>
    public static IReadOnlyList<string> ComputersFeatures { get; } = [.. DeskApi.Features, DeskApi.FeatureUnattended, DeskApi.FeatureComputers];

    /// <summary>The account's list on the server.</summary>
    public DeskComputerList ComputerList { get; set; } = new([], [], []);

    /// <summary>What came to <c>POST …/computers/import</c>.</summary>
    public List<DeskComputerImport> Imports { get; } = [];

    /// <summary>Every call of the saved computers: "GET /app/api/desk/computers", "PUT /app/api/desk/computers/{id}", …</summary>
    public List<string> ComputerCalls { get; } = [];

    /// <summary>The bodies of <c>PUT …/computers/{id}</c> as they came.</summary>
    public List<DeskSavedComputer> PutComputers { get; } = [];

    /// <summary>Refuse every change of the list (status and error word).</summary>
    public (HttpStatusCode Status, string Error)? ComputerRefusal { get; set; }

    /// <summary>The list cannot be reached (the rest of the server can).</summary>
    public bool ComputersUnreachable { get; set; }

    private async Task<HttpResponseMessage> ComputersAsync(HttpRequestMessage request, string path, CancellationToken cancellationToken)
    {
        ComputerCalls.Add($"{request.Method} {path}");
        if (ComputersUnreachable)
        {
            throw new HttpRequestException("no route to host");
        }

        if (request.Method != HttpMethod.Get && ComputerRefusal is { } refusal)
        {
            return Error(refusal.Status, refusal.Error);
        }

        var now = DateTimeOffset.UtcNow;
        var list = ComputerList;
        if (path == DeskComputerPaths.Computers && request.Method == HttpMethod.Get)
        {
            return Json(list);
        }

        if (path == DeskComputerPaths.Import && request.Method == HttpMethod.Post)
        {
            var import = (await request.Content!.ReadFromJsonAsync<DeskComputerImport>(DeskApi.Json, cancellationToken))!;
            Imports.Add(import);
            var groups = list.Groups.ToList();
            var map = new Dictionary<Guid, Guid>();
            foreach (var group in import.Groups)
            {
                if (groups.FirstOrDefault(item => string.Equals(item.Name, group.Name, StringComparison.OrdinalIgnoreCase)) is { } same)
                {
                    map[group.Id] = same.Id;
                    continue;
                }

                groups.Add(group with { Updated = now });
                map[group.Id] = group.Id;
            }

            var computers = list.Computers.ToList();
            foreach (var computer in import.Computers.Where(computer => computers.All(item => item.DeskId != computer.DeskId && item.Id != computer.Id)))
            {
                computers.Add(computer with { GroupId = computer.GroupId is { } g && map.TryGetValue(g, out var mapped) ? mapped : null, Updated = now });
            }

            ComputerList = new DeskComputerList(computers, groups, list.Profiles);
            return Json(ComputerList);
        }

        var (collection, id) = (path[..path.LastIndexOf('/')], Guid.TryParse(path[(path.LastIndexOf('/') + 1)..], out var parsed) ? parsed : Guid.Empty);
        if (collection == DeskComputerPaths.Computers)
        {
            if (request.Method == HttpMethod.Delete)
            {
                if (list.Computers.All(item => item.Id != id))
                {
                    return Error(HttpStatusCode.NotFound, "unknown_computer");
                }

                ComputerList = list with { Computers = [.. list.Computers.Where(item => item.Id != id)] };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var body = (await request.Content!.ReadFromJsonAsync<DeskSavedComputer>(DeskApi.Json, cancellationToken))!;
            PutComputers.Add(body);
            if (body.GroupId is { } groupId && list.Groups.All(group => group.Id != groupId))
            {
                return Error(HttpStatusCode.NotFound, "unknown_group");
            }

            if (body.ProfileId is { } profileId && list.Profiles.All(profile => profile.Id != profileId))
            {
                return Error(HttpStatusCode.NotFound, "unknown_profile");
            }

            if (body.Settings?.Problem() is not null)
            {
                return Error(HttpStatusCode.BadRequest, "bad_settings");
            }

            var saved = body with { Id = id, Updated = now };
            ComputerList = list with { Computers = [.. list.Computers.Where(item => item.Id != id), saved] };
            return Json(saved);
        }

        if (collection == DeskComputerPaths.Groups)
        {
            if (request.Method == HttpMethod.Delete)
            {
                ComputerList = list with
                {
                    Groups = [.. list.Groups.Where(item => item.Id != id)],
                    Computers = [.. list.Computers.Select(computer => computer.GroupId == id ? computer with { GroupId = null } : computer)],
                };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var group = (await request.Content!.ReadFromJsonAsync<DeskComputerGroup>(DeskApi.Json, cancellationToken))! with { Id = id, Updated = now };
            ComputerList = list with { Groups = [.. list.Groups.Where(item => item.Id != id), group] };
            return Json(group);
        }

        if (collection == DeskComputerPaths.Profiles)
        {
            if (request.Method == HttpMethod.Delete)
            {
                ComputerList = new DeskComputerList(
                    [.. list.Computers.Select(computer => computer.ProfileId == id ? computer with { ProfileId = null } : computer)],
                    [.. list.Groups.Select(group => group.ProfileId == id ? group with { ProfileId = null } : group)],
                    [.. list.Profiles.Where(item => item.Id != id)]);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var profile = (await request.Content!.ReadFromJsonAsync<DeskProfile>(DeskApi.Json, cancellationToken))! with { Id = id, Updated = now };
            if (profile.Settings?.Problem() is not null)
            {
                return Error(HttpStatusCode.BadRequest, "bad_settings");
            }

            var others = list.Profiles.Where(item => item.Id != id).Select(item => profile.IsDefault && item.IsDefault ? item with { IsDefault = false } : item);
            ComputerList = list with { Profiles = [.. others, profile] };
            return Json(profile);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string error) => new(status) { Content = JsonContent.Create(new { error }) };
}

/// <summary>
/// The server end of the screen socket (<c>/app/api/desk/&lt;id&gt;/screen</c>): <see cref="Install"/> makes MatDesk's connection a WebSocket
/// pair whose other end the test drives - hello, auth, accepted, ready, tiles - exactly as Matgate's DeskRelay passes the host's messages on.
/// </summary>
internal sealed class FakeDeskScreenServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource<WebSocket> _far = new();

    /// <summary>The address MatDesk opened.</summary>
    public Uri? Asked { get; private set; }

    public string? Token { get; private set; }

    /// <summary>Every address MatDesk opened, with its token (null: none - an anonymous session).</summary>
    public List<(Uri Uri, string? Token)> AskedAll { get; } = [];

    /// <summary>When set, MatDesk's connect fails as if the server answered with this status.</summary>
    public HttpStatusCode? Refuse { get; set; }

    public static FakeDeskScreenServer Install()
    {
        var server = new FakeDeskScreenServer();
        server._listener.Start();
        ServerSocket.ConnectForTests = server.ConnectAsync;
        return server;
    }

    /// <summary>The server's end of the socket, once MatDesk connected.</summary>
    public Task<WebSocket> Far => _far.Task.WaitAsync(TimeSpan.FromSeconds(10));

    private async Task<WebSocket> ConnectAsync(Uri uri, string? token, CancellationToken cancellationToken)
    {
        Asked = uri;
        Token = token;
        AskedAll.Add((uri, token));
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

    /// <summary>
    /// The next message with its bytes (a piece of a file is bigger than one read). The mark a viewer says once more after <c>screen.ready</c> (<c>screen.config { selfMark }</c>, step 12) is taken
    /// as the relay takes it and recorded in <see cref="MarksSaid"/> - tests that look at what comes after the picture opened are not about it; <see cref="ReceiveAny"/> sees it.
    /// </summary>
    public static async Task<(string Op, JsonObject Data, byte[] Payload)> ReceiveWithPayload(WebSocket socket)
    {
        while (true)
        {
            var message = await ReceiveAny(socket);
            if (message.Op == "screen.config" && message.Data.Count == 1 && message.Data[ScreenFrames.SelfMark] is JsonValue mark)
            {
                MarksSaid.Enqueue(mark.GetValue<string>());
                continue;
            }

            return message;
        }
    }

    /// <summary>The marks viewers said in <c>screen.config</c> (step 12), in order.</summary>
    public static System.Collections.Concurrent.ConcurrentQueue<string> MarksSaid { get; } = new();

    // ---- step 12: what Mat.Agent 0.7 says about the monitors and a self view -------------------------------------------------------------------------------

    /// <summary>A monitor of the list as the host sends it (index, name, width, height, primary, left, top).</summary>
    public static JsonObject Monitor(int index, int width, int height, bool primary, int left = 0, int top = 0, string? name = null) => new()
    {
        ["index"] = index,
        ["name"] = name ?? $@"\.DISPLAY{index + 1}",
        ["width"] = width,
        ["height"] = height,
        ["primary"] = primary,
        ["left"] = left,
        ["top"] = top,
    };

    public static JsonArray Monitors(params JsonObject[] monitors) => [.. monitors];

    /// <summary><c>screen.ready</c> with the monitor list and the one shown.</summary>
    public static Task Ready(WebSocket socket, int width, int height, int monitor = 0, JsonArray? monitors = null, bool allMonitors = false) =>
        Send(socket, "screen.ready", new() { ["width"] = width, ["height"] = height, ["monitor"] = monitor, ["monitors"] = monitors ?? [], [ScreenFrames.AllMonitorsOffered] = allMonitors });

    /// <summary><c>screen.monitor</c>: the monitor shown now (with the whole list when given), and whether the viewer's window was found on it.</summary>
    public static Task Shown(WebSocket socket, int monitor, int width, int height, JsonArray? monitors = null, bool selfView = false, string? sessionKind = null)
    {
        var data = new JsonObject { ["monitor"] = monitor, ["width"] = width, ["height"] = height, ["monitorWidth"] = width, ["monitorHeight"] = height, [ScreenFrames.SelfView] = selfView, [ScreenFrames.ResolutionHeld] = selfView ? "self" : "" };
        if (monitors is not null)
        {
            data["monitors"] = monitors;
        }

        if (sessionKind is not null)
        {
            data[ScreenFrames.SessionKind] = sessionKind;
        }

        return Send(socket, "screen.monitor", data);
    }

    /// <summary><c>screen.monitor</c> of a host that shows all its monitors in one picture; the video can be smaller than they are.</summary>
    public static Task ShownAll(WebSocket socket, int width, int height, JsonArray monitors, int? videoWidth = null, int? videoHeight = null) =>
        Send(socket, "screen.monitor", new()
        {
            ["monitor"] = ScreenFrames.AllMonitors, ["width"] = width, ["height"] = height, ["monitorWidth"] = width, ["monitorHeight"] = height, ["videoWidth"] = videoWidth ?? width, ["videoHeight"] = videoHeight ?? height,
            ["monitors"] = monitors, [ScreenFrames.AllMonitorsOffered] = true, [ScreenFrames.SelfView] = false,
        });

    /// <summary><c>screen.monitors</c>: the list changed (a monitor came, went, changed).</summary>
    public static Task MonitorsChanged(WebSocket socket, int monitor, JsonArray monitors) =>
        Send(socket, ScreenFrames.MonitorsEvent, new() { ["monitor"] = monitor, ["monitors"] = monitors });

    /// <summary><c>screen.self</c>: the window with the viewer's mark is (or is no longer) on the desktop shown; <paramref name="viewerMonitor"/> = the monitor it is on.</summary>
    public static Task Self(WebSocket socket, bool selfView, int viewerMonitor, int monitor) =>
        Send(socket, ScreenFrames.SelfEvent, new() { [ScreenFrames.SelfView] = selfView, [ScreenFrames.ViewerMonitor] = viewerMonitor, ["monitor"] = monitor });

    /// <summary>The next message whatever it is (also the mark's <c>screen.config</c>).</summary>
    public static async Task<(string Op, JsonObject Data, byte[] Payload)> ReceiveAny(WebSocket socket)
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

/// <summary>
/// The pointer's shape as Mat.Agent sends it (<c>screen.cursor</c>: a PNG, the hotspot as x/y, no <c>format</c>; its PngWriter: 8-bit RGBA, filter "none" on every row). <paramref name="mixedFilters"/>
/// uses the five filters of PNG row after row, as other encoders do - the reader must take them all.
/// </summary>
internal static class CursorShape
{
    public static byte[] Png(byte[] rgba, int width, int height, bool mixedFilters = false)
    {
        var stride = width * 4;
        var raw = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++)
        {
            var filter = mixedFilters ? (byte)(y % 5) : (byte)0;
            raw[y * (stride + 1)] = filter;
            for (var i = 0; i < stride; i++)
            {
                int value = rgba[(y * stride) + i];
                int left = i >= 4 ? rgba[(y * stride) + i - 4] : 0;
                int up = y > 0 ? rgba[((y - 1) * stride) + i] : 0;
                int upLeft = y > 0 && i >= 4 ? rgba[((y - 1) * stride) + i - 4] : 0;
                var predicted = filter switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => 0,
                };
                raw[(y * (stride + 1)) + 1 + i] = (byte)(value - predicted);
            }
        }

        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", packed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    // A shape of known pixels: every pixel differs from its neighbours, so a wrong filter shows.
    public static byte[] Pattern(int width, int height) =>
        [.. Enumerable.Range(0, width * height * 4).Select(i => (byte)((i * 37) + (i / 7)))];

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var (toLeft, toUp, toUpLeft) = (Math.Abs(estimate - left), Math.Abs(estimate - up), Math.Abs(estimate - upLeft));
        return toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft;
    }

    // The CRC is not checked by the reader; it is written as zero.
    private static void Chunk(Stream png, string type, byte[] data)
    {
        var number = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(Encoding.ASCII.GetBytes(type));
        png.Write(data);
        png.Write(new byte[4]);
    }
}
