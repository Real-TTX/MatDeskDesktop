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
/// Step 16 D (docs/thixdesk-plan.md, "MatDesk-App (Betrachter)"): "Wartet jetzt" says who of the organisation took a waiting customer ("übernommen von …"); a QuickDesk invitation on a
/// server that keeps designs sends no design (the server takes the organisation's default - the Desk-API has no list of designs for the app) and links to the organisation's pages in the browser.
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

    // The sample server that lists "brand" and keeps what the invitations asked for.
    private sealed class BrandRecorder
    {
        public List<JsonObject> Invites { get; } = [];

        public sealed class Handler(BrandRecorder recorder) : DelegatingHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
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
