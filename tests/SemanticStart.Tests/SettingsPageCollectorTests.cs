using SemanticStart.Core.Collectors;
using SemanticStart.Core.Model;
using SemanticStart.Core.Synthesis;

namespace SemanticStart.Tests;

public sealed class SettingsPageCollectorTests
{
    [Theory]
    [InlineData(17763, false, false)]
    [InlineData(19041, true, false)]
    [InlineData(22000, true, true)]
    public async Task PilotOmitsDeepLinksThatAreUnavailableOnOlderBuilds(
        int build, bool hasOptionalUpdates, bool hasDefaultMicrophone)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var page in new SettingsPageCollector(build).CollectAsync())
            targets.Add(page.LaunchTarget);

        Assert.Equal(hasOptionalUpdates, targets.Contains("ms-settings:windowsupdate-optionalupdates"));
        Assert.Equal(hasDefaultMicrophone, targets.Contains("ms-settings:sound-defaultinputproperties"));
        Assert.Contains("ms-settings:sound", targets);
        Assert.Contains("ms-settings:display-advancedgraphics", targets);
        Assert.Contains("ms-settings:workplace", targets);
        Assert.Contains("ms-settings:personalization-start-places", targets);
    }

    [Fact]
    public async Task PilotTasksAreSearchableWithoutOnlineEnrichment()
    {
        var entities = new List<Entity>();
        await foreach (var page in new SettingsPageCollector(22000).CollectAsync())
            entities.Add(page);

        var startFolders = Assert.Single(entities, page => page.LaunchTarget == "ms-settings:personalization-start-places");
        var profile = await new HeuristicProfileSynthesizer().SynthesizeAsync(startFolders, []);

        Assert.Equal(LaunchKind.Uri, startFolders.LaunchKind);
        Assert.Contains("pin folders to Start", profile.Tasks, StringComparer.OrdinalIgnoreCase);
    }
}
