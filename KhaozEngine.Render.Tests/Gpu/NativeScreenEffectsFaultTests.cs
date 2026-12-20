using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed class NativeScreenEffectsFaultTests
{
    private const byte FailNextImageCreation = 75;
    private const byte FailNextDescriptorAllocation = 106;

    [NativeRendererFaultTheory]
    [InlineData(32)]
    public void FailedTargetReplacementKeepsTheResolvedOrigin(int extent)
    {
        Run(extent, (scene, record, readPixels) =>
        {
            scene.Post.BackgroundColor = new Color(.8f, .2f, .1f, 1f);
            scene.Begin();
            record();
            var origin = readPixels();
            Assert.Equal((byte)204, origin[0]);
            Assert.Equal((byte)51, origin[1]);

            scene.Post.Hdr.Enabled = true;
            scene.Begin();
            record(FailNextDescriptorAllocation, expectRefusal: true);

            scene.Post.Hdr.Enabled = false;
            scene.Post.BackgroundColor = new Color(.1f, .2f, .9f, 1f);
            scene.ScreenTransition = new CameraDissolve();
            scene.ScreenTransition.Begin();
            scene.Begin();
            record();
            Assert.Equal(origin, readPixels());
        });
    }

    [NativeRendererFaultTheory]
    [InlineData(FailNextImageCreation)]
    [InlineData(FailNextDescriptorAllocation)]
    public void FailedFieldReplacementKeepsFullQuality(byte fault)
    {
        Run(32, (scene, record, _) =>
        {
            Draw(DistortionQuality.Full);
            record();
            Draw(DistortionQuality.Reduced);
            record(fault, expectRefusal: true);
            Draw(DistortionQuality.Full);
            record(fault);

            void Draw(DistortionQuality quality)
            {
                scene.Begin();
                scene.DistortionQuality = quality;
                scene.DrawDistortion(new DistortionSprite { Size = 1f, Strength = .6f, Shape = DistortionShape.Lens });
            }
        });
    }

    delegate void RecordFrame(byte? fault = null, bool expectRefusal = false);

    static unsafe void Run(int extent, Action<Scene3D, RecordFrame, Func<byte[]>> scenario)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        Assert.True(device.ValidationState.Armed);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)extent, (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.Hdr.Enabled = false;
        scene.Post.Bloom.Enabled = false;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scenario(scene, Record, () => GpuReadback.ToRgba(device, texture, extent, extent));
            device.WaitForIdle();
            Assert.Equal(0u, device.ValidationState.Errors);

            void Record(byte? fault, bool expectRefusal)
            {
                scene.PrepareFrame(extent, extent);
                using var commands = device.Factory.CreateCommandList();
                using (GpuRecording.Open(device, commands, nameof(NativeScreenEffectsFaultTests)))
                {
                    if (fault.HasValue) control(fault.Value);
                    if (expectRefusal)
                    {
                        Assert.False(scene.TryRecordNativeFrame(commands, extent, extent, target, out var failure));
                        Assert.Equal(NativeRendererRefusal.RecordGpuFailure, failure.ToException().Reason);
                        return;
                    }
                    scene.RenderInternal(commands, extent, extent, target);
                }
                device.Submit(commands);
            }
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }
    }
}
