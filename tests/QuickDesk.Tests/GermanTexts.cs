using System.Globalization;
using System.Runtime.CompilerServices;

namespace QuickDesk.Tests;

/// <summary>
/// The windows of the tests speak German, on a German computer and on the English runners of CI alike (MatDesign docs/LANGUAGES.md, section 6): the language is applied here and
/// again by App.Initialize when a test app starts, which would otherwise follow the system. <c>QUICKDESK_TEST_SYSTEM_CULTURE=en-US</c> plays an English runner on any computer.
/// </summary>
internal static class GermanTexts
{
    [ModuleInitializer]
    internal static void Pin()
    {
        if (Environment.GetEnvironmentVariable("QUICKDESK_TEST_SYSTEM_CULTURE") is { Length: > 0 } system)
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(system);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(system);
        }

        App.LanguageForTests = "de";
        MatDesktop.MatLanguage.Apply("de");
    }
}
