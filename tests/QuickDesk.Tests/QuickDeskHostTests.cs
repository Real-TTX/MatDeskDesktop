using Matgate.Agent.Desk;
using QuickDesk.Business;
using ThixDesk.Core.Business;

namespace QuickDesk.Tests;

/// <summary>
/// QuickDesk's host against a fake server: it registers with the invitation of the file name, shows ID and password, asks the person at the screen before anything
/// and goes through Online - Asking - Watching - Online; a refusal of the server comes out in the person's words.
/// </summary>
public sealed class QuickDeskHostTests
{
    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Not true in time: " + what);
            }

            await Task.Delay(10);
        }
    }

    private static QuickDeskHost HostFor(FakeDeskHostServer server, Func<DeskRequest, Task<bool>> ask, string? invite = "K7Q2", string? name = null) =>
        new(QuickDeskName.Create(server.Address, invite, name), ask, "ANNA-PC", "1.2.3", TimeSpan.FromMilliseconds(20), () => "Abc234");

    [Fact]
    public async Task ItRegistersWithTheInvitationAndShowsTheIdAndThePassword()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var host = HostFor(server, _ => Task.FromResult(false));

        Assert.Equal(QuickDeskPhase.Connecting, host.State.Phase);
        host.Start();
        await server.HostAsync();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        var registration = Assert.Single(server.Registrations);
        var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        Assert.Equal(("ANNA-PC", os, "1.2.3", "K7Q2"), (registration.Name, registration.Os, registration.Version, registration.Invite));
        Assert.Equal("123456789", host.State.DeskId);
        Assert.Equal("Abc234", host.State.Password);
        Assert.True(host.State.Invited);
        host.Stop();
    }

    [Fact]
    public async Task TheServersOwnNameIsLookedUpAndTheAddressStaysNextToIt()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var host = HostFor(server, _ => Task.FromResult(false));
        Assert.Equal("", host.State.ServerName);

        host.Start();
        await Until(() => host.State.ServerName == "Support Schmoldt IT", "the name");

        Assert.Equal($"127.0.0.1:{server.Address.Port}", host.State.ServerAddress);
        host.Stop();
    }

    [Fact]
    public async Task WhatAServerCallsItselfIsCleanedBeforeItIsShown()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.Name = "Microsoft Support\u202E" + new string('x', 400) + "\r\nZweite Zeile";
        var host = HostFor(server, _ => Task.FromResult(false));

        host.Start();
        await Until(() => host.State.ServerName.Length > 0, "the name");

        var shown = host.State.ServerName;
        host.Stop();
        Assert.StartsWith("Microsoft Support", shown);
        Assert.True(shown.Length <= QuickDeskName.MaxNameLength);
        Assert.DoesNotContain('\u202E', shown);
        Assert.DoesNotContain('\n', shown);
        Assert.DoesNotContain('\r', shown);
    }

    [Fact]
    public async Task TheNameOfTheFileIsTakenWithoutAskingTheServer()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var host = HostFor(server, _ => Task.FromResult(false), name: "Büro Nord");

        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        Assert.Equal("Büro Nord", host.State.ServerName);
        host.Stop();
    }

    [Fact]
    public async Task AViewerAsksTheQuestionIsAnsweredYesAndTheSessionEnds()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var question = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        DeskRequest? asked = null;
        var host = HostFor(server, request =>
        {
            asked = request;
            return question.Task;
        });
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        await server.HelloAsync("s1");
        var auth = await server.NextAnswerAsync();
        Assert.Equal("desk.auth", auth!.Op);
        await server.PasswordAsync("s1", "Abc234");
        await Until(() => asked is not null, "the question");

        // The question stands: nobody sees anything yet.
        Assert.Equal(("Max Mustermann", "Support Schmoldt IT"), (asked!.Viewer, asked.Server));
        Assert.Equal(QuickDeskPhase.Asking, host.State.Phase);
        Assert.Equal("Max Mustermann", host.State.Viewer);

        question.SetResult(true);
        Assert.Equal("desk.accepted", (await server.NextAnswerAsync())!.Op);
        await Until(() => host.State.Phase == QuickDeskPhase.Watching, "watching");

        await server.ByeAsync("s1");
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online again");
        Assert.Null(host.State.Viewer);
        host.Stop();
    }

    [Fact]
    public async Task ANoDeclinesAndTheStateGoesBackToOnline()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var host = HostFor(server, _ => Task.FromResult(false));
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        await server.HelloAsync("s1");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s1", "Abc234");

        var answer = await server.NextAnswerAsync();
        Assert.Equal(("desk.denied", "declined"), (answer!.Op, answer.Text("reason")));
        await Until(() => host.State.Phase == QuickDeskPhase.Online && host.State.Viewer is null, "online again");
        host.Stop();
    }

    [Fact]
    public async Task ThePersonIsAskedEvenWhenTheInvitationIsTheSupportersAndNoPasswordIsNeeded()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        DeskRequest? asked = null;
        var host = HostFor(server, request =>
        {
            asked = request;
            return Task.FromResult(true);
        });
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        await server.HelloAsync("s1", inviteOwner: true);

        Assert.Equal("desk.accepted", (await server.NextAnswerAsync())!.Op);
        Assert.True(asked!.Invited);
        await Until(() => host.State.Phase == QuickDeskPhase.Watching, "watching");
        host.Stop();
    }

    [Fact]
    public async Task AWrongPasswordNeverReachesThePerson()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var asked = false;
        var host = HostFor(server, _ =>
        {
            asked = true;
            return Task.FromResult(true);
        });
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        await server.HelloAsync("s1");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s1", "wrong1");

        Assert.Equal("desk.auth", (await server.NextAnswerAsync())!.Op);
        Assert.False(asked);
        Assert.Equal(("Max Mustermann", QuickDeskPhase.Asking), (host.State.Viewer, host.State.Phase));
        host.Stop();
    }

    [Fact]
    public async Task ANewPasswordIsShownAtOnce()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var passwords = new Queue<string>(["Abc234", "Xyz789"]);
        var host = new QuickDeskHost(QuickDeskName.Create(server.Address, null, null), _ => Task.FromResult(false), "ANNA-PC", "1", TimeSpan.FromMilliseconds(20), passwords.Dequeue);
        var changed = 0;
        host.Changed += () => changed++;
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        host.NewPassword();

        Assert.Equal("Xyz789", host.State.Password);
        Assert.True(changed > 0);
        host.Stop();
    }

    [Theory]
    [InlineData("quickdesk_off", "keine QuickDesk-Programme")]
    [InlineData("invite_required", "verlangt eine Einladung")]
    [InlineData("invite_unknown", "unbekannt oder abgelaufen")]
    public async Task ARefusalOfTheServerIsToldInThePersonsWords(string word, string expected)
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.Refuse = word;
        var host = HostFor(server, _ => Task.FromResult(false));

        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Failed, "failed");

        Assert.Contains(expected, host.State.Problem);
        Assert.Null(host.State.DeskId);
        host.Stop();
    }

    [Fact]
    public async Task AServerThatCannotBeReachedIsTriedAgainAndSaysSo()
    {
        var host = new QuickDeskHost(QuickDeskName.Create(new Uri("http://127.0.0.1:1"), null, null), _ => Task.FromResult(false), "ANNA-PC", "1", TimeSpan.FromMilliseconds(20));

        host.Start();
        await Until(() => host.State.Problem is not null, "the problem");

        Assert.Equal(QuickDeskPhase.Connecting, host.State.Phase);
        Assert.Contains("nicht erreichbar", host.State.Problem);
        host.Stop();
    }

    [Fact]
    public void AServerWithoutHttpsIsRefusedWhenTheHostIsMade()
    {
        Assert.Throws<ArgumentException>(() => new QuickDeskHost(new QuickDeskName(new Uri("http://desk.example.com"), null, null), _ => Task.FromResult(false)));
    }
}
