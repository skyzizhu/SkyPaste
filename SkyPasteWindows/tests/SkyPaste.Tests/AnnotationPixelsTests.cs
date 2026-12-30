using SkyPaste.Core.Services;
using Xunit;

namespace SkyPaste.Tests;

public class AnnotationPixelsTests
{
    [Fact]
    public void MosaicAveragesPremultipliedChannelsIncludingPartialBlocks()
    {
        byte[] region = [0, 0, 0, 0, 10, 20, 30, 60, 100, 0, 0, 255,
                         0, 0, 0, 0, 10, 20, 30, 60, 0, 0, 0, 255];
        AnnotationPixels.Apply(region, 3, 2, 2, false);
        Assert.Equal(new byte[] { 5, 10, 15, 30, 5, 10, 15, 30, 50, 0, 0, 255,
                                  5, 10, 15, 30, 5, 10, 15, 30, 50, 0, 0, 255 }, region);
    }

    [Theory]
    [InlineData(7, 1)]
    [InlineData(1, 7)]
    [InlineData(7, 7)]
    public void BlurIsSymmetricAndPreservesOpaqueEdges(int width, int height)
    {
        var region = new byte[width * height * 4];
        for (int i = 3; i < region.Length; i += 4) region[i] = 255;
        region[width * height / 2 * 4] = 255;
        AnnotationPixels.Apply(region, width, height, 2, true);
        for (int i = 0; i < region.Length; i += 4)
        {
            Assert.Equal(region[i], region[region.Length - i - 4]);
            Assert.Equal(255, region[i + 3]);
        }
        Assert.InRange(region[width * height / 2 * 4], 1, 254);
        Assert.Equal(0, region[0]);
    }
}
