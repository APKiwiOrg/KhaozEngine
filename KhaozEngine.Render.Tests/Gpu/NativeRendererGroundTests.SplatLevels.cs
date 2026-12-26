using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeRendererGroundTests
{
    // The layers bring more bytes than their texels need, which managed ignores.
    [NativeRendererCandidateTheory]
    [InlineData(20, 12)]
    public void ASplatLevelIsReadFromTheNativeArrayAndRefusedLikeManaged(int width, int height)
    {
        var noise = new Random(11);
        byte[] Bytes(int count)
        {
            var bytes = new byte[count];
            noise.NextBytes(bytes);
            return bytes;
        }

        List<SplatLayerImage> layers = [.. Enumerable.Range(0, SplatMaterialConfig.LayerCount).Select(_ => new SplatLayerImage
            { AlbedoRgba = Bytes(width * height * 4 + 8), NormalRgba = Bytes(width * height * 4 + 8) })];
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var managed = Open(RendererKind.Managed);
        using var native = Open(RendererKind.Native);
        var (expected, actual) = (managed.LoadSplatMaterial(width, height, layers), native.LoadSplatMaterial(width, height, layers));
        var unsupported = Assert.Throws<NativeRendererException>(() => native.DebugReadSplatAlbedoMip(actual, 0, 0, out _, out _));
        Assert.Equal(NativeRendererRefusal.SplatAlbedoReadbackRequiresManaged, unsupported.Reason);
        // Only the managed half of the native scene changes.
        for (uint layer = 0; layer < layers.Count; layer++)
            device.UpdateTexture(native.SplatArrayForTests(actual, normals: false), new byte[width * height * 4], 0, 0,
                (uint)width, (uint)height, mipLevel: 0, arrayLayer: layer);

        int levels = (int)SplatMaterialConfig.MipLevelCount(width, height);
        foreach (int level in new[] { 0, levels / 2, levels - 1 })
            foreach (int layer in new[] { 0, layers.Count / 2, layers.Count - 1 })
            {
                var texels = managed.DebugReadSplatAlbedoMip(expected, level, layer, out int w, out int h);
                Assert.Equal(texels, native.ReadSplatAlbedoMip(actual, level, layer, out int nativeWidth, out int nativeHeight));
                Assert.Equal((w, h), (nativeWidth, nativeHeight));
            }

        Type? Refusal(Scene3D scene, Scene3D.SplatMaterialHandle material, int level, int layer) =>
            Record.Exception(() => scene == managed
                ? scene.DebugReadSplatAlbedoMip(material, level, layer, out _, out _)
                : scene.ReadSplatAlbedoMip(material, level, layer, out _, out _))?.GetType();
        foreach (var (level, layer) in new[] { (-1, 0), (levels, 0), (0, -1) })
        {
            Assert.Equal(typeof(ArgumentOutOfRangeException), Refusal(managed, expected, level, layer));
            Assert.Equal(typeof(ArgumentOutOfRangeException), Refusal(native, actual, level, layer));
        }
        Assert.Equal(typeof(ArgumentOutOfRangeException), Refusal(native, actual, 0, layers.Count));
        Assert.Equal(Refusal(managed, default, 0, 0), Refusal(native, default, 0, 0));
        using (var commands = device.Factory.CreateCommandList())
        using (GpuRecording.Open(device, commands, nameof(NativeRendererGroundTests)))
        {
            Assert.Equal(typeof(GpuNestedRecordingException), Refusal(managed, expected, 0, 0));
            Assert.Equal(typeof(GpuNestedRecordingException), Refusal(native, actual, 0, 0));
        }
        managed.UnloadSplatMaterial(expected);
        native.UnloadSplatMaterial(actual);
        Assert.Equal(typeof(ArgumentException), Refusal(managed, expected, 0, 0));
        Assert.Equal(typeof(ArgumentException), Refusal(native, actual, 0, 0));
        CheckValidation(device);

        Scene3D Open(RendererKind renderer) => new(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: renderer);
    }
}
