using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;

namespace QuickDesk.Business;

/// <summary>
/// Step 16: a QuickDesk of a permanent link (the field <c>l</c> of its file name) registers with <see cref="QuickRequest.Link"/>. Mat.Agent's <c>DeskHost</c> knows only the invitation
/// (<c>DeskHostOptions.Invite</c>), so the link is handed to it as that and this handler moves it into <c>link</c> on the way to <c>POST /api/desk/quick</c> - the request carries
/// <c>"link": "&lt;code&gt;"</c> and no invitation. (The server would take the code in <c>invite</c> as well: it tells the two by their length.) Every other request passes unchanged.
/// </summary>
public sealed class QuickLinkHandler(string link, HttpMessageHandler? inner = null) : DelegatingHandler(inner ?? new SocketsHttpHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath.EndsWith(DeskApi.QuickPath, StringComparison.Ordinal) == true && request.Content is not null)
        {
            var body = await request.Content.ReadFromJsonAsync<QuickRequest>(DeskApi.Json, cancellationToken);
            if (body is not null && string.Equals(body.Invite, link, StringComparison.Ordinal))
            {
                request.Content = JsonContent.Create(body with { Invite = null, Link = link }, options: DeskApi.Json);
            }
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
