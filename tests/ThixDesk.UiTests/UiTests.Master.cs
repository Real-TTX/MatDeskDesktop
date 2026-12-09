using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Pages;

namespace ThixDesk.UiTests;

/// <summary>
/// The built-in master in the UI: in the list without "Entfernen" and marked, its form with the address fixed and no "Entfernen" (renaming works), and a fresh ThixDesk
/// that has only the master: the start page has a server. The master is a stand-in address that <see cref="SampleData.Server"/> answers - no test reaches desk.thixapps.de.
/// </summary>
public sealed partial class UiTests
{
    private const string MasterStandIn = "https://desk.example.net";

    [AvaloniaFact]
    public void The_master_is_listed_without_Entfernen_and_its_form_keeps_the_address()
    {
        using var data = new TestData();
        DeskServers.MasterAddress = MasterStandIn;
        SampleData.Create();
        var window = Open();
        window.ShowSettings(SettingsPage.ServersTab);
        Settle(window);
        var servers = window.SettingsPage.Servers;
        Assert.Equal(3, servers.List.ItemCount);
        var remove = servers.GetVisualDescendants().OfType<Button>().First(button => AutomationText(button) == "Entfernen");

        servers.List.SelectedItem = servers.List.Items.OfType<DeskServerAccount>().Single(DeskServers.IsMaster);
        Settle(window);
        Assert.False(remove.IsVisible);
        Assert.Contains(servers.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Hauptserver");
        Save(window, "servers-master");

        servers.List.SelectedItem = servers.List.Items.OfType<DeskServerAccount>().Single(account => account.Id == SampleData.OfficeServerId);
        Settle(window);
        Assert.True(remove.IsVisible);

        // the master's form: the address cannot be typed over, there is no "Entfernen", the hint says why
        var master = DeskServers.Master()!;
        window.ShowServerForm(master.Id);
        Settle(window);
        var form = window.ServerForm;
        Assert.True(form.UrlBox.IsReadOnly);
        Assert.False(form.Layout.Delete.IsVisible);
        Assert.Contains("Fest eingebaut", form.Layout.Fields.Find(nameof(DeskServerAccount.ServerUrl))!.Hint);
        Save(window, "server-form-master");

        // renaming works as for every account
        form.NameBox.Text = "Hauptserver Thix";
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => window.CurrentPage is SettingsPage, window);
        Assert.Equal(("Hauptserver Thix", MasterStandIn), (DeskServers.Master()!.Name, DeskServers.Master()!.ServerUrl));

        // another account's form is as before
        window.ShowServerForm(SampleData.OfficeServerId);
        Settle(window);
        Assert.False(window.ServerForm.UrlBox.IsReadOnly);
        Assert.True(window.ServerForm.Layout.Delete.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_fresh_ThixDesk_has_the_master_and_the_start_page_a_server()
    {
        using var data = new TestData();
        DeskServers.MasterAddress = MasterStandIn;
        DeskServers.HandlerForTests = () => new SampleData.Server();
        DeskServers.EnsureMaster();
        var window = Open();
        var page = window.StartPage;
        Settle(window);

        Assert.Equal(DeskServers.MasterId, (page.ServerChoice.SelectedItem as DeskServerAccount)?.Id);
        Assert.DoesNotContain("Noch kein Server", page.Computers.HintText, StringComparison.Ordinal);
        Assert.False(page.Computers.SetUpServerButton.IsEffectivelyVisible);
        Save(window, "start-master");
        window.Close();
    }
}
