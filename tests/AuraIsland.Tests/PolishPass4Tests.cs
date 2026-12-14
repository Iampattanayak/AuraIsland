using AuraIsland.Core.Models;
using AuraIsland.Services.Updates;
using Xunit;

namespace AuraIsland.Tests;

public sealed class PolishPass4Tests
{
    [Fact]
    public void ThemeCodeSerializer_RoundTripsAllFiveCuratedPresets()
    {
        Assert.Equal(5, ThemePresets.All.Count);

        foreach (IslandThemeProfile preset in ThemePresets.All)
        {
            string code = ThemeCodeSerializer.Export(preset);
            Assert.StartsWith("aura-theme:", code);

            bool ok = ThemeCodeSerializer.TryImport(code, out IslandThemeProfile? imported, out string? error);
            Assert.True(ok, error);
            Assert.NotNull(imported);
            Assert.Equal(preset.Name, imported.Name);
            Assert.Equal(preset.BackgroundHex, imported.BackgroundHex);
            Assert.Equal(preset.AccentHex, imported.AccentHex);
            Assert.Equal(preset.GlassOpacity, imported.GlassOpacity, precision: 2);
            Assert.Equal(preset.CornerRadiusScale, imported.CornerRadiusScale, precision: 2);
        }

        Assert.False(ThemeCodeSerializer.TryImport("invalid-code", out _, out _));
    }

    [Fact]
    public void UpdateCheckerService_DetectsNewerSemVerReleaseAndPortableExeAsset()
    {
        const string releaseJson = """
            {
              "tag_name": "v1.4.2",
              "draft": false,
              "html_url": "https://github.com/iampattanayak/AuraIsland/releases/tag/v1.4.2",
              "assets": [
                {
                  "name": "AuraIsland-win-x64.exe",
                  "browser_download_url": "https://github.com/iampattanayak/AuraIsland/releases/download/v1.4.2/AuraIsland-win-x64.exe"
                }
              ]
            }
            """;

        bool hasUpdate = UpdateCheckerService.TryEvaluateLatestReleaseJson(
            releaseJson,
            new Version(1, 0, 0),
            out ReleaseUpdateInfo? info);

        Assert.True(hasUpdate);
        Assert.NotNull(info);
        Assert.Equal("v1.4.2", info.TagName);
        Assert.EndsWith(".exe", info.PortableExeUrl);

        // Same or older version should not notify
        Assert.False(UpdateCheckerService.TryEvaluateLatestReleaseJson(
            releaseJson,
            new Version(1, 4, 2),
            out _));
    }
}
