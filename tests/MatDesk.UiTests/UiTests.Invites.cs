using System.Net;
using System.Net.Http.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Dialogs;

namespace MatDesk.UiTests;

/// <summary>"Gültige Einladungen" on the start page (feature "invites"): the user's valid invitations with "Links anzeigen" and "Löschen" (after a question).</summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void The_start_page_lists_the_valid_invitations_and_deletes_one_after_asking()
    {
        using var data = new TestData();
        SampleData.Create();
        var invites = new InviteList();
        DeskServers.HandlerForTests = () => new InviteList.Handler(invites) { InnerHandler = new SampleData.Server() };
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Invites.IsVisible && page.Invites.Invites.Count == 2, window);
        Settle(window);
        Save(window, "start-invites");

        var texts = page.Invites.Rows.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.Contains("Frau Müller", texts);
        Assert.Contains("X4P9", page.Invites.Rows.GetVisualDescendants().OfType<SelectableTextBlock>().Select(text => text.Text));

        // "Links anzeigen": the card of that invitation again
        InviteButton(page.Invites, "Links der Einladung X4P9 (Frau Müller) anzeigen").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        WaitFor(() => page.InviteCard is not null, window);
        Assert.Contains("Einladung für Frau Müller", page.InviteCard!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? ""));

        // "Löschen" asks first; no = nothing deleted
        var delete = InviteButton(page.Invites, "Einladung X4P9 (Frau Müller) löschen");
        delete.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        WaitFor(() => ConfirmDialog.Current is not null, window);
        Assert.Contains("Ein PC, der damit schon wartet, bleibt in der Liste.", string.Join('\n', ConfirmDialog.Current!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text)));
        ConfirmDialog.Current!.Answer(false);
        WaitFor(() => ConfirmDialog.Current is null, window);
        Assert.Empty(invites.Deleted);

        delete.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => page.Invites.Invites.Count == 1, window);

        Assert.Equal(["X4P9"], invites.Deleted);
        Assert.Equal("M3TR", page.Invites.Invites[0].Code);
        Assert.Equal("Die Einladung X4P9 ist gelöscht.", page.Message.Text);
        // the card of the deleted invitation is put away
        Assert.Null(page.InviteCard);

        // the last one gone: the list hides
        InviteButton(page.Invites, "Einladung M3TR (Praxis Dr. Klein) löschen").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => !page.Invites.IsVisible, window);
        window.Close();
    }

    private static Button InviteButton(Control within, string name) =>
        within.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);

    /// <summary>The sample server's invitations as a list that DELETE changes.</summary>
    private sealed class InviteList
    {
        public List<InviteResponse> Valid { get; } =
        [
            Make("X4P9", "Frau Müller", 6),
            Make("M3TR", "Praxis Dr. Klein", 2),
        ];

        public List<string> Deleted { get; } = [];

        private static InviteResponse Make(string code, string note, int days) =>
            new(code, note, DateTimeOffset.UtcNow.AddDays(days), new Dictionary<string, string> { ["windows"] = $"/desk/quick/{code}/windows" }) { Created = DateTimeOffset.UtcNow.AddDays(days - 7) };

        public sealed class Handler(InviteList list) : DelegatingHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == DeskApi.InvitesPath && request.Method == HttpMethod.Get)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(list.Valid, options: DeskApi.Json) });
                }

                if (path.StartsWith(DeskApi.InvitesPath + "/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
                {
                    var code = path[(DeskApi.InvitesPath.Length + 1)..];
                    list.Deleted.Add(code);
                    return Task.FromResult(new HttpResponseMessage(list.Valid.RemoveAll(invite => invite.Code == code) > 0 ? HttpStatusCode.NoContent : HttpStatusCode.NotFound));
                }

                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}
