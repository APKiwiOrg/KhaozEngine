using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed partial class NativeSceneRendererTests
{
    const int Width = 64;
    const int Height = 48;

    [NativeFact]
    public void VulkanFramePreparesThePacketAndRefusesUnportedRecording()
    {
        using var device = Assert.IsType<CppGpuDevice>(KhaozEngineVulkan.CreateCandidate().CreateHeadless().Device);
        AssertFrame(device);
    }

    [MetalCandidateFact]
    public void MetalFramePreparesThePacketAndRefusesUnportedRecording()
    {
        using var device = Assert.IsType<CppMetalDevice>(new CppMetalProvider().CreateHeadless().Device);
        AssertFrame(device);
    }

    [MetalCandidateFact]
    public void MetalSceneResolvesItsRegisteredProgram()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        AssertSceneProgram(device);
    }

    [NativeFact]
    public void VulkanSceneResolvesItsRegisteredProgram()
    {
        using var device = KhaozEngineVulkan.CreateCandidate().CreateHeadless().Device;
        AssertSceneProgram(device);
    }

    static unsafe void AssertSceneProgram(IGpuDevice device)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        scene.Begin();
        scene.PrepareFrame(Width, Height);

        ulong renderer;
        using (GpuRecording.Open(device, commands, nameof(AssertSceneProgram)))
            renderer = Assert.Throws<NativeRendererException>(
                () => scene.RenderInternal(commands, Width, Height, target)).RendererToken;

        ReadOnlySpan<byte> id = "model.rigid"u8;
        fixed (byte* name = id)
        {
            var key = new khaoz_render_program_key { id = (sbyte*)name, id_bytes = (uint)id.Length };
            ulong program;
            khaoz_render_program_refusal refusal;
            int status = KhaozNative.khaoz_render_program_resolve(renderer, &key, &program, &refusal);
            Assert.Equal(0, status);
            Assert.NotEqual(0ul, program);
        }

        var duplicate = Assert.Throws<NativeRendererException>(() => NativeBundlePrograms.Register(renderer, device.Backend));
        Assert.Equal(NativeRendererRefusal.ProgramDuplicate, duplicate.Reason);
        Assert.Equal(renderer, duplicate.RendererToken);
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        uint row = Assert.IsType<uint>(duplicate.ProgramIndex);
        Assert.InRange(row, 0u, (uint)bundle.Programs.Count - 1);
        Assert.Equal(bundle.Programs[(int)row].Id, duplicate.ProgramId);
        Assert.Equal(bundle.Programs[(int)row].Variant, duplicate.ProgramVariant);
    }

    [NativeFact]
    public void WarmVulkanBackHalfAllocatesNoManagedBytes()
    {
        using var device = KhaozEngineVulkan.CreateCandidate().CreateHeadless().Device;
        AssertWarmFrameAllocation(device);
    }

    [MetalCandidateFact]
    public void WarmMetalBackHalfAllocatesNoManagedBytes()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        AssertWarmFrameAllocation(device);
    }

    static void AssertFrame(IGpuDevice device)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var mesh = scene.LoadMesh(MeshPrimitives.Box());
        var draw = new RigidInstanceDraw(mesh, Matrix4x4.CreateTranslation(.25f, 0, 2));
        var anchor = new RenderAnchor(16_777_217, 0, 0);
        scene.Begin();
        scene.DrawAnchored(in draw, anchor);
        scene.EffectTimeSeconds = 2.5f;
        scene.CameraCut();
        scene.PrepareFrame(Width, Height);

        FrameView view = scene.CurrentFrameView;
        var inputs = new NativeFrameViewInputs(0, 0, Width, Height, Width, Height, scene.Camera.Eye, true, 2.5f);
        var writer = new NativeFramePacketWriter();
        ulong meshKey = ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;
        var settings = new NativeFrameSettings(scene.Post);
        writer.Write(in view, in inputs, [new(meshKey, draw, anchor)], out ulong digest, in settings);
        Assert.Equal(digest, scene.LastNativePacketDigest);
        Assert.Null(scene.LastFrameRenderer);

        using (GpuRecording.Open(device, commands, nameof(AssertFrame)))
        {
            var refusal = Assert.Throws<NativeRendererException>(() => scene.RenderInternal(commands, Width, Height, target));
            Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
            Assert.Equal(NativeRendererFeature.FrameRecording, refusal.Feature);
            Assert.Equal(device.Backend, refusal.Backend);
            Assert.NotEqual(0ul, refusal.DeviceToken);
            Assert.NotEqual(0ul, refusal.RendererToken);
        }

        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
    }

    static void AssertWarmFrameAllocation(IGpuDevice device)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var mesh = scene.LoadMesh(MeshPrimitives.Box());
        scene.Begin();
        scene.Draw(mesh, Matrix4x4.Identity);
        scene.PrepareFrame(Width, Height);
        using (GpuRecording.Open(device, commands, nameof(AssertWarmFrameAllocation)))
            Assert.False(scene.TryRecordNativeFrame(commands, Width, Height, target, out _));

        scene.Begin();
        scene.Draw(mesh, Matrix4x4.Identity);
        long before = GC.GetAllocatedBytesForCurrentThread();
        scene.PrepareFrame(Width, Height);
        long prepareBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        long recordBytes;
        bool recorded;
        NativeRenderFailure failure;
        using (GpuRecording.Open(device, commands, nameof(AssertWarmFrameAllocation)))
        {
            before = GC.GetAllocatedBytesForCurrentThread();
            recorded = scene.TryRecordNativeFrame(commands, Width, Height, target, out failure);
            recordBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.False(recorded);
        var refusal = failure.ToException();
        Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
        Assert.Equal(NativeRendererFeature.FrameRecording, refusal.Feature);
        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
        Assert.Equal(0L, prepareBytes);
        Assert.Equal(0L, recordBytes);
    }

    static IGpuTexture MakeTarget(IGpuDevice device) =>
        device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Width, Height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
}
