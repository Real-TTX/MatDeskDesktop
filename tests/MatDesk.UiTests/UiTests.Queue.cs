using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Dialogs;

namespace MatDesk.UiTests;

/// <summary>
/// Step 16 D (docs/thixdesk-plan.md, "MatDesk-App (Betrachter)"): "Wartet jetzt" says who of the organisation took a waiting customer ("übernommen von …"); a QuickDesk invitation asks for the design where the organisation has several
/// (GET /app/api/desk/designs, the default preselected), sends none otherwise (the server takes the default) and links to the organisation's pages in the browser.
/// </summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void Wartet_jetzt_says_who_of_the_organisation_took_a_waiting_customer()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);
        Settle(window);

        var pills = window.GetVisualDescendants().OfType<StatePill>().Select(pill => pill.Text).ToList();
        Assert.Contains("übernommen von Jonas Weber", pills);
        var taken = window.GetVisualDescendants().OfType<StatePill>().First(pill => pill.Text == "übernommen von Jonas Weber");
        Assert.Equal("Wird gerade angesehen.", ToolTip.GetTip(taken));
        // the waiting customer nobody took: no mark, connectable
        Assert.DoesNotContain(pills, text => text.StartsWith("übernommen von", StringComparison.Ordinal) && !text.EndsWith("Jonas Weber", StringComparison.Ordinal));
        Save(window, "start-queue-taken");
        window.Close();
    }

    [Fact]
    public void The_name_of_who_took_a_host_is_cleaned_and_says_what_they_do()
    {
        var entry = new DeskSessionEntry("905312674", "MacBook Anna", "macos", "quick", DateTimeOffset.UtcNow, null, false);
        Assert.Null(DeskQueueWords.TakenBy(entry));
        Assert.Null(DeskQueueWords.TakenBy(entry with { TakenBy = "‮​ " }));
        Assert.Equal("übernommen von Jonas Weber", DeskQueueWords.TakenBy(entry with { TakenBy = "Jonas‮ Weber" }));
        Assert.Equal("Fragt gerade am PC an.", DeskQueueWords.TakenByTip(entry with { TakenBy = "Jonas" }));
        Assert.Equal("Wird gerade gesteuert.", DeskQueueWords.TakenByTip(entry with { Busy = true, ActiveMode = DeskModes.Control }));
        Assert.Equal("https://desk.example.com/", DeskQueueWords.OrganisationAddress("https://desk.example.com"));
    }

    [AvaloniaFact]
    public async Task A_QuickDesk_invitation_on_a_server_with_designs_sends_no_design_and_links_to_the_organisation()
    {
        using var data = new TestData();
        SampleData.Create();
        var recorder = new BrandRecorder();
        DeskServers.HandlerForTests = () => new BrandRecorder.Handler(recorder) { InnerHandler = new SampleData.Server() };
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        try
        {
            var window = Open();
            var page = window.StartPage;
            WaitFor(() => page.Sessions.ItemCount == 2, window);
            await page.MakeInviteAsync("Frau Müller");
            Settle(window);

            // the request: the note, and no design (the server picks the organisation's default)
            var body = Assert.Single(recorder.Invites);
            Assert.Equal("Frau Müller", body["note"]?.GetValue<string>());
            Assert.False(body.ContainsKey("designId"));

            var texts = page.InviteCard!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
            Assert.Contains(DeskQueueWords.DefaultDesign, texts);
            var manage = page.InviteCard!.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Firma verwalten …");
            manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { SampleData.OfficeUrl.TrimEnd('/') + "/" }, opened);
            Save(window, "start-invite-brand");
            window.Close();
        }
        finally
        {
            Ui.OpenExternalForTests = null;
        }
    }

    [AvaloniaFact]
    public async Task Without_designs_on_the_server_the_invitation_card_has_no_link_to_the_organisation()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);
        await page.MakeInviteAsync("Frau Müller");
        Settle(window);

        Assert.DoesNotContain(page.InviteCard!.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Firma verwalten …");
        Assert.DoesNotContain(DeskQueueWords.DefaultDesign, page.InviteCard!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? ""));
        window.Close();
    }

    [AvaloniaFact]
    public void With_several_designs_the_invitation_asks_for_one_with_the_default_preselected_and_sends_it()
    {
        using var data = new TestData();
        SampleData.Create();
        var recorder = new BrandRecorder { Designs = [new("schule", "Schule", false), new("haupt", "Hauptmarke", true)] };
        DeskServers.HandlerForTests = () => new BrandRecorder.Handler(recorder) { InnerHandler = new SampleData.Server() };
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);

        page.QuickDeskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Frau Müller");
        WaitFor(() => ChoiceDialog.Current is not null, window);

        // the default first and preselected
        Assert.Equal(["Hauptmarke (Standard)", "Schule"], ChoiceDialog.Current!.Options);
        Assert.Equal(0, ChoiceDialog.Current.Selected);
        Save(ChoiceDialog.Current, "start-invite-design-choice");
        ChoiceDialog.Current.Answer(1);
        WaitFor(() => page.InviteCard is not null, window);

        Assert.Equal("schule", Assert.Single(recorder.Invites)["designId"]?.GetValue<string>());
        var texts = page.InviteCard!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.Contains("QuickDesk erscheint im Design „Schule“. Designs und Dauer-Links pflegen Sie im Browser.", texts);
        Assert.Contains(page.InviteCard!.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Firma verwalten …");
        window.Close();
    }

    [AvaloniaFact]
    public void A_cancelled_design_choice_makes_no_invitation()
    {
        using var data = new TestData();
        SampleData.Create();
        var recorder = new BrandRecorder { Designs = [new("schule", "Schule", false), new("haupt", "Hauptmarke", true)] };
        DeskServers.HandlerForTests = () => new BrandRecorder.Handler(recorder) { InnerHandler = new SampleData.Server() };
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);

        page.QuickDeskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Frau Müller");
        WaitFor(() => ChoiceDialog.Current is not null, window);
        ChoiceDialog.Current!.Answer(null);
        Settle(window);

        Assert.Empty(recorder.Invites);
        Assert.Null(page.InviteCard);
        window.Close();
    }

    [AvaloniaFact]
    public void With_one_design_nothing_is_asked_and_none_is_sent()
    {
        using var data = new TestData();
        SampleData.Create();
        var recorder = new BrandRecorder { Designs = [new("haupt", "Hauptmarke", true)] };
        DeskServers.HandlerForTests = () => new BrandRecorder.Handler(recorder) { InnerHandler = new SampleData.Server() };
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);

        page.QuickDeskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Frau Müller");
        WaitFor(() => page.InviteCard is not null, window);

        Assert.Null(ChoiceDialog.Current);
        Assert.Equal(1, recorder.DesignRequests);
        Assert.False(Assert.Single(recorder.Invites).ContainsKey("designId"));
        Assert.Contains(DeskQueueWords.DefaultDesign, page.InviteCard!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? ""));
        window.Close();
    }

    [AvaloniaFact]
    public void A_server_that_signed_this_computer_out_says_so_when_the_designs_are_asked_and_makes_no_invitation()
    {
        using var data = new TestData();
        SampleData.Create();
        var recorder = new BrandRecorder { DesignsUnauthorized = true };
        DeskServers.HandlerForTests = () => new BrandRecorder.Handler(recorder) { InnerHandler = new SampleData.Server() };
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);

        page.QuickDeskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Frau Müller");
        WaitFor(() => page.Message.Text?.Contains("nicht mehr angemeldet", StringComparison.Ordinal) == true, window);

        Assert.Empty(recorder.Invites);
        Assert.Null(page.InviteCard);
        Assert.Null(ChoiceDialog.Current);
        window.Close();
    }

    // The sample server that lists "brand", answers the designs and keeps what the invitations asked for.
    private sealed class BrandRecorder
    {
        public List<JsonObject> Invites { get; } = [];

        public List<DeskDesignChoice> Designs { get; init; } = [];

        public bool DesignsUnauthorized { get; init; }

        public int DesignRequests { get; set; }

        public sealed class Handler(BrandRecorder recorder) : DelegatingHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == DeskApi.DesignsPath)
                {
                    recorder.DesignRequests++;
                    return recorder.DesignsUnauthorized || request.Headers.Authorization is null
                        ? new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
                        : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(recorder.Designs, options: DeskApi.Json) };
                }

                if (path == DeskApi.InvitesPath && request.Content is not null)
                {
                    var body = await request.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
                    recorder.Invites.Add(body!);
                    request.Content = JsonContent.Create(body);
                }

                var response = await base.SendAsync(request, cancellationToken);
                if (path == DeskApi.InfoPath)
                {
                    var info = await response.Content.ReadFromJsonAsync<DeskInfo>(DeskApi.Json, cancellationToken);
                    return new HttpResponseMessage(response.StatusCode) { Content = JsonContent.Create(info! with { Features = [.. info.Features, DeskApi.FeatureBrand] }, options: DeskApi.Json) };
                }

                return response;
            }
        }
    }
}
