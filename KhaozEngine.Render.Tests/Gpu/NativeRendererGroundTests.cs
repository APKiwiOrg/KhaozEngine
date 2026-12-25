using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererGroundTests
{
    [NativeRendererCandidateTheory]
    [InlineData(20, 12, 8, 16)]
    [InlineData(32, 32, 1, 1)]
    public void EveryLevelOfEveryGroundLayerEqualsManaged(int width, int height, int surfaceWidth, int surfaceHeight)
    {
        const int layers = 5;
        var noise = new Random(7);
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Native);
        var material = scene.LoadTileGroundMaterial(width, height,
            [.. Enumerable.Range(0, layers).Select(_ => new TileGroundLayerImage
            {
                AlbedoRgba = Noise(width, height), SurfaceRgba = Noise(surfaceWidth, surfaceHeight), NormalMapped = true,
            })], surfaceWidth, surfaceHeight);

        foreach (var (part, across, down) in new[] { (NativeSceneAssets.GroundPart.Albedo, width, height),
                     (NativeSceneAssets.GroundPart.Surface, surfaceWidth, surfaceHeight) })
        {
            var array = scene.TileGroundArrayForTests(material, part == NativeSceneAssets.GroundPart.Surface);
            var sizes = Enumerable.Range(0, (int)array.MipLevels).Select(level => (Width: Math.Max(1, across >> level), Height: Math.Max(1, down >> level))).ToArray();
            var actual = new byte[layers * sizes.Sum(size => size.Width * size.Height * 4)];
            scene.ReadNativeGround(material, part, actual);
            int at = 0;
            for (uint layer = 0; layer < layers; layer++)
                for (uint level = 0; level < sizes.Length; level++)
                {
                    var expected = GpuReadback.ToRgbaMip(device, array, level, layer, sizes[level].Width, sizes[level].Height);
                    Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan(at, expected.Length)), $"{part} layer {layer} level {level} differs");
                    at += expected.Length;
                }
            Assert.Equal(actual.Length, at);
        }
        CheckValidation(device);

        byte[] Noise(int across, int down)
        {
            var texels = new byte[across * down * 4];
            noise.NextBytes(texels);
            return texels;
        }
    }
}
