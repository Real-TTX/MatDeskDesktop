using System.Net;
using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// The sample data of the snapshots and UI tests: two servers (a Matgate this computer is signed in to, a MatDesk it is not) - and the built-in master as the third
/// (<see cref="DeskServers.EnsureMaster"/>; tests leave the master out, so they have two) - and the hosts
/// that wait on the first. <see cref="Server"/> is the stand-in for those servers' addresses - it answers info, sessions and invitations -
/// so every page shows real rows without a network. Only ever written into a data folder of its own (snapshot, tests).
/// </summary>
public static class SampleData
{
    public static readonly Guid OfficeServerId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000031");
    public static readonly Guid LabServerId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000032");
    public static readonly Guid OfficeDeviceId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000033");
    public static readonly Guid CustomersGroupId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000051");
    public static readonly Guid OfficeGroupId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000052");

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
                new DeskFavorite { Id = Guid.Parse("6f1c2a10-0000-4000-8000-000000000043"), ServerId = OfficeServerId, DeskId = "318274650", Name = "Büro-PC Anna", UpdateDate = now },
            ],
            Groups =
            [
                new DeskGroup { Id = CustomersGroupId, Name = "Kunden", Order = 1024, UpdateDate = now },
                new DeskGroup { Id = OfficeGroupId, Name = "Büro", Order = 2048, UpdateDate = now },
            ],
            Computers =
            [
                new DeskComputer { Id = Guid.Parse("6f1c2a10-0000-4000-8000-000000000041"), ServerUrl = OfficeUrl, DeskId = "731640258", GroupId = CustomersGroupId, Note = "Kasse 2 hakt manchmal – ein Neustart hilft.", Mode = DeskModes.Control, LastConnected = now.AddHours(-3), UpdateDate = now },
                new DeskComputer { Id = Guid.Parse("6f1c2a10-0000-4000-8000-000000000042"), ServerUrl = OfficeUrl, DeskId = "260814539", GroupId = CustomersGroupId, Note = "Frau Müller ruft meist vormittags an.", Mode = DeskModes.View, LastConnected = now.AddDays(-2), UpdateDate = now },
                new DeskComputer { Id = Guid.Parse("6f1c2a10-0000-4000-8000-000000000043"), ServerUrl = OfficeUrl, DeskId = "318274650", GroupId = OfficeGroupId, LastConnected = now.AddDays(-9), UpdateDate = now },
            ],
            DefaultServerId = OfficeServerId,
        });

        // the built-in master as the third server, as every MatDesk has it (not when a test left it out); its info comes from the stand-in too
        DeskServers.EnsureMaster();
    }

    /// <summary>The hosts that wait on the first sample server.</summary>
    public static IReadOnlyList<DeskSessionEntry> Sessions()
    {
        var now = Infrastructure.AppClock.UtcNow;
        return
        [
            new DeskSessionEntry(MuellerDeskId, "MUELLER-PC", "windows", "quick", now.AddMinutes(-2), "K7Q2", false) { ViewMode = true },
            new DeskSessionEntry("731640258", "Kasse Hamburg", "windows", "device", now.AddHours(-5), null, false) { ViewMode = true },
            // step 16: a colleague of the organisation has it (the queue shows "übernommen von …")
            new DeskSessionEntry("905312674", "MacBook Anna", "macos", "quick", now.AddMinutes(-18), null, true) { ActiveMode = DeskModes.View, TakenBy = "Jonas Weber" },
        ];
    }


    /// <summary>The devices of the signed-in account on the first sample server: one online, two offline - one of them set up by a supporter through QuickDesk.</summary>
    public static IReadOnlyList<DeviceEntry> Devices()
    {
        var now = Infrastructure.AppClock.UtcNow;
        return
        [
            new DeviceEntry("731640258", "Kasse Hamburg", "windows", true, DeviceAssignment.User, null, "kasse-hh") { Origin = DeviceOrigins.ThixDesk, Created = now.AddDays(-40), LastSeen = now },
            new DeviceEntry("318274650", "Büro-PC Anna", "windows", false, DeviceAssignment.User, null, "buero-anna") { Origin = DeviceOrigins.ThixDesk, Created = now.AddDays(-90), LastSeen = now.AddHours(-3) },
            new DeviceEntry("604918273", "MacBook Frau Müller", "macos", false, DeviceAssignment.User, null, "mac-mueller") { Origin = DeviceOrigins.QuickDesk, Supporter = "Anna Schmidt", Created = now.AddDays(-5), LastSeen = now.AddDays(-1) },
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
                if (DeskServers.MasterAddress is { } master && uri.Host == new Uri(master).Host)
                {
                    return Task.FromResult(Json(new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk", "0.1.12", true, [.. DeskApi.Features, DeskApi.FeatureUnattended, DeskApi.FeatureQuickDeskUnattended, DeskApi.FeatureUsb])
                    {
                        QuickDeskMode = DeskApi.QuickInvite,
                    }));
                }

                var office = uri.Host == new Uri(OfficeUrl).Host;
                return Task.FromResult(Json(new DeskInfo(1, office ? DeskApi.KindMatgate : DeskApi.KindMatDesk, office ? "MatGate Büro" : "MatDesk Labor", office ? "0.72.0" : "0.2.0", true, [.. DeskApi.Features, DeskApi.FeatureUnattended, DeskApi.FeatureQuickDeskUnattended, DeskApi.FeatureUsb])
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

            if (path == DeskApi.DevicesPath)
            {
                return Task.FromResult(Json(Devices()));
            }

            if (path == DeskApi.SessionsPath)
            {
                return Task.FromResult(Json(Sessions()));
            }

            if (path == DeskApi.InvitesPath && request.Method == HttpMethod.Get)
            {
                return Task.FromResult(Json(new[] { SampleInvite("X4P9", "Frau Müller", 6), SampleInvite("M3TR", "Praxis Dr. Klein", 2) }));
            }

            if (path.StartsWith(DeskApi.InvitesPath + "/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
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

        private static InviteResponse SampleInvite(string code, string note, int daysLeft) =>
            new(code, note, Infrastructure.AppClock.UtcNow.AddDays(daysLeft), new Dictionary<string, string>
            {
                ["windows"] = $"/desk/quick/{code}/windows",
                ["macos"] = $"/desk/quick/{code}/macos",
                ["macos-x64"] = $"/desk/quick/{code}/macos-x64",
            })
            {
                Created = Infrastructure.AppClock.UtcNow.AddDays(daysLeft - 7),
            };
    }
}
