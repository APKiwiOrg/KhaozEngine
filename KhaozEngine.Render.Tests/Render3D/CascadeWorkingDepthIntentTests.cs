using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CascadeWorkingDepthIntentTests
{
    // #595. Pass observers may record timestamp markers between caster families and split native encoders.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnUnobservedCascadeDeclaresItsWorkingDepthDead(bool observed) =>
        RecordSkinnedCascades(observed, commands => AssertWorkingDepthDead(commands, !observed));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EverySkinnedUploadComesBeforeTheCascadePass(bool observed) => RecordSkinnedCascades(observed, commands =>
    {
        int bindsAtPass = commands.FramebufferBindings.IndexOf(CascadeBinding(commands).Framebuffer) + 1;
        Assert.DoesNotContain(commands.Uploads, upload => upload.FramebufferBindsBefore == bindsAtPass);
    });

    // The first coverage draw reads what a dispatch of the same list wrote, and Vulkan ends the pass for that barrier.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACascadeWithACoveredCasterKeepsItsWorkingDepth(bool covered)
    {
        using var device = new CoveragePublicationDevice();
        using var scene = new CoverageRecessionNativeScene(device, new(4, 4), actors: 1, covered);
        var passes = new List<CoveragePassEvidence>();
        scene.Scene.CoveragePassObserverForTests = passes.Add;
        using var commands = new RecordingGpuCommandList(device.Factory.CreateCommandList());

        scene.Prepare(0);
        commands.Begin();
        scene.Render(commands);
        commands.End();

        Assert.Equal(covered, passes.Exists(pass => pass.Pass == "cascade"));
        Assert.True(scene.Scene.LastShadowPassDiagnostics.RigidDrawCalls > 0);
        Assert.True(scene.Scene.LastShadowPassDiagnostics.SkinnedDrawCalls > 0);
        AssertWorkingDepthDead(commands, !covered);
    }

    static void RecordSkinnedCascades(bool observed, Action<RecordingGpuCommandList> verify)
    {
        using var device = new FakeGpuDevice();
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(64, 64,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs,
            new ShadowSettings { ShadowMapResolution = 128, ShadowCascadeCount = 2 }, renderer: RendererKind.Managed);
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
        Assert.True(scene.LastShadowPassDiagnostics.RigidDrawCalls > 0);
        Assert.Equal(2 * scene.LastShadowPassDiagnostics.CascadeCount, scene.LastShadowPassDiagnostics.SkinnedDrawCalls);
        verify(commands);
    }

    static void AssertWorkingDepthDead(RecordingGpuCommandList commands, bool dead) =>
        Assert.Equal(new GpuAttachmentStoreActions(DiscardDepth: dead, DiscardStencil: dead), CascadeBinding(commands).Stores);

    static (IGpuFramebuffer Framebuffer, GpuAttachmentStoreActions Stores) CascadeBinding(RecordingGpuCommandList commands) =>
        Assert.Single(commands.AttachmentStoreBindings,
            candidate => candidate.Framebuffer.Outputs.Colour is [GpuPixelFormat.R32Float]);
}
