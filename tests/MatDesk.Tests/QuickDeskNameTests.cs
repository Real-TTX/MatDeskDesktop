using MatDesk.Core.Business;

namespace MatDesk.Tests;

/// <summary>
/// The address in the name of the QuickDesk file (plan, "QuickDesk mit Adresse im Dateinamen"): written for a server and an invitation, read back also
/// from what a download makes of the name, and refused when it is no code, no https (except this computer), too long or a name without a code.
/// </summary>
public sealed class QuickDeskNameTests
{
    // The example of the plan: {"v":1,"u":"https://desk.rltx.de","i":"K7Q2"}
    private const string PlanCode = "eyJ2IjoxLCJ1IjoiaHR0cHM6Ly9kZXNrLnJsdHguZGUiLCJpIjoiSzdRMiJ9";

    private static QuickDeskName Parse(string fileName)
    {
        Assert.True(QuickDeskName.TryParse(fileName, out var name), $"{fileName} should be read");
        return name!;
    }

    private static string Code(string json) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public void TheExampleOfThePlanIsWrittenAndReadBack()
    {
        Assert.Equal("QuickDesk_" + PlanCode, QuickDeskName.TryEncode(new Uri("https://desk.rltx.de"), "k7q2", null));

        var name = Parse($"QuickDesk_{PlanCode}.exe");
        Assert.Equal(("https://desk.rltx.de/", "K7Q2", null), (name.Server.ToString(), name.Invite, name.Name));
    }

    [Fact]
    public void ANameOfTheSupportAndAPathOfTheServerSurvive()
    {
        var written = QuickDeskName.TryEncode(new Uri("https://example.com/desk/"), "ab12", "Support Schmoldt IT – Ünïcode", ".zip")!;

        var name = Parse(written + ".zip");
        Assert.Equal("https://example.com/desk", name.Server.ToString());
        Assert.Equal("AB12", name.Invite);
        Assert.Equal("Support Schmoldt IT – Ünïcode", name.Name);
    }

    [Fact]
    public void WithoutAnInvitationTheCodeHasNoI()
    {
        var written = QuickDeskName.TryEncode(new Uri("https://desk.example.com"), null, null)!;

        Assert.Null(Parse(written).Invite);
    }

    [Theory]
    [InlineData("QuickDesk_{0}.exe")]
    [InlineData("QuickDesk_{0} (1).exe")]
    [InlineData("QuickDesk_{0}(2).exe")]
    [InlineData("QuickDesk_{0}-1.exe")]
    [InlineData("QuickDesk_{0} - Kopie.exe")]
    [InlineData("QuickDesk_{0} - Copy.exe")]
    [InlineData("QuickDesk_{0} - Kopie (2).exe")]
    [InlineData("QuickDesk_{0} 2.app")]
    [InlineData("QuickDesk_{0} 12.zip")]
    [InlineData("/Users/anna/Downloads/QuickDesk_{0} 2.app/")]
    [InlineData("QuickDesk_{0} (1) (1).exe")]
    [InlineData("quickdesk_{0}.EXE")]
    [InlineData("QUICKDESK_{0}.app")]
    [InlineData("QuickDesk_{0}")]
    [InlineData("QuickDesk_{0}.zip")]
    [InlineData("Neuer Ordner/QuickDesk_{0}.exe")]
    [InlineData("C:\\Users\\Anna\\Downloads\\QuickDesk_{0} (1).exe")]
    [InlineData("/Users/anna/Downloads/QuickDesk_{0}.app/")]
    [InlineData("Re QuickDesk_{0}.exe")]
    public void DownloadsAndCasesAreReadThrough(string pattern)
    {
        var name = Parse(string.Format(pattern, PlanCode));

        Assert.Equal("K7Q2", name.Invite);
        Assert.Equal("desk.rltx.de", name.Server.Host);
    }

    [Fact]
    public void ACodeThatEndsInTheCharactersOfASuffixIsNotCutShort()
    {
        // The JSON of this server ends so that its base64 ends in "-1" or "1": the code as it stands is tried first.
        for (var length = 1; length < 40; length++)
        {
            var server = new Uri("https://" + new string('a', length) + ".example");
            var written = QuickDeskName.TryEncode(server, null, null)!;
            Assert.Equal(server.Host, Parse(written + ".exe").Server.Host);
        }
    }

