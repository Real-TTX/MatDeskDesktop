using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace QuickDesk.Tests;

/// <summary>
/// A desk server for a host, on this computer (Kestrel, a real listener): the answer to <c>/app/api/desk/info</c>, the registration at <c>/api/desk/quick</c> (or a refusal)
/// and the host's socket at <c>/api/desk/attach</c>, on which the test plays the viewer - it sends the handshake events as the server's relay would and reads the
/// host's answers.
/// </summary>
internal sealed class FakeDeskHostServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TaskCompletionSource<WebSocket> _host = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _hostClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<AgentFrame?>? _pending;

    private FakeDeskHostServer(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    public Uri Address { get; }

    /// <summary>Set to refuse the registration with a 403 and this word.</summary>
    public string? Refuse { get; set; }

    public string Name { get; set; } = "Support Schmoldt IT";

    public List<QuickRequest> Registrations { get; } = [];

    /// <summary>The next registrations WITH a PC key are refused with 409 id_in_use (another program of this PC holds the fixed ID); counts down. One without the key gets a random ID, as at the real server.</summary>
    public int IdInUseFor { get; set; }

    /// <summary>The answer says the ID is this PC's fixed one (the host sent a key and the server keeps it).</summary>
    public bool PcId { get; set; }

    /// <summary>QuickDesk mode "invite" (as desk.matcloud.info): a registration without an invitation is refused with 403 invite_required, as Mat.Desk.Server does.</summary>
    public bool InviteOnly { get; set; }

    /// <summary>Step 16: the server lists the feature "brand" (it keeps designs).</summary>
    public bool ListsBrand { get; set; }

    /// <summary>Step 16: the design every code gets (null: 404 for every code).</summary>
    public DeskBrand? Brand { get; set; }

    /// <summary>Step 16: instead of the design, this text is the answer (a broken one).</summary>
    public string? BrandText { get; set; }

    /// <summary>Step 16: how long the server takes to answer the design (a slow server).</summary>
    public TimeSpan BrandDelay { get; set; }

    /// <summary>Step 16: the bytes of the logo at the design's address (null: 404).</summary>
    public byte[]? Logo { get; set; }

    /// <summary>Step 16: the codes the design was asked for, and the logos asked for.</summary>
    public List<string> BrandRequests { get; } = [];

    public List<string> LogoRequests { get; } = [];

    public static async Task<FakeDeskHostServer> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeDeskHostServer? self = null;
        app.UseWebSockets();
        app.MapGet(DeskApi.InfoPath, () => Results.Json(new DeskInfo(1, DeskApi.KindMatgate, self!.Name, "0.66.0", true, self.ListsBrand ? [.. DeskApi.Features, DeskApi.FeatureBrand] : DeskApi.Features), DeskApi.Json));
        app.MapGet(DeskApi.BrandPath, async (HttpContext context) =>
        {
            var code = context.Request.Query["code"].ToString();
            self!.BrandRequests.Add(code);
            if (self.BrandDelay > TimeSpan.Zero)
            {
                await Task.Delay(self.BrandDelay);
            }

            if (self.BrandText is { } text)
            {
                return Results.Text(text, "application/json");
            }

            return self.Brand is { } brand ? Results.Json(brand, DeskApi.Json) : Results.NotFound();
        });
        app.MapGet("/desk/quick/brand/{designId}/{version}", (string designId, string version) =>
        {
            self!.LogoRequests.Add($"{designId}/{version}");
            return self.Logo is { } logo ? Results.Bytes(logo, "image/png") : Results.NotFound();
        });
        app.MapPost(DeskApi.QuickPath, async (HttpContext context) =>
        {
            var request = await context.Request.ReadFromJsonAsync<QuickRequest>(DeskApi.Json);
            self!.Registrations.Add(request!);
            if (self.IdInUseFor > 0 && request!.PcKey is not null)
            {
                self.IdInUseFor--;
                return Results.Json(new { error = QuickErrors.IdInUse }, statusCode: StatusCodes.Status409Conflict);
            }

            if (self.InviteOnly && request!.Invite is null && request.Link is null)
            {
                return Results.Json(new { error = "invite_required" }, statusCode: StatusCodes.Status403Forbidden);
            }

            return self.Refuse is { } word
                ? Results.Json(new { error = word }, statusCode: StatusCodes.Status403Forbidden)
                : Results.Json(new QuickResponse("123456789", "mdq_fake", 120) { PcId = self.PcId && request!.PcKey is not null, KeptDays = self.PcId && request!.PcKey is not null ? 90 : null }, DeskApi.Json);
        });
        app.Map(DeskApi.AttachPath, async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest || context.Request.Headers.Authorization != "Bearer mdq_fake")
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

            self._hostClosed.TrySetResult();
        });
        await app.StartAsync();
        var address = new Uri(app.Urls.First());
        self = new FakeDeskHostServer(app, address);
        return self;
    }

    /// <summary>Waits until the host is connected.</summary>
    public async Task<WebSocket> HostAsync() => await _host.Task.WaitAsync(TimeSpan.FromSeconds(15));

    public async Task SendAsync(string op, JsonObject data)
    {
        var socket = await HostAsync();
        await AgentWire.SendAsync(socket, new AgentFrame { Kind = "evt", Op = op, Data = data }, CancellationToken.None);
    }

    public Task HelloAsync(string session, string viewer = "Max Mustermann", string server = "Support Schmoldt IT", bool inviteOwner = false, string? mode = null)
    {
        var hello = new JsonObject { ["session"] = session, ["viewer"] = viewer, ["server"] = server, ["inviteOwner"] = inviteOwner };
        if (mode is not null)
        {
            hello["mode"] = mode;
        }

        return SendAsync(DeskOps.Hello, hello);
    }

    /// <summary>
    /// Step 13: an anonymous viewer as the server (or a relay node) sends it - the name is always "Anonym", never an invitation of its own, the limit in seconds. A name the viewer would like
    /// (<paramref name="viewer"/>) must never show.
    /// </summary>
    public Task AnonymousHelloAsync(string session, int limit = 900, string viewer = DeskApi.AnonymousViewer, string? mode = null)
    {
        var hello = new JsonObject { ["session"] = session, ["viewer"] = viewer, ["server"] = Name, ["inviteOwner"] = false, ["anonymous"] = true, ["limit"] = limit };
        if (mode is not null)
        {
            hello["mode"] = mode;
        }

        return SendAsync(DeskOps.Hello, hello);
    }

    /// <summary>The first frame of the host on the attach socket: its agent hello (with "deskFeatures"). Call it before anything else is read.</summary>
    public async Task<AgentFrame?> AgentHelloAsync()
    {
        var socket = await HostAsync();
        _pending ??= ReadAsync(socket);
        var frame = await _pending.WaitAsync(TimeSpan.FromSeconds(15));
        _pending = null;
        return frame;
    }

    /// <summary>The next frame of the host whatever it is (screen.ended of the time limit, say). Null when the socket closed.</summary>
    public async Task<AgentFrame?> NextFrameAsync() => await AgentHelloAsync();

    /// <summary>The viewer, who only watches, asks to steer now.</summary>
    public Task RequestControlAsync(string session) => SendAsync(DeskOps.RequestControl, new JsonObject { ["session"] = session });

    public Task PasswordAsync(string session, string password) =>
        SendAsync(DeskOps.Password, new JsonObject { ["session"] = session, ["password"] = password });


    /// <summary>The server passes a supporter's offer of permanent access on to the host (step 11 B): who offers and through which server come from the server.</summary>
    public Task OfferPermanentAsync(string session, string offer, string supporter = "Anna Schmidt", string server = "Support Schmoldt IT") =>
        SendAsync(DeskOps.OfferPermanent, new JsonObject { ["session"] = session, ["offer"] = offer, ["supporter"] = supporter, ["server"] = server });

    /// <summary>The server gives the host the one-time permit after the person's yes.</summary>
    public Task PermitAsync(string session, string offer, string permit, string supporter = "Anna Schmidt", string server = "Support Schmoldt IT") =>
        SendAsync(DeskOps.Permit, new JsonObject { ["session"] = session, ["offer"] = offer, ["permit"] = permit, ["expiresIn"] = 600, ["supporter"] = supporter, ["server"] = server });

    /// <summary>The question is void (the supporter left, the time ran out).</summary>
    public Task CancelPermanentAsync(string session, string offer) =>
        SendAsync(DeskOps.PermanentCancel, new JsonObject { ["session"] = session, ["offer"] = offer });

    public Task ByeAsync(string session) => SendAsync(DeskOps.Bye, new JsonObject { ["session"] = session });

    /// <summary>The next handshake answer of the host (desk.*); other frames are skipped. Null when the socket closed.</summary>
    public async Task<AgentFrame?> NextAnswerAsync()
    {
        var socket = await HostAsync();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            _pending ??= ReadAsync(socket);
            var frame = await _pending.WaitAsync(TimeSpan.FromSeconds(15));
            _pending = null;
            if (frame is null || frame.Op.StartsWith(DeskOps.Prefix, StringComparison.Ordinal))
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
