using Avalonia.Headless.XUnit;
using MatDesktop;
using MatDesk.Core.Infrastructure;

namespace MatDesk.UiTests;

/// <summary>
/// The take-over of ThixDesk (LegacyInstallation with MatDesktop's MatLegacyInstall): ThixDesk's names, its data folder moved, a test run never
/// taking anything over, and a secret ThixDesk protected read by MatDesk. Every place is a folder of the test; nothing real is touched.
/// </summary>
public sealed class LegacyInstallationTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public void The_old_names_are_thixdesks()
    {
        Assert.Equal("ThixDesk", LegacyInstallation.Names.OldProduct);
        Assert.Equal("MatDesk", LegacyInstallation.Names.NewProduct);
        Assert.Equal("info.schmoldt.thixdesk", LegacyInstallation.Names.OldBundleId);
        Assert.True(LegacyInstallation.Names.OldProgramFolderOnPath);
    }

    [AvaloniaFact]
    public void ThixDesks_data_folder_becomes_matdesks()
    {
        var places = MatLegacyPlaces.ForTests(LegacyInstallation.Names, Path.Combine(_data.Folder, "legacy"));
        Directory.CreateDirectory(Path.Combine(places.DataDirectory, "libraries", "0f"));
        File.WriteAllText(Path.Combine(places.DataDirectory, "settings.json"), "{}");
        var target = Path.Combine(_data.Folder, "new-data");

        var legacy = new MatLegacyInstall(LegacyInstallation.Names, target, places);
        Assert.Equal(MatLegacyAdoption.Adopted, legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile)));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(target, "settings.json")));
        Assert.True(Directory.Exists(Path.Combine(target, "libraries", "0f")));
    }

    [AvaloniaFact]
    public void A_run_with_its_own_data_folder_takes_nothing_over()
    {
        Assert.True(AppPaths.HasOverride);
        Assert.False(LegacyInstallation.AppliesTo(Path.Combine(_data.Folder, "MatDesk.exe")));
        Assert.True(LegacyInstallation.TakeOver(Path.Combine(_data.Folder, "MatDesk.exe")));
    }

    [AvaloniaFact]
    public void A_secret_thixdesk_protected_is_read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var old = TokenStore.ProtectAsThixDeskForTests("geheim", SecretKind.Cloud);
        Assert.Equal("geheim", TokenStore.UnprotectForTests(old, SecretKind.Cloud));
    }
}
