using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererConstructionTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeConstructionCreatesOnlyHostResources(bool preview)
    {
        using var gpu = OpenCandidate();
        using var device = new SceneGpuCreationRecorder(gpu.GpuDevice);
        if (preview)
        {
            string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
            Environment.SetEnvironmentVariable("KE_RENDERER", "native");
            try
            {
                using var panel = new Render3DPreview(device, 24, 16);
                Assert.NotEqual(0ul, panel.Scene.NativeRendererTokenForTests);
                string[] hostResources = ["Command list", "Texture R8G8B8A8UNorm 24x16 1 mips 1 layers", "Framebuffer"];
                Assert.Equivalent(hostResources, device.TakeCreations(), strict: true);
            }
            finally { Environment.SetEnvironmentVariable("KE_RENDERER", previous); }
            return;
        }

        var target = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        using var scene = new Scene3D(device, target, renderer: RendererKind.Native);
        Assert.NotEqual(0ul, scene.NativeRendererTokenForTests);
        Assert.Empty(device.TakeCreations());

        Record("rigid mesh", () => scene.LoadMesh(MeshPrimitives.Box()));
        Record("texture", () => scene.LoadTexture(new byte[16], 2, 2));
        var albedo = scene.LoadTexture([255, 255, 255, 255], 1, 1);
        device.TakeCreations();
        Record("mapped rigid mesh", () => scene.LoadMesh(MeshPrimitives.Box(), albedo));
        var skin = SkinnedMeshBuilder.BuildTube(.3f, 1.7f, 8, 8, 4, Axis.Y);
        Record("mapped skinned mesh", () => scene.LoadSkinnedMesh(skin, albedo));
        CheckValidation(gpu.GpuDevice);

        void Record(string load, Action perform)
        {
            perform();
            foreach (string creation in device.TakeCreations()) output.WriteLine($"{load}: {creation}");
        }
    }
}
