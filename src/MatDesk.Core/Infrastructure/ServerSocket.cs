using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using Matgate.Display;

namespace MatDesk.Core.Infrastructure;

/// <summary>The server refused or did not answer the WebSocket; <see cref="Status"/> is its HTTP answer (0: not reachable).</summary>
internal sealed class ServerSocketException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// Opens a WebSocket to a server with the device token, on a TCP connection of its own that is kept: its round trip is what the status of
/// a session shows (<see cref="RoundTripOf"/>).
/// </summary>
internal static class ServerSocket
{
    // The TCP connection under each WebSocket, for its round trip.
    private static readonly ConditionalWeakTable<WebSocket, Socket> Sockets = [];

    /// <summary>Tests connect the WebSocket themselves (uri, token - null for an anonymous session, whose ticket is in the address).</summary>
    internal static Func<Uri, string?, CancellationToken, Task<WebSocket>>? ConnectForTests { get; set; }

    /// <summary>The round trip to the server of a WebSocket opened here, as the TCP stack measures it; null where it cannot be read.</summary>
    public static TimeSpan? RoundTripOf(WebSocket? webSocket) =>
        webSocket is not null && Sockets.TryGetValue(webSocket, out var socket) ? TcpRoundTrip.Of(socket) : null;

    /// <summary>"https://host/path" as "wss://host/path" (http: ws).</summary>
    public static Uri WebSocketAddress(string serverUrl, string path, string query)
    {
        var builder = new UriBuilder(serverUrl.TrimEnd('/') + path) { Query = query };
        builder.Scheme = builder.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        return builder.Uri;
    }

    /// <param name="token">the device token of the account; null = no Authorization header (step 13: an anonymous session, whose ticket is in the address)</param>
    public static async Task<WebSocket> ConnectAsync(Uri uri, string? token, CancellationToken cancellationToken)
    {
        if (ConnectForTests is { } connect)
        {
            return await connect(uri, token, cancellationToken);
        }

        var socket = new ClientWebSocket();
        if (token is not null)
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        }

        socket.Options.SetRequestHeader("User-Agent", Http.UserAgent);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        socket.Options.CollectHttpResponseDetails = true;

        Socket? tcp = null;
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (context, connecting) =>
            {
                var connection = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await connection.ConnectAsync(context.DnsEndPoint, connecting);
                    tcp = connection;
                    return new NetworkStream(connection, ownsSocket: true);
                }
                catch
                {
                    connection.Dispose();
                    throw;
                }
            },
        };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await socket.ConnectAsync(uri, new HttpMessageInvoker(handler), timeout.Token);
            if (tcp is not null)
            {
                Sockets.AddOrUpdate(socket, tcp);
            }

            return socket;
        }
        catch (Exception exception) when (exception is WebSocketException or HttpRequestException or OperationCanceledException)
        {
            var status = socket.HttpStatusCode;
            socket.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"Socket to {uri.Host}{uri.AbsolutePath}: {(int)status} {exception.Message}");
            throw new ServerSocketException(status, exception.Message);
        }
    }
}
