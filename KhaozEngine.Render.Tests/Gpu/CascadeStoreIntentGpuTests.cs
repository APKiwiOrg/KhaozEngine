using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed class CascadeStoreIntentGpuTests(ITestOutputHelper output)
{
    const int Size = 64, Cascades = 2, Resolution = 256;

    [Flags]
    enum Casters { Roof = 1, Sheltered = 2, Exposed = 4 }

    // #595. The real cascade owner declares dead depth/stencil, with the old Store behavior as the control.
    [GpuFact]
    public void DiscardingWorkingDepthKeepsTheAtlasAndEveryMainAttachmentIdentical()
    {
        using var context = GpuDeviceContext.CreateHeadless();
        byte[][] stored = PointShadowZeroNdlGpuTests.Render(context.GpuDevice, true, out _, out _, preserveStores: true);
        byte[][] discarded = PointShadowZeroNdlGpuTests.Render(context.GpuDevice, true, out _, out _);
        Assert.Equal(7, stored.Length);
        for (int i = 0; i < stored.Length; i++) Assert.Equal(stored[i], discarded[i]);
    }

    [GpuTheory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    public void GpuSkinsCastBehindRigidCastersAndInTheOpen(float dissolve)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        float[] roof = Atlas(context.GpuDevice, Casters.Roof, dissolve);
        float[] sheltered = Atlas(context.GpuDevice, Casters.Sheltered, dissolve);
        float[] exposed = Atlas(context.GpuDevice, Casters.Exposed, dissolve);
        foreach (var cascade in Enumerable.Range(0, roof.Length).GroupBy(i => i / Resolution % Cascades))
        {
            int behind = cascade.Count(i => sheltered[i] < 1f && roof[i] < sheltered[i]);
            int alone = cascade.Count(i => exposed[i] < 1f && roof[i] == 1f);
            output.WriteLine($"dissolve {dissolve} cascade {cascade.Key}: {behind} texels behind the roof, {alone} alone");
            Assert.True(behind > 0, "The roof must cover the sheltered skin.");
            Assert.True(alone > 0, "The exposed skin must cast alone.");
        }
    }

    [GpuTheory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    public void ManagedWorkingDepthDiscardKeepsTheSkinnedAtlasIdentical(float dissolve)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        const RendererKind renderer = RendererKind.Managed;
        const Casters all = Casters.Roof | Casters.Sheltered | Casters.Exposed;
        float[] stored = Atlas(context.GpuDevice, all, dissolve, renderer, observed: true);
        float[] discarded = Atlas(context.GpuDevice, all, dissolve, renderer);
        output.WriteLine($"{stored.Where((depth, i) => depth != discarded[i]).Count()} of {stored.Length} texels differ");
        Assert.Equal(stored, discarded);
    }

    static float[] Atlas(IGpuDevice device, Casters casters, float dissolve, RendererKind? renderer = null,
        bool observed = false)
    {
        using var display = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Size, Size,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, display);
        using var scene = new Scene3D(device, target.Outputs,
            new ShadowSettings { ShadowCascadeCount = Cascades, ShadowMapResolution = Resolution }, renderer: renderer);
        scene.Post.Starfield = false;
        scene.Post.LightDirection = Vector3.Normalize(new Vector3(0.1f, -1f, 0.05f));
        scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        scene.Post.Quality.Shadows.ShadowNearDistance = 16f;
        scene.Post.Quality.Shadows.ShadowMaxDistance = 40f;
        scene.CameraOverride = new FlyCamera3D
        {
            Position = new Vector3(0f, 6f, -8f),
            Pitch = -0.56f,
            FieldOfView = 1f,
            AspectRatio = 1f,
            NearPlane = 0.5f,
            FarPlane = 100f,
        };
        scene.UseGpuSkinning = true;
        if (observed) scene.PassObserver = new IdlePassObserver();
        MeshHandle box = scene.LoadMesh(MeshPrimitives.Box());
        SkinnedGltfMesh tube = SkinnedMeshBuilder.BuildTube(0.7f, 2.2f, 8, 16, 4, Axis.Y);
        SkinnedMeshHandle skin = scene.LoadSkinnedMesh(tube);
        using var commands = device.Factory.CreateCommandList();
        for (int frame = 0; frame < 2; frame++)
        {
            scene.Begin();
            if (casters.HasFlag(Casters.Roof))
                scene.Draw(box, Matrix4x4.CreateScale(4f, 0.5f, 4f) * Matrix4x4.CreateTranslation(-3f, 4f, 0f), Color.White);
            if (casters.HasFlag(Casters.Sheltered)) Draw(new Vector3(-3f, 0.4f, 0f));
            if (casters.HasFlag(Casters.Exposed)) Draw(new Vector3(3f, 0.4f, 0f));
            scene.PrepareFrame(Size, Size);
            using (GpuRecording.Open(device, commands, nameof(CascadeStoreIntentGpuTests)))
                scene.RenderInternal(commands, Size, Size, target);
            device.Submit(commands);
            device.WaitForIdle();
        }
        return scene.DebugReadShadowMap(out _, out _);

        void Draw(Vector3 position) => scene.DrawSkinned(skin, tube.RestPose, Matrix4x4.CreateTranslation(position),
            Color.White, Material.None, dissolve, edgeWidth: 0f, edgeColor: default);
    }
}
