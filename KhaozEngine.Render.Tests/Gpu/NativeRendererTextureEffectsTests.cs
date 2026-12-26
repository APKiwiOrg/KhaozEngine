using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed partial class NativeRendererTextureEffectsTests(ITestOutputHelper output)
{
    const int Width = 151, Height = 105;
    const int SheetSide = 128;

    [NativeRendererCandidateTheory]
    [InlineData("mesh atlas and single level")]
    public void MeshMipPoliciesMatchManaged(string sceneName)
    {
        using var gpu = OpenCandidate();
        var pixels = SheetPixels();
        PairedRendererParity.Run(gpu.GpuDevice, sceneName.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = NativeRendererDebugEffectsTests.SetUp(scene, Vector3.Zero, water: false);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            var atlas = scene.LoadTexture(pixels, SheetSide, SheetSide, TextureMipPolicy.AtlasGrid(4, 4));
            var single = scene.LoadTexture(pixels, SheetSide, SheetSide, TextureMipPolicy.None);
            var a = scene.LoadMesh(MeshPrimitives.Box(.85f), atlas);
            var b = scene.LoadMesh(MeshPrimitives.Box(.85f), single);
            return frame =>
            {
                stage(frame, false, false);
                scene.Draw(a, Matrix4x4.CreateTranslation(-1.1f, .6f, .7f), Color.White);
                scene.Draw(b, Matrix4x4.CreateTranslation(1.3f, .55f, .7f), Color.White);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true);
        CheckValidation(gpu.GpuDevice);
    }

    internal static byte[] SheetPixels()
    {
        var pixels = new byte[SheetSide * SheetSide * 4];
        for (int y = 0; y < SheetSide; y++)
            for (int x = 0; x < SheetSide; x++)
            {
                int texel = (y * SheetSide + x) * 4;
                pixels[texel] = (byte)(40 + 55 * (x / 32));
                pixels[texel + 1] = (byte)(40 + 55 * (y / 32));
                pixels[texel + 2] = (x + y) % 2 == 0 ? (byte)45 : (byte)215;
                pixels[texel + 3] = 220;
            }
        return pixels;
    }
}
