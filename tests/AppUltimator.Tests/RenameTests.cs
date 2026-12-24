using AppUltimator.Core.Infrastructure;

namespace AppUltimator.Tests;

/// <summary>Version 1.0.0 was called App Updater; its settings must survive the new name.</summary>
public sealed class RenameTests
{
    [Fact]
    public void Settings_from_the_old_name_are_found_on_linux()
    {
        var home = AppPathLayout.Resolve(false, _ => null, null, "/home/a", "/tmp", "a");
        Assert.Equal(("/home/a/.config/AppUltimator/settings.json", "/home/a/.config/AppUpdater/settings.json"), (home.SettingsFile, home.LegacySettingsFile));
        var xdg = AppPathLayout.Resolve(false, v => v == "XDG_CONFIG_HOME" ? "/cfg" : null, null, "/home/a", "/tmp", "a");
        Assert.Equal("/cfg/AppUpdater/settings.json", xdg.LegacySettingsFile);
    }

    [Fact]
    public void Old_settings_are_copied_once()
    {
        var folder = Directory.CreateTempSubdirectory("app-ultimator-test").FullName;
        try
        {
            var (current, old) = (Path.Combine(folder, "new.json"), Path.Combine(folder, "old.json"));
            File.WriteAllText(old, "1");
            Assert.Equal(current, AppPaths.MigrateSettings(current, old));
            File.WriteAllText(old, "2");
            AppPaths.MigrateSettings(current, old);
            Assert.Equal("1", File.ReadAllText(current));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
