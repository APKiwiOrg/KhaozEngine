using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CascadeWorkingDepthIntentTests
{
    // #595. Pass observers may record timestamp markers between caster families and split native encoders.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnUnobservedCascadeDeclaresItsWorkingDepthDead(bool observed)
    {
        using var device = new FakeGpuDevice();
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(64, 64,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs,
            new ShadowSettings { ShadowMapResolution = 128, ShadowCascadeCount = 2 });
        scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        scene.Post.Starfield = false;
        scene.UseGpuSkinning = true;
        if (observed) scene.PassObserver = new IdlePassObserver();
        var mesh = scene.LoadMesh(MeshPrimitives.Box());
        var tube = SkinnedMeshBuilder.BuildTube(0.5f, 1f, 3, 6, 2, Axis.Y);
        var skin = scene.LoadSkinnedMesh(tube);
        scene.Begin();
        scene.Draw(mesh, Matrix4x4.Identity, Color.White);
        scene.DrawSkinned(skin, tube.RestPose, Matrix4x4.CreateTranslation(1f, 0f, 0f), Color.White);
        scene.DrawSkinned(skin, tube.RestPose, Matrix4x4.CreateTranslation(-1f, 0f, 0f), Color.White, Material.None,
            dissolve: 0.5f, edgeWidth: 0f, edgeColor: default);
        scene.PrepareFrame(64, 64);
        using var commands = new RecordingGpuCommandList(device.Factory.CreateCommandList());
        using (GpuRecording.Open(device, commands, nameof(CascadeWorkingDepthIntentTests)))
            scene.RenderInternal(commands, 64, 64, target);
        var binding = Assert.Single(commands.AttachmentStoreBindings,
            candidate => candidate.Framebuffer.Outputs.Colour is [GpuPixelFormat.R32Float]);
        Assert.Equal(!observed, binding.Stores.DiscardDepth);
        Assert.Equal(!observed, binding.Stores.DiscardStencil);
        Assert.Equal(0ul, binding.Stores.DiscardColourMask);

        Assert.True(scene.LastShadowPassDiagnostics.RigidDrawCalls > 0);
        Assert.Equal(2 * scene.LastShadowPassDiagnostics.CascadeCount, scene.LastShadowPassDiagnostics.SkinnedDrawCalls);
        int bindsAtPass = commands.FramebufferBindings.IndexOf(binding.Framebuffer) + 1;
        Assert.DoesNotContain(commands.Uploads, upload => upload.FramebufferBindsBefore == bindsAtPass);
    }
}
