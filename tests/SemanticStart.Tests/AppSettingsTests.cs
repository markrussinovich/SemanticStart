using SemanticStart.App;

namespace SemanticStart.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void StartupCommandQuotesTheExecutableAndMarksTheLaunch()
    {
        Assert.Equal(
            "\"C:\\Program Files\\SemanticStart\\SemanticStart.App.exe\" --startup",
            AppSettingsService.BuildStartupCommand(
                "C:\\Program Files\\SemanticStart\\SemanticStart.App.exe"));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void StartupApprovalReflectsWindowsDisabledState(byte state, bool expected)
    {
        Assert.Equal(expected, AppSettingsService.IsStartupApproved(new byte[] { state, 0, 0, 0 }));
    }

    [Fact]
    public void MissingStartupApprovalMeansEnabled()
    {
        Assert.True(AppSettingsService.IsStartupApproved(null));
    }

    [Theory]
    [InlineData("\"C:\\SemanticStart\\SemanticStart.App.exe\" --startup", 2, true)]
    [InlineData("\"C:\\SemanticStart\\SemanticStart.App.exe\"", 2, true)]
    [InlineData("\"c:\\semanticstart\\semanticstart.app.exe\" --startup", 2, true)]
    [InlineData("\"C:\\SemanticStart\\SemanticStart.App.exe\" --startup", 3, false)]
    [InlineData("\"C:\\Other\\SemanticStart.App.exe\" --startup", 2, false)]
    [InlineData(null, 2, false)]
    public void LegacyMigrationRequiresAnEnabledRegistrationForThisExecutable(string? command, byte approval, bool expected)
    {
        Assert.Equal(expected, AppSettingsService.ShouldMigrateLegacyStartup(
            command, "C:\\SemanticStart\\SemanticStart.App.exe", new byte[] { approval, 0, 0, 0 }));
    }

    [Fact]
    public void LegacyRegistrationWithoutApprovalIsMigrated()
    {
        Assert.True(AppSettingsService.ShouldMigrateLegacyStartup(
            "\"C:\\SemanticStart\\SemanticStart.App.exe\" --startup",
            "C:\\SemanticStart\\SemanticStart.App.exe", null));
    }
}
