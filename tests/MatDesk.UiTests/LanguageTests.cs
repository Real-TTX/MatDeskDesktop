using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatDesk.Core.Business;
using MatDesk.Pages;

namespace MatDesk.UiTests;

/// <summary>The tests that switch the language of the process run alone: every other test reads the German texts.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>
/// MatDesk in English (MatDesign docs/LANGUAGES.md, section 6): the start page with the sample data, every tab of the settings, the server form and About show no German text:
/// no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and header of a
/// control, a watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields. Names of the sample (servers, computers,
/// people) are data: <see cref="Allowed"/>.
/// </summary>
[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        App.ApplyLanguage("en");
        DeskSettingsWords.Language = "en";
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        DeskSettingsWords.Language = "de";
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Sitzung|Sitzungen|Steuern|Nur ansehen|Verbinden|Verbindung|Anmelden|Abmelden|Trennen|Einstellungen|Speichern|Zurück|Abbrechen|Kennwort|Einladung|Gerät|Geräte|Freigabe|Datei|Dateien|Ordner|Neu|Strg|Uhr|Bildschirm|Zwischenablage|Gruppe|Computer merken|Meine Computer)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void The_start_page_the_settings_the_server_form_and_about_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        SampleData.Create();
        // every text of the settings is data of the person (servers, computers, groups, notes): the sample's German names stay what they are
        var data = new HashSet<string>(StringComparer.Ordinal);
        Collect(SettingsService.Get(), data, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));
        data.RemoveWhere(text => text.Length < 4);
        // the devices, waiting hosts and notes of invitations the sample server lists are its data too
        data.UnionWith(["MacBook Frau Müller", "Frau Müller", "Praxis Dr. Klein"]);

        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = new MainWindow { Width = 1360, Height = 860 };
        window.ShowFromTray();
        Settle(window);

        void Look(string where)
        {
            Settle(window);
            foreach (var text in TextsOf(window))
            {
                if (!Allowed.Contains(text) && GermanWord().IsMatch(data.OrderByDescending(name => name.Length).Aggregate(text, (rest, name) => rest.Replace(name, "", StringComparison.Ordinal))))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        window.ShowStart();
        for (var until = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < until && window.StartPage.Sessions.ItemCount == 0;)
        {
            Settle(window);
        }

        Look("Start");
        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.SessionsTab, SettingsPage.UsbTab, SettingsPage.ServersTab, SettingsPage.ProfilesTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
        {
            window.ShowSettings(tab);
            Look($"Settings, {tab}");
        }

        window.ShowServerForm(null);
        Look("Server form");
        window.ShowAbout();
        Look("About");

        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    private static void Collect(object? item, HashSet<string> texts, int depth, HashSet<object> seen)
    {
        if (item is null || depth > 6)
        {
            return;
        }

        if (item is string text)
        {
            texts.Add(text);
            return;
        }

        if (item.GetType().IsValueType || !seen.Add(item))
        {
            return;
        }

        if (item is System.Collections.IEnumerable list)
        {
            foreach (var each in list)
            {
                Collect(each, texts, depth + 1, seen);
            }

            return;
        }

        foreach (var property in item.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length == 0 && !property.PropertyType.IsValueType)
            {
                Collect(property.GetValue(item), texts, depth + 1, seen);
            }
        }
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
