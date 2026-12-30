using System.Text.Json;
using Xunit;

namespace Tfx.Tests;

public class PaneTabRestoreTests
{
    [Fact]
    public void PreservesOrderAndActivePositionIncludingDuplicatePaths()
    {
        var result = PaneTabRestore.Resolve(["a", "b", "a"], 2, "fallback", _ => true);

        Assert.Equal(new[] { "a", "b", "a" }, result.Paths);
        Assert.Equal(2, result.ActiveIndex);
    }

    [Fact]
    public void SkippingUnavailableEarlierTabsKeepsTheOriginalActiveTab()
    {
        var result = PaneTabRestore.Resolve(["missing", "a", "b", "c"], 2, "fallback", path => path != "missing");

        Assert.Equal(new[] { "a", "b", "c" }, result.Paths);
        Assert.Equal(1, result.ActiveIndex);
    }

    [Theory]
    [InlineData(1, 0)] // closer to a
    [InlineData(2, 0)] // equally close: prefer the earlier tab
    [InlineData(3, 1)] // closer to b
    public void MissingActiveTabSelectsClosestSurvivor(int activeIndex, int expectedIndex)
    {
        var result = PaneTabRestore.Resolve(["a", "missing", "missing", "missing", "b"], activeIndex,
            "fallback", path => path != "missing");

        Assert.Equal(new[] { "a", "b" }, result.Paths);
        Assert.Equal(expectedIndex, result.ActiveIndex);
    }

    [Theory]
    [InlineData(int.MinValue, 0)]
    [InlineData(int.MaxValue, 1)]
    public void OutOfRangeActiveIndexIsClamped(int activeIndex, int expectedIndex)
    {
        var result = PaneTabRestore.Resolve(["a", "b"], activeIndex, "fallback", _ => true);

        Assert.Equal(expectedIndex, result.ActiveIndex);
    }

    [Fact]
    public void EmptyOrUnavailablePathsUseOneFallbackTab()
    {
        var empty = PaneTabRestore.Resolve(null, 9, "fallback", _ => false);
        var missing = PaneTabRestore.Resolve(["missing", "", null!], 2, "fallback", path =>
        {
            Assert.Equal("missing", path);
            return false;
        });

        Assert.Equal(new[] { "fallback" }, empty.Paths);
        Assert.Equal(0, empty.ActiveIndex);
        Assert.Equal(new[] { "fallback" }, missing.Paths);
        Assert.Equal(0, missing.ActiveIndex);
    }

    [Fact]
    public void SettingsRoundTripPreservesIndependentTabStateForFourPanes()
    {
        var settings = new AppSettings
        {
            Left = 0, Top = 0,
            LeftTabs = ["a", "b"], LeftActiveTab = 1,
            RightTabs = ["c", "d"], RightActiveTab = 0,
            BottomLeftTabs = ["e", "f", "g"], BottomLeftActiveTab = 2,
            BottomRightTabs = ["h", "i", "j"], BottomRightActiveTab = 1
        };

        var restored = Assert.IsType<AppSettings>(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings)));

        Assert.Equal(settings.LeftTabs, restored.LeftTabs);
        Assert.Equal(settings.LeftActiveTab, restored.LeftActiveTab);
        Assert.Equal(settings.RightTabs, restored.RightTabs);
        Assert.Equal(settings.RightActiveTab, restored.RightActiveTab);
        Assert.Equal(settings.BottomLeftTabs, restored.BottomLeftTabs);
        Assert.Equal(settings.BottomLeftActiveTab, restored.BottomLeftActiveTab);
        Assert.Equal(settings.BottomRightTabs, restored.BottomRightTabs);
        Assert.Equal(settings.BottomRightActiveTab, restored.BottomRightActiveTab);
    }

    [Fact]
    public void OlderSettingsWithoutBottomTabsFallBackToSavedPanePaths()
    {
        var settings = Assert.IsType<AppSettings>(JsonSerializer.Deserialize<AppSettings>("""
            {"BottomLeftPath":"left","BottomRightPath":"right","LeftTabs":[],"RightTabs":[]}
            """));

        var left = PaneTabRestore.Resolve(settings.BottomLeftTabs, settings.BottomLeftActiveTab,
            settings.BottomLeftPath, _ => true);
        var right = PaneTabRestore.Resolve(settings.BottomRightTabs, settings.BottomRightActiveTab,
            settings.BottomRightPath, _ => true);

        Assert.Equal(new[] { "left" }, left.Paths);
        Assert.Equal(0, left.ActiveIndex);
        Assert.Equal(new[] { "right" }, right.Paths);
        Assert.Equal(0, right.ActiveIndex);
    }
}
