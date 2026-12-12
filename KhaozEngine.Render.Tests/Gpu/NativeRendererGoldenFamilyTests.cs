using System;
using System.IO;
using KhaozEngine.Gpu;
using KhaozEngine.Imaging;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class NativeRendererGoldenFamilyTests
{
    [Fact]
    public void ReadOnlyComparisonUsesTheRequestedFamilyEvenDuringABake()
    {
        var directory = Directory.CreateTempSubdirectory("renderer-golden-family-");
        string? backend = Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND");
        string? bake = Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS");
        try
        {
            Environment.SetEnvironmentVariable("KE_GRAPHICS_BACKEND", "vulkan-native");
            Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", "1");
            byte[] black = [0, 0, 0, 255];
            byte[] white = [255, 255, 255, 255];
            string metal = Path.Combine(directory.FullName, "reference.metal-native.txt");
            string vulkan = Path.Combine(directory.FullName, "reference.vulkan-native.txt");
            string blackGrid = GoldenGrid.Serialize(GoldenCompare.Downsample(black, 1, 1),
                GoldenCompare.GridW, GoldenCompare.GridH);
            File.WriteAllText(metal, blackGrid);
            File.WriteAllText(vulkan, GoldenGrid.Serialize(GoldenCompare.Downsample(white, 1, 1),
                GoldenCompare.GridW, GoldenCompare.GridH));

            GoldenCompare.AssertAgainstFamily("reference", black, 1, 1, GpuBackendKind.MetalNative,
                directory.FullName, directory.FullName);
            Assert.Throws<FailException>(() => GoldenCompare.AssertAgainstFamily("reference", white, 1, 1,
                GpuBackendKind.MetalNative, directory.FullName, directory.FullName));
            Assert.Equal(blackGrid, File.ReadAllText(metal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_GRAPHICS_BACKEND", backend);
            Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", bake);
            directory.Delete(recursive: true);
        }
    }
}
