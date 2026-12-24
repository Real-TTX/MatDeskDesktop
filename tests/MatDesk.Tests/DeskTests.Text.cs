using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// Step 17 C of docs/thixdesk-plan.md in Matgate (Mat.Desk.Server 0.13.0): text between the supporter and the person at a phone that can only be watched. The hello says that this viewer takes texts; one
/// goes only while the other device AND the server say so, never from an anonymous session; every text that comes is answered; what gets no answer did not arrive.
/// </summary>
public sealed partial class DeskTests
{
    private sealed class TextSession(DeskScreen screen, System.Net.WebSockets.WebSocket far, JsonObject hello) : IAsyncDisposable
    {
        public DeskScreen Screen { get; } = screen;

        public System.Net.WebSockets.WebSocket Far { get; } = far;

        public JsonObject Hello { get; } = hello;

        public string Id { get; } = hello["session"]!.GetValue<string>();

        public required ConcurrentQueue<DeskText> Texts { get; init; }

        public required ConcurrentQueue<DeskTextAnswer> Answers { get; init; }

        public ValueTask DisposeAsync() => Screen.DisposeAsync();

        /// <summary>The other device says what it takes; back once the session knows it.</summary>
        public async Task FeaturesAsync(bool text, bool expected)
        {
            // the sound tells that the features were read, also where the text stays off
            await FakeDeskScreenServer.Send(Far, DeskSessionOps.Features, JsonSerializer.SerializeToNode(new DeskSessionFeatures(Id, false, false, true, text ? 1 : 2, 0) { Text = text }, DeskApi.Json)!.AsObject());
            await UntilAsync(() => Screen.Capabilities.MaxFileBytes == (text ? 1 : 2));
            Assert.Equal(expected, Screen.Capabilities.Text);
        }

        /// <summary>The next frame this computer sent that is not about the sound.</summary>
        public async Task<(string Op, JsonObject Data)> ReceiveAsync()
        {
            for (; ; )
            {
                var frame = await FakeDeskScreenServer.Receive(Far);
                if (frame.Op != "screen.audio")
                {
                    return frame;
                }
            }
        }

        public static async Task UntilAsync(Func<bool> condition)
        {
            for (var until = DateTime.UtcNow.AddSeconds(5); !condition(); await Task.Delay(10))
            {
                Assert.True(DateTime.UtcNow < until, "The condition did not come true.");
            }
        }
    }

