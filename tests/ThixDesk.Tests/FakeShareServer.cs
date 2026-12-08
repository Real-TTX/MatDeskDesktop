using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ThixDesk.Tests;

/// <summary>
/// A desk server on this computer (Kestrel, a real listener) for the host of "Diesen PC freigeben": the info (with the QuickDesk mode of the test), the registration at
/// <c>/api/desk/quick</c>, the invitations (Bearer token, as a signed-in user), and the host's socket at <c>/api/desk/attach</c>, on which the test plays the viewer: it sends the
/// handshake events as Matgate's relay would and reads the host's answers.
/// </summary>
internal sealed class FakeShareServer : IAsyncDisposable
{
    public const string UserToken = "mgd_share-test";
    public const string HostToken = "mdq_fake-share";

    private readonly WebApplication _app;
    private TaskCompletionSource<WebSocket> _host = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<AgentFrame?>? _pending;

    private FakeShareServer(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    public Uri Address { get; }

    /// <summary>"on", "invite" or "off".</summary>
    public string Mode { get; set; } = DeskApi.QuickOn;

    public List<QuickRequest> Registrations { get; } = [];

    public List<InviteRequest> Invites { get; } = [];

    /// <summary>False: the info answers 503, as a server that is down or not reachable yet.</summary>
    public bool Reachable { get; set; } = true;

    /// <summary>The invitations the server knows; one registered with is refused as "invite_unknown" when it is not in here.</summary>
    public HashSet<string> KnownInvites { get; } = [];

    /// <summary>The next registrations WITH a PC key are refused with 409 id_in_use (another program of this PC holds the fixed ID); counts down. One without the key gets a random ID, as at the real server.</summary>
    public int IdInUseFor { get; set; }

    /// <summary>The answer says the ID is this PC's fixed one (the host sent a key).</summary>
    public bool PcId { get; set; }

    /// <summary>The devices of the signed-in user (GET /app/api/desk/devices): the installed agent of this PC among them.</summary>
    public List<DeviceEntry> Devices { get; } = [];

    public static async Task<FakeShareServer> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeShareServer? self = null;
        app.UseWebSockets();
        app.MapGet(DeskApi.InfoPath, () => !self!.Reachable ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : Results.Json(new DeskInfo(1, DeskApi.KindMatgate, "Büro", "0.68.0", self!.Mode != DeskApi.QuickOff, DeskApi.Features) { QuickDeskMode = self.Mode }, DeskApi.Json));
        app.MapPost(DeskApi.InvitesPath, async (HttpContext context) =>
        {
            if (context.Request.Headers.Authorization != "Bearer " + UserToken)
            {
                return Results.Unauthorized();
            }

            var request = await context.Request.ReadFromJsonAsync<InviteRequest>(DeskApi.Json);
            self!.Invites.Add(request!);
            var code = "K7Q" + (1 + self.Invites.Count);
            self.KnownInvites.Add(code);
            return Results.Json(new InviteResponse(code, request!.Note, DateTimeOffset.UtcNow.AddDays(7), new Dictionary<string, string>()), DeskApi.Json);
        });
        app.MapGet(DeskApi.DevicesPath, (HttpContext context) => context.Request.Headers.Authorization != "Bearer " + UserToken ? Results.Unauthorized() : Results.Json(self!.Devices, DeskApi.Json));
        app.MapPost(DeskApi.QuickPath, async (HttpContext context) =>
        {
            var request = await context.Request.ReadFromJsonAsync<QuickRequest>(DeskApi.Json);
            self!.Registrations.Add(request!);
            if (self.IdInUseFor > 0 && request!.PcKey is not null)
            {
                self.IdInUseFor--;
                return Results.Json(new { error = QuickErrors.IdInUse }, statusCode: StatusCodes.Status409Conflict);
            }

            if (self.Mode == DeskApi.QuickOff)
            {
                return Results.Json(new { error = "quickdesk_off" }, statusCode: StatusCodes.Status403Forbidden);
            }

            if (request!.Invite is { } invite && !self.KnownInvites.Contains(invite))
            {
                return Results.Json(new { error = "invite_unknown" }, statusCode: StatusCodes.Status403Forbidden);
            }

            return self.Mode == DeskApi.QuickInvite && request!.Invite is null
                ? Results.Json(new { error = "invite_required" }, statusCode: StatusCodes.Status403Forbidden)
                : Results.Json(new QuickResponse("123456789", HostToken, 120) { PcId = self.PcId && request!.PcKey is not null, KeptDays = self.PcId && request!.PcKey is not null ? 90 : null }, DeskApi.Json);
        });
        app.Map(DeskApi.AttachPath, async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest || context.Request.Headers.Authorization != "Bearer " + HostToken)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            self!._host.TrySetResult(socket);
            while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
            {
                await Task.Delay(20);
            }
        });
        await app.StartAsync();
        self = new FakeShareServer(app, new Uri(app.Urls.First()));
        return self;
    }

    /// <summary>Waits until the host is connected (again: after <see cref="ForgetHost"/>).</summary>
    public async Task<WebSocket> HostAsync() => await _host.Task.WaitAsync(TimeSpan.FromSeconds(15));

    /// <summary>Whether the host's socket was closed (the host went away).</summary>
    public bool HostClosed => _host.Task.IsCompletedSuccessfully && _host.Task.Result.State is not WebSocketState.Open;

    public void ForgetHost()
    {
        _host = new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = null;
    }

    public async Task SendAsync(string op, JsonObject data)
    {
        var socket = await HostAsync();
        await AgentWire.SendAsync(socket, new AgentFrame { Kind = "evt", Op = op, Data = data }, CancellationToken.None);
    }

    public Task HelloAsync(string session, string viewer = "Max Mustermann", string server = "Büro", bool inviteOwner = false, string? mode = null)
    {
        var hello = new JsonObject { ["session"] = session, ["viewer"] = viewer, ["server"] = server, ["inviteOwner"] = inviteOwner };
        if (mode is not null)
        {
            hello["mode"] = mode;
        }

        return SendAsync(DeskOps.Hello, hello);
    }

    /// <summary>The viewer, who only watches, asks to steer now.</summary>
    public Task RequestControlAsync(string session) => SendAsync(DeskOps.RequestControl, new JsonObject { ["session"] = session });

    public Task PasswordAsync(string session, string password) =>
        SendAsync(DeskOps.Password, new JsonObject { ["session"] = session, ["password"] = password });

    public Task ByeAsync(string session) => SendAsync(DeskOps.Bye, new JsonObject { ["session"] = session });

    /// <summary>The next frame of the host that is a handshake answer (desk.*) or screen.ended; null when the socket closed.</summary>
    public async Task<AgentFrame?> NextAnswerAsync()
    {
        var socket = await HostAsync();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            _pending ??= ReadAsync(socket);
            var frame = await _pending.WaitAsync(TimeSpan.FromSeconds(15));
            _pending = null;
            if (frame is null || frame.Op.StartsWith(DeskOps.Prefix, StringComparison.Ordinal) || frame.Op == "screen.ended")
            {
                return frame;
            }
        }

        throw new TimeoutException("The host gave no answer.");
    }

    private static async Task<AgentFrame?> ReadAsync(WebSocket socket)
    {
        try
        {
            return await AgentWire.ReceiveAsync(socket, CancellationToken.None);
        }
        catch (WebSocketException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await _app.StopAsync(patience.Token);
        }
        catch (OperationCanceledException)
        {
        }

        await _app.DisposeAsync();
    }
}
