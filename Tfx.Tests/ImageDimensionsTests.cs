using Xunit;

namespace Tfx.Tests;

public sealed class ImageDimensionsTests
{
    [Fact]
    public void PixelCountCanExceedInt32()
    {
        var dimensions = new ImageDimensions(100_000, 50_000);
        Assert.Equal(5_000_000_000L, dimensions.PixelCount);
        Assert.Equal("100000 × 50000", dimensions.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnknownDimensionsAreAlwaysLast(bool descending)
    {
        Assert.True(ImageDimensions.ComparePixelCounts(100, null, descending) < 0);
        Assert.True(ImageDimensions.ComparePixelCounts(null, 100, descending) > 0);
        Assert.Equal(0, ImageDimensions.ComparePixelCounts(null, null, descending));
    }

    [Fact]
    public void SortUsesAreaRatherThanWidthOrHeight()
    {
        var wide = new ImageDimensions(1200, 100);
        var tall = new ImageDimensions(500, 500);
        Assert.True(ImageDimensions.ComparePixelCounts(wide.PixelCount, tall.PixelCount, false) < 0);
        Assert.True(ImageDimensions.ComparePixelCounts(wide.PixelCount, tall.PixelCount, true) > 0);
    }
}