    private static async Task<TextSession> OpenForTextsAsync(DeskServerAccount account, FakeDeskScreenServer screenServer, Func<DeskTarget, DeskTarget>? shape = null)
    {
        var (callbacks, _, _) = Callbacks(_ => null);
        var (texts, answers) = (new ConcurrentQueue<DeskText>(), new ConcurrentQueue<DeskTextAnswer>());
        var target = TargetOf(account) with { Mode = DeskModes.View, HostViewOnly = true, HostDevice = DeskDevices.Phone };
        var screen = DeskScreen.For(shape is null ? target : shape(target), 0, 0, new RecordingHost(), new DeskScreenCallbacks
        {
            AskPassword = callbacks.AskPassword,
            TextReceived = texts.Enqueue,
            TextAnswered = answers.Enqueue,
        });
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var session = new TextSession(screen, far, (await FakeDeskScreenServer.Receive(far)).Data) { Texts = texts, Answers = answers };
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session.Id, ["passwordRequired"] = false });
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session.Id, ["mode"] = DeskModes.View });
        await FakeDeskScreenServer.Ready(far, 390, 844);
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        return session;
    }

    private static JsonObject TextFrame(string session, string id, string text) => new() { ["session"] = session, ["id"] = id, ["text"] = text };

    [Fact]
    public async Task A_text_goes_to_the_person_at_the_phone_and_its_answer_comes_back()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenForTextsAsync(await SignedInAsync(new FakeDeskServer()), screenServer);
        Assert.True(session.Hello["text"]!.GetValue<bool>(), "the viewer says that it takes texts");

        // before the other device says that it takes one: nothing goes
        Assert.False(session.Screen.SendText("one", "4711"));
        await session.FeaturesAsync(text: true, expected: true);

        Assert.False(session.Screen.SendText("one", " \r\n "), "nothing to read");
        Assert.False(session.Screen.SendText("one", new string('x', DeskTexts.MaxLength + 1)), "too long");
        Assert.False(session.Screen.SendText("no id", "4711"));
        Assert.True(session.Screen.SendText("one", "Zeile 1\r\nZeile\u202E 2\u0007"));
        var (op, sent) = await session.ReceiveAsync();
        Assert.Equal((DeskOps.Text, session.Id, "one", "Zeile 1\nZeile 2"), (op, sent["session"]!.GetValue<string>(), sent["id"]!.GetValue<string>(), sent["text"]!.GetValue<string>()));

        await FakeDeskScreenServer.Send(session.Far, DeskOps.TextState, new() { ["session"] = session.Id, ["id"] = "one", ["state"] = DeskTextStates.Received });
        await TextSession.UntilAsync(() => session.Answers.Count == 1);
        Assert.Equal([new DeskTextAnswer("one", Arrived: true)], session.Answers);

        // turned down, with why
        Assert.True(session.Screen.SendText("two", "noch einer"));
        Assert.Equal(DeskOps.Text, (await session.ReceiveAsync()).Op);
        await FakeDeskScreenServer.Send(session.Far, DeskOps.TextState, new() { ["session"] = session.Id, ["id"] = "two", ["state"] = DeskTextStates.Refused, ["reason"] = DeskTextRefusals.TooMany });
        await TextSession.UntilAsync(() => session.Answers.Count == 2);
        Assert.Equal(new DeskTextAnswer("two", Arrived: false, DeskTextRefusals.TooMany), session.Answers.Last());

        // the other device takes none any more (its person stopped sharing)
        await session.FeaturesAsync(text: false, expected: false);
        Assert.False(session.Screen.SendText("three", "4711"));
    }

    [Fact]
    public async Task A_text_of_the_person_at_the_phone_is_shown_and_answered_every_time()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenForTextsAsync(await SignedInAsync(new FakeDeskServer()), screenServer);

        // what is none is dropped without a word: no id, nothing in it, too long
        await FakeDeskScreenServer.Send(session.Far, DeskOps.Text, TextFrame(session.Id, "a b", "x"));
        await FakeDeskScreenServer.Send(session.Far, DeskOps.Text, TextFrame(session.Id, "empty", "\u202E\n"));
        await FakeDeskScreenServer.Send(session.Far, DeskOps.Text, TextFrame(session.Id, "long", new string('x', DeskTexts.MaxLength + 1)));
        await FakeDeskScreenServer.Send(session.Far, DeskOps.Text, new() { ["session"] = session.Id, ["id"] = 7, ["text"] = "x" });

        // the same text twice (the answer got lost): answered twice, the view knows it by its id
        for (var time = 0; time < 2; time++)
        {
            await FakeDeskScreenServer.Send(session.Far, DeskOps.Text, TextFrame(session.Id, "p-1", "Seriennummer\r\n4711\u0000"));
            var (op, answer) = await session.ReceiveAsync();
            Assert.Equal((DeskOps.TextState, session.Id, "p-1", DeskTextStates.Received),
                (op, answer["session"]!.GetValue<string>(), answer["id"]!.GetValue<string>(), answer["state"]!.GetValue<string>()));
        }

        await TextSession.UntilAsync(() => session.Texts.Count == 2);
        Assert.All(session.Texts, text => Assert.Equal(new DeskText(session.Id, "p-1", "Seriennummer\n4711"), text));
    }

    [Fact]
    public async Task A_text_without_an_answer_did_not_arrive_and_goes_again_with_its_id()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var former = DeskScreen.TextAnswerTime;
        try
        {
            DeskScreen.TextAnswerTime = TimeSpan.FromMilliseconds(150);
            await using var session = await OpenForTextsAsync(await SignedInAsync(new FakeDeskServer()), screenServer);
            await session.FeaturesAsync(text: true, expected: true);
            Assert.True(session.Screen.SendText("one", "4711"));
            await TextSession.UntilAsync(() => session.Answers.Count == 1);
            Assert.Equal(new DeskTextAnswer("one", Arrived: false), session.Answers.Last());

            DeskScreen.TextAnswerTime = TimeSpan.FromMinutes(1);
            Assert.True(session.Screen.SendText("one", "4711"));
            Assert.Equal("one", (await session.ReceiveAsync()).Data["id"]!.GetValue<string>());
            Assert.Equal("one", (await session.ReceiveAsync()).Data["id"]!.GetValue<string>());

            // the session ends while it waits: it did not arrive
            var running = session.Screen.RunAsync(CancellationToken.None);
            await FakeDeskScreenServer.Send(session.Far, "screen.ended", new() { ["message"] = "Beendet." });
            await running.WaitAsync(TimeSpan.FromSeconds(5));
            await TextSession.UntilAsync(() => session.Answers.Count == 2);
            Assert.Equal(new DeskTextAnswer("one", Arrived: false), session.Answers.Last());
        }
        finally
        {
            DeskScreen.TextAnswerTime = former;
        }
    }

    [Theory]
    // the server does not list "text": it passes the device's word on, but would drop the text
    [InlineData(false, true)]
    // a device that says nothing about it (every PC)
    [InlineData(true, false)]
    public async Task An_older_server_and_an_older_device_get_no_text(bool server, bool device)
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk Labor", "0.12.0", true, [.. DeskApi.Features.Where(feature => server || feature != DeskApi.FeatureText)]) };
        await using var session = await OpenForTextsAsync(await SignedInAsync(fake), screenServer);
        await session.FeaturesAsync(device, expected: false);
        Assert.False(session.Screen.SendText("one", "4711"));
    }

    [Fact]
    public async Task An_anonymous_session_has_no_texts()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenForTextsAsync(await SignedInAsync(new FakeDeskServer()), screenServer, target => target with { Anonymous = true });
        Assert.Null(session.Hello["text"]);
        await session.FeaturesAsync(text: true, expected: false);
        Assert.False(session.Screen.SendText("one", "4711"));
        await FakeDeskScreenServer.Send(session.Far, DeskOps.Text, TextFrame(session.Id, "p-1", "4711"));
        await session.FeaturesAsync(text: false, expected: false);
        Assert.Empty(session.Texts);
    }

    [Fact]
    public void The_words_of_the_texts_say_what_to_do()
    {
        Assert.Equal("Nicht angekommen.", DeskTextWords.Failed(null));
        Assert.Equal("Nicht angekommen.", DeskTextWords.Failed("something new"));
        Assert.Equal("Die App dort kennt das noch nicht. Bitte aktualisieren.", DeskTextWords.Failed(DeskTextRefusals.Unsupported));
        Assert.Equal("Zu viele Texte auf einmal. Bitte einen Moment warten.", DeskTextWords.Failed(DeskTextRefusals.TooMany));
        Assert.Equal("", DeskTextWords.TooMuch(DeskTexts.MaxLength));
        Assert.Equal("3 Zeichen zu viel", DeskTextWords.TooMuch(DeskTexts.MaxLength + 3));
    }
}