    [Fact]
    public void ABrokenBase64OrJsonIsNoCode()
    {
        Assert.False(QuickDeskName.TryParse("QuickDesk_!!!!!!!!!!.exe", out _));
        Assert.False(QuickDeskName.TryParse("QuickDesk_eyJ2IjoxLCJ1Ijo.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("not json at all")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("[1,2,3]")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1}")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":2,\"u\":\"https://desk.example.com\"}")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1,\"u\":5}")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1,\"u\":\"not an address\"}")}.exe", out _));
    }

    [Fact]
    public void OnlyHttpsIsTakenExceptOnThisComputer()
    {
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1,\"u\":\"http://desk.example.com\"}")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1,\"u\":\"http://192.168.1.5:7000\"}")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1,\"u\":\"ftp://desk.example.com\"}")}.exe", out _));
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://anna:pw@desk.example.com\"}")}.exe", out _));

        Assert.Equal("localhost", Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"http://localhost:18300\"}")}.exe").Server.Host);
        Assert.Equal("127.0.0.1", Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"http://127.0.0.1:18300\"}")}.exe").Server.Host);
        Assert.Equal(18300, Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"http://localhost:18300\"}")}.exe").Server.Port);
        Assert.Null(QuickDeskName.TryEncode(new Uri("http://desk.example.com"), null, null));
        Assert.NotNull(QuickDeskName.TryEncode(new Uri("http://localhost:18300"), null, null));
    }

    [Fact]
    public void ATooLongNameIsRefusedBothWays()
    {
        var long1 = new Uri("https://" + new string('a', 60) + "." + new string('b', 60) + ".example.com/" + new string('c', 60));
        Assert.Null(QuickDeskName.TryEncode(long1, "K7Q2", "Name"));

        var json = "{\"v\":1,\"u\":\"https://" + new string('a', 150) + ".example.com\"}";
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code(json)}.exe", out _));
    }

    [Fact]
    public void TheNameAsTheServerWroteItIsShorterThan200AndWhatADownloadAddsDoesNotCount()
    {
        var tested = new HashSet<int>();
        for (var pad = 1; pad <= 220; pad++)
        {
            var code = Code("{\"v\":1,\"u\":\"https://desk.example.com/" + new string('p', pad) + "\"}");
            var total = "QuickDesk_".Length + code.Length + ".exe".Length;
            tested.Add(total);
            Assert.Equal(total < 200, QuickDeskName.TryParse($"QuickDesk_{code}.exe", out _));

            // a suffix of a download is no part of the name the server wrote
            Assert.Equal(total < 200, QuickDeskName.TryParse($"QuickDesk_{code} (1).exe", out _));
        }

        // the border itself was tried
        Assert.Contains(tested, total => total is >= 198 and <= 199);
        Assert.Contains(tested, total => total is >= 200 and <= 202);
    }

    [Fact]
    public void WithoutACodeThereIsNothingToRead()
    {
        Assert.False(QuickDeskName.TryParse("QuickDesk.exe", out _));
        Assert.False(QuickDeskName.TryParse("QuickDesk (1).exe", out _));
        Assert.False(QuickDeskName.TryParse("QuickDesk_.exe", out _));
        Assert.False(QuickDeskName.TryParse("Setup.exe", out _));
        Assert.False(QuickDeskName.TryParse("", out _));
        Assert.False(QuickDeskName.TryParse(null, out _));
    }

    [Fact]
    public void TheInvitationAndTheNameAreCleaned()
    {
        var name = Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://desk.example.com\",\"i\":\"k7-q2<>\",\"n\":\"  Büro\\u0007 Nord  \"}")}.exe");

        Assert.Equal("K7Q2", name.Invite);
        Assert.Equal("Büro Nord", name.Name);

        var tooLong = Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://desk.example.com\",\"i\":\"ABCDEFGHIJKLMNOPQRSTUVW\"}")}.exe");
        Assert.Null(tooLong.Invite);
    }

    [Fact]
    public void ANameThatSomebodyElseChoseIsShownWithoutTrickery()
    {
        // right-to-left override, zero-width and line breaks: gone or a blank
        Assert.Equal("Microsoft Support", QuickDeskName.CleanDisplayName("Microsoft Support\u202E"));
        Assert.Equal("ab", QuickDeskName.CleanDisplayName("a\u200Bb"));
        Assert.Equal("Zeile eins Zeile zwei", QuickDeskName.CleanDisplayName("Zeile eins\r\n\r\nZeile\u2028zwei"));
        Assert.Equal("a b", QuickDeskName.CleanDisplayName("  a \t\t b  "));
        Assert.Null(QuickDeskName.CleanDisplayName("\u202E\u200B \n"));
        Assert.Null(QuickDeskName.CleanDisplayName(null));

        // long: cut at 60 (and not in the middle of a character made of two UTF-16 units)
        Assert.Equal(60, QuickDeskName.CleanDisplayName(new string('x', 500))!.Length);
        var emoji = QuickDeskName.CleanDisplayName(new string('x', 59) + "\U0001F600\U0001F600")!;
        Assert.Equal(new string('x', 59), emoji);

        // from a file name as well
        var name = Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://desk.example.com\",\"n\":\"Microsoft Support\u202e\"}")}.exe");
        Assert.Equal("Microsoft Support", name.Name);
    }

    [Theory]
    [InlineData("/Users/anna/Downloads/QuickDesk_abc.app/Contents/MacOS/", "QuickDesk_abc.app")]
    [InlineData("/Users/anna/Downloads/QuickDesk_abc.app/Contents/MacOS", "QuickDesk_abc.app")]
    [InlineData("/private/var/folders/x/AppTranslocation/1234/d/QuickDesk_abc.app/Contents/MacOS/", "QuickDesk_abc.app")]
    [InlineData("/usr/local/bin/", null)]
    [InlineData("", null)]
    public void OnMacTheNameIsThatOfTheAppFolder(string baseDirectory, string? expected)
    {
        Assert.Equal(expected, QuickDeskName.AppFolderName(baseDirectory));
    }

    [Fact]
    public void TheOwnNameOnWindowsIsTheNameOfTheProgramFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal($"QuickDesk_{PlanCode}.exe", QuickDeskName.OwnFileName($@"C:\Users\Anna\Downloads\QuickDesk_{PlanCode}.exe", @"C:\Temp\.net\x\"));
        Assert.Null(QuickDeskName.OwnFileName(null, null));
    }

    [Fact]
    public void Step16_a_name_carries_a_permanent_link_in_l_instead_of_an_invitation()
    {
        // what the server writes for a permanent link (Mat.Desk.Server QuickDeskFiles.Code(..., link: true)): v stays 1, "l" instead of "i"
        var name = Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://desk.example.com\",\"l\":\"k7q2m8px4r\"}")}.exe");
        Assert.Equal("K7Q2M8PX4R", name.Link);
        Assert.Null(name.Invite);
        Assert.Equal("K7Q2M8PX4R", name.Code);

        // written and read back: "l", never "i" beside it
        var encoded = QuickDeskName.TryEncode(new Uri("https://desk.example.com"), "K7Q2", "Muster IT", link: "K7Q2M8PX4R")!;
        var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded[QuickDeskName.Prefix.Length..].Replace('-', '+').Replace('_', '/').PadRight((encoded.Length - QuickDeskName.Prefix.Length + 3) / 4 * 4, '=')));
        Assert.Equal("{\"v\":1,\"u\":\"https://desk.example.com\",\"l\":\"K7Q2M8PX4R\",\"n\":\"Muster IT\"}", json);
        Assert.True(QuickDeskName.TryParse(encoded + ".exe", out var read));
        Assert.Equal(("K7Q2M8PX4R", (string?)null, "Muster IT"), (read!.Link, read.Invite, read.Name));

        // a name with both is taken by its link; a link that is not ten characters is none (the invitation stays)
        var both = Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://desk.example.com\",\"i\":\"K7Q2\",\"l\":\"K7Q2M8PX4R\"}")}.exe");
        Assert.Equal(("K7Q2M8PX4R", (string?)null), (both.Link, both.Invite));
        var shortLink = Parse($"QuickDesk_{Code("{\"v\":1,\"u\":\"https://desk.example.com\",\"i\":\"K7Q2\",\"l\":\"K7Q2M8\"}")}.exe");
        Assert.Equal(((string?)null, "K7Q2"), (shortLink.Link, shortLink.Invite));

        // a later version of the name is not read (v stays 1)
        Assert.False(QuickDeskName.TryParse($"QuickDesk_{Code("{\"v\":2,\"u\":\"https://desk.example.com\",\"l\":\"K7Q2M8PX4R\"}")}.exe", out _));

        // Create: the link wins, an invitation alone stays an invitation
        Assert.Equal(("K7Q2M8PX4R", (string?)null), (QuickDeskName.Create(new Uri("https://desk.example.com"), "K7Q2", null, "k7q2-m8px-4r").Link, QuickDeskName.Create(new Uri("https://desk.example.com"), "K7Q2", null, "k7q2-m8px-4r").Invite));
        Assert.Equal(((string?)null, "K7Q2", "K7Q2"), (QuickDeskName.Create(new Uri("https://desk.example.com"), "K7Q2", null).Link, QuickDeskName.Create(new Uri("https://desk.example.com"), "K7Q2", null).Invite, QuickDeskName.Create(new Uri("https://desk.example.com"), "K7Q2", null).Code));
    }
}
