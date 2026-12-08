using System.Net;
using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Business;

/// <summary>
/// The sample data of the snapshots and UI tests: two servers (a Matgate this computer is signed in to, a MatDesk it is not) and the hosts
/// that wait on the first. <see cref="Server"/> is the stand-in for those servers' addresses - it answers info, sessions and invitations -
/// so every page shows real rows without a network. Only ever written into a data folder of its own (snapshot, tests).
/// </summary>
public static class SampleData
{
    public static readonly Guid OfficeServerId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000031");
    public static readonly Guid LabServerId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000032");
    public static readonly Guid OfficeDeviceId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000033");

    public const string OfficeUrl = "https://matgate.example.com";
    public const string LabUrl = "https://desk.example.org";

    /// <summary>The computer of "Frau Müller", which started its QuickDesk with an invitation of this user.</summary>
    public const string MuellerDeskId = "482915307";

    /// <summary>Writes the sample servers (the data folder must be a fresh one) and lets <see cref="DeskServers"/> talk to <see cref="Server"/>.</summary>
    public static void Create()
    {
        DeskServers.HandlerForTests = () => new Server();
        var now = Infrastructure.AppClock.UtcNow;
        SettingsService.UpdateServers(settings => settings with
        {
            Servers =
            [
                new DeskServerAccount
                {
                    Id = OfficeServerId, Name = "Support Büro", ServerUrl = OfficeUrl, Kind = DeskApi.KindMatgate, Version = "0.66.0", QuickDeskMode = DeskApi.QuickOn,
                    LastChecked = now.AddHours(-2), UserName = "anna", DisplayName = "Anna Schmidt", DeviceId = OfficeDeviceId,
                    ProtectedToken = Infrastructure.TokenStore.Save(OfficeServerId.ToString("D"), "mgd_sample", Infrastructure.SecretKind.Server),
                },
                new DeskServerAccount
                {
                    Id = LabServerId, Name = "Support Labor", ServerUrl = LabUrl, Kind = DeskApi.KindMatDesk, Version = "0.1.0", QuickDeskMode = DeskApi.QuickInvite,
                    LastChecked = now.AddDays(-1),
                },
            ],
            Favorites =
            [
                new DeskFavorite { Id = Guid.Parse("6f1c2a10-0000-4000-8000-000000000041"), ServerId = OfficeServerId, DeskId = "731640258", Name = "Kasse Hamburg", UpdateDate = now },
                new DeskFavorite { Id = Guid.Parse("6f1c2a10-0000-4000-8000-000000000042"), ServerId = OfficeServerId, DeskId = "260814539", Name = "Büro Frau Müller", UpdateDate = now },
            ],
            DefaultServerId = OfficeServerId,
        });
    }

    /// <summary>The hosts that wait on the first sample server.</summary>
    public static IReadOnlyList<DeskSessionEntry> Sessions()
    {
        var now = Infrastructure.AppClock.UtcNow;
        return
        [
            new DeskSessionEntry(MuellerDeskId, "MUELLER-PC", "windows", "quick", now.AddMinutes(-2), "K7Q2", false) { ViewMode = true },
            new DeskSessionEntry("731640258", "Kasse Hamburg", "windows", "device", now.AddHours(-5), null, false) { ViewMode = true },
            new DeskSessionEntry("905312674", "MacBook Anna", "macos", "quick", now.AddMinutes(-18), null, true) { ActiveMode = DeskModes.View },
        ];
    }

    /// <summary>The servers of the sample as an HTTP server: <c>/app/api/desk/info</c> of both, sessions and invitations of the signed-in one.</summary>
    public sealed class Server : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            if (path == DeskApi.InfoPath)
            {
                var office = uri.Host == new Uri(OfficeUrl).Host;
                return Task.FromResult(Json(new DeskInfo(1, office ? DeskApi.KindMatgate : DeskApi.KindMatDesk, office ? "Matgate Büro" : "MatDesk Labor", office ? "0.66.0" : "0.1.0", true, DeskApi.Features)
                {
                    QuickDeskMode = office ? DeskApi.QuickOn : DeskApi.QuickInvite,
                }));
            }

            // The program of an invitation, open to whoever has the code: a stand-in file under the name the server would give it.
            if (path.StartsWith("/desk/quick/", StringComparison.Ordinal))
            {
                var file = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("MZ sample"u8.ToArray()) };
                file.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment")
                {
                    FileName = QuickDeskName.TryEncode(new Uri(OfficeUrl), "K7Q2", null) + (path.EndsWith("/windows", StringComparison.Ordinal) ? ".exe" : ".zip"),
                };
                return Task.FromResult(file);
            }

            if (request.Headers.Authorization is null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            if (path == DeskApi.SessionsPath)
            {
                return Task.FromResult(Json(Sessions()));
            }

            if (path == DeskApi.InvitesPath)
            {
                var code = "K7Q2";
                return Task.FromResult(Json(new InviteResponse(code, null, Infrastructure.AppClock.UtcNow.AddDays(7), new Dictionary<string, string>
                {
                    ["windows"] = $"/desk/quick/{code}/windows",
                    ["macos"] = $"/desk/quick/{code}/macos",
                    ["macos-x64"] = $"/desk/quick/{code}/macos-x64",
                })));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: DeskApi.Json) };
    }
}
