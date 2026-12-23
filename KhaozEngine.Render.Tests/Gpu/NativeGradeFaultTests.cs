using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed class NativeGradeFaultTests
{
    private const byte FailNextImageCreation = 75;
    private const byte FailNextBufferCreation = 76;
    private const byte FailNextDescriptorAllocation = 106;

    [NativeRendererFaultTheory]
    [InlineData(64)]
    public unsafe void GradeSetRefusalKeepsPlainToneUntilTheLookChanges(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        Assert.True(device.ValidationState.Armed);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)extent,
            (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Post.UseSmoothPreset();
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = new Color(.25f, .25f, .25f, 1);
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        var ungraded = Capture();

        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.9f, .1f, .1f));
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            control(FailNextDescriptorAllocation);
            Assert.Equal(ungraded, Record());

            var first = Assert.IsType<NativeRendererException>(scene.ColorGradeFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure, first.Reason);
            Assert.Equal(NativeRendererAssetKind.GradeLook, first.AssetKind);
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE, first.AssetGpuReason);
            Assert.False(scene.ReadNativeGradeAtlas([]));
            Assert.Equal(ungraded, Capture());
            Assert.Same(first, scene.ColorGradeFailure);

            scene.Post.Hdr.Enabled = false;
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            scene.Post.Hdr.Enabled = true;
            Assert.Equal(ungraded, Capture());
            Assert.Same(first, scene.ColorGradeFailure);

            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.1f, .8f, .2f));
            var recovered = Capture();
            Assert.Null(scene.ColorGradeFailure);
            Assert.True(recovered[1] > ungraded[1]);
            Assert.True(recovered[1] > recovered[0]);
            Assert.Equal(0u, device.ValidationState.Errors);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }

        byte[] Capture()
        {
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            return Record();
        }

        byte[] Record()
        {
            using (GpuRecording.Open(device, commands, nameof(GradeSetRefusalKeepsPlainToneUntilTheLookChanges)))
                scene.RenderInternal(commands, extent, extent, target);
            device.Submit(commands);
            Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
            return GpuReadback.ToRgba(device, texture, extent, extent);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("build")]
    [InlineData("record")]
    public unsafe void AnUnrecordedGradeFailureLeavesLaterLooksGraded(string failure)
    {
        const int extent = 64;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)extent,
            (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Post.UseSmoothPreset();
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = new Color(.25f, .25f, .25f, 1);
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Post.ColorGrade.Strength = 1f;
        Capture();

        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.1f, .8f, .2f));
            int graded = 1;
            if (failure == "build")
            {
                scene.Begin();
                control(FailNextImageCreation);
                scene.PrepareFrame(extent, extent);
            }
            else
            {
                scene.Begin();
                scene.DebugLine(Vector3.Zero, Vector3.UnitX, Color.White);
                scene.PrepareFrame(extent, extent);
                using var refusedCommands = device.Factory.CreateCommandList();
                using (GpuRecording.Open(device, refusedCommands, nameof(AnUnrecordedGradeFailureLeavesLaterLooksGraded)))
                {
                    control(FailNextDescriptorAllocation);
                    control(FailNextBufferCreation);
                    Assert.False(scene.TryRecordNativeFrame(refusedCommands, extent, extent, target, out var refused));
                    Assert.Equal(NativeRendererRefusal.RecordGpuFailure, refused.ToException().Reason);
                }
                scene.Post.ColorGrade.Look = SolidLook(new Vector3(.1f, .2f, .9f));
                graded = 2;
            }
            Assert.Null(scene.ColorGradeFailure);

            for (int frame = 0; frame < 2; frame++)
            {
                var pixel = Capture();
                Assert.Null(scene.ColorGradeFailure);
                Assert.True(pixel[graded] > 180);
                Assert.True(pixel[0] < 60);
            }
            Assert.Equal(0u, device.ValidationState.Errors);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }

        byte[] Capture()
        {
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            using (GpuRecording.Open(device, commands, nameof(AnUnrecordedGradeFailureLeavesLaterLooksGraded)))
                scene.RenderInternal(commands, extent, extent, target);
            device.Submit(commands);
            return GpuReadback.ToRgba(device, texture, extent, extent);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("build")]
    [InlineData("record")]
    public unsafe void AGradeFailureThatCannotBeLoggedKeepsTheView(string failure)
    {
        const int extent = 64;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(extent,
            extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        var clock = new FailingClock();
        using var logs = new LogManager(new LoggerOptions { Clock = clock, Synchronous = true });
        using var logScope = Log.Use(logs);
        scene.Post.UseSmoothPreset();
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = new Color(.25f, .25f, .25f, 1);
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Post.ColorGrade.Strength = 1f;
        scene.DebugView = SceneDebugView.MotionVectors;
        Capture();
        Capture();
        Assert.True(scene.LastTemporalDiagnostics.HistoryValid);

        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.9f, .1f, .1f));
            scene.Begin();
            scene.CameraCut();
            clock.Fails = true;
            if (failure == "build") control(FailNextImageCreation);
            scene.PrepareFrame(extent, extent);
            if (failure == "record") control(FailNextDescriptorAllocation);
            Record();
            clock.Fails = false;

            var reported = Assert.IsType<NativeRendererException>(scene.ColorGradeFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure, reported.Reason);
            Assert.Equal(TemporalResetReason.CameraCutRequested, scene.LastTemporalDiagnostics.LastReset);
            Capture();
            Assert.True(scene.LastTemporalDiagnostics.HistoryValid);
            Assert.Same(reported, scene.ColorGradeFailure);

            scene.DebugView = SceneDebugView.None;
            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.1f, .8f, .2f));
            var recovered = Capture();
            Assert.Null(scene.ColorGradeFailure);
            Assert.True(recovered[1] > 180);
            Assert.True(recovered[0] < 60);
            Assert.Equal(0u, device.ValidationState.Errors);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }

        byte[] Capture()
        {
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            return Record();
        }

        byte[] Record()
        {
            using (GpuRecording.Open(device, commands, nameof(AGradeFailureThatCannotBeLoggedKeepsTheView)))
                scene.RenderInternal(commands, extent, extent, target);
            device.Submit(commands);
            return GpuReadback.ToRgba(device, texture, extent, extent);
        }
    }

    internal sealed class FailingClock : IClock
    {
        internal bool Fails;

        public DateTimeOffset Now => Fails
            ? throw new InvalidOperationException("The log clock failed.")
            : DateTimeOffset.UnixEpoch;
    }

    internal static ColorGradeLut SolidLook(Vector3 color)
    {
        var samples = new Vector3[ColorGradeLut.SampleCount];
        Array.Fill(samples, color);
        return new(samples);
    }
}
