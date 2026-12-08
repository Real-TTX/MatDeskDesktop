using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ThixDesk.Core.Business;
using ThixDesk.Pages;
using ThixDesk.Tests;

namespace ThixDesk.UiTests;

/// <summary>H.264 in the viewer (docs/thixdesk-plan.md, step 9.1): the switch with Cisco's notice, the licence text, the format in the status bar.</summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void The_H264_switch_stands_in_the_sessions_settings_with_Ciscos_notice_and_keeps_the_choice()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        window.ShowSettings(SettingsPage.SessionsTab);
        Settle(window);
        var page = window.SettingsPage;

        Assert.True(page.H264Switch.IsChecked);
        var texts = page.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).Concat(
            page.GetVisualDescendants().OfType<Control>().Select(control => control.GetType().GetProperty("Description")?.GetValue(control) as string));
        Assert.Contains(texts, text => text is not null && text.Contains("OpenH264 Video Codec provided by Cisco Systems, Inc.", StringComparison.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(page.H264StateText.Text));

        page.H264Switch.IsChecked = false;
        Settle(window);
        Assert.False(SettingsService.Get().SessionH264);
        Assert.StartsWith("Aus", page.H264StateText.Text, StringComparison.Ordinal);

        page.H264Switch.IsChecked = true;
        Settle(window);
        Assert.True(SettingsService.Get().SessionH264);
        window.Close();
    }

    [AvaloniaFact]
    public void The_About_page_shows_the_notice_and_Ciscos_licence_text()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowAbout();
        Settle(window);

        var about = (AboutPage)window.CurrentPage!;
        Assert.Equal(H264Codec.Notice, about.CodecNotice.Text);
        Assert.Contains("Cisco provides this program under the terms of the BSD license", about.CodecLicense.Text, StringComparison.Ordinal);
        Assert.Contains("must display the following text", about.CodecLicense.Text, StringComparison.Ordinal);
        window.Close();
    }
}
