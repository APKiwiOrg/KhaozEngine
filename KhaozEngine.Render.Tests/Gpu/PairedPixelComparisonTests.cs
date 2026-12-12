using System.IO;
using KhaozEngine.Imaging;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

public sealed class PairedPixelComparisonTests(ITestOutputHelper output)
{
    [Fact]
    public void EqualRgbaFramesHaveNoDifference()
    {
        byte[] rgba = [0, 23, 255, 0, 255, 47, 0, 255];

        var result = PairedPixelComparison.Compare(1, 1, rgba, (byte[])rgba.Clone(), 2, 1);

        Assert.True(result.Passed);
        Assert.Equal(0, result.MaxChannelDifference);
        Assert.Equal(0, result.PixelsAboveOne);
        Assert.Equal(0, result.PixelsAboveBar);
        Assert.Null(result.WorstPixel);
    }

    [Theory]
    [InlineData(333, 3, 2, 0, false)]
    [InlineData(500, 2, 2, 0, true)]
    [InlineData(500, 2, 3, 1, false)]
    public void OneChangedPixelIsLocatedAndJudgedAgainstBothLimits(int width, int height, byte delta,
        int aboveBar, bool passes)
    {
        var managed = new byte[width * height * 4];
        var native = new byte[managed.Length];
        native[^3] = delta;
        native[^1] = delta;

        var result = PairedPixelComparison.Compare(1, 1, managed, native, width, height);

        Assert.Equal(delta, result.MaxChannelDifference);
        Assert.Equal(1, result.PixelsAboveOne);
        Assert.Equal(aboveBar, result.PixelsAboveBar);
        Assert.Equal((width - 1, height - 1), result.WorstPixel);
        Assert.Equal(passes, result.Passed);
    }

    [Fact]
    public void PacketMismatchIsReportedBeforeExaminingTheImages()
    {
        Assert.Throws<EqualException>(() => PairedPixelComparison.Compare(1, 2, [], [], 1, 1));
    }

    [Fact]
    public void PixelFailureWritesFullResolutionEvidence()
    {
        var scratch = Directory.CreateTempSubdirectory("paired-parity-");
        try
        {
            byte[] managed = [11, 16, 18, 255, 2, 13, 21, 255];
            byte[] native = [11, 16, 18, 255, 2, 28, 21, 255];

            Assert.Throws<TrueException>(() => PairedPixelComparison.AssertWithinBar(1, 1,
                managed, native, 2, 1, "scene", "backend", scratch.FullName, output));

            CheckImage("managed", managed);
            CheckImage("native", native);
            CheckImage("diff", [0, 0, 0, 255, 15, 15, 15, 255]);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        void CheckImage(string kind, byte[] expected)
        {
            var image = PngReader.Decode(File.ReadAllBytes(
                Path.Combine(scratch.FullName, $"scene.backend.paired-{kind}.png")));
            Assert.Equal(2, image.Width);
            Assert.Equal(1, image.Height);
            Assert.Equal(expected, image.Bytes);
        }
    }
}
