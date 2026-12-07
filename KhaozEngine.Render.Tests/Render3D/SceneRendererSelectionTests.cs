using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
public sealed class SceneRendererSelectionTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("native", RendererKind.Managed)]
    public void ManagedSelectionRecordsAManagedFrame(string? environment, RendererKind? option)
    {
        WithRenderer(environment, () =>
        {
            using var device = new FakeGpuDevice();
            using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 48, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using var target = device.Factory.CreateFramebuffer(null, texture);
            using var commands = device.Factory.CreateCommandList();
            using var scene = new Scene3D(device, target.Outputs, renderer: option);
            Assert.Null(scene.LastFrameRenderer);

            scene.Begin();
            scene.PrepareFrame(64, 48);
            using (GpuRecording.Open(device, commands, nameof(ManagedSelectionRecordsAManagedFrame)))
                scene.RenderInternal(commands, 64, 48, target);

            Assert.Equal(RendererKind.Managed, scene.LastFrameRenderer);
        });
    }

    [Theory]
    [InlineData("managed", RendererKind.Native)]
    [InlineData("native", null)]
    public void NativeSelectionRefusesAManagedProvider(string environment, RendererKind? option)
    {
        WithRenderer(environment, () =>
        {
            using var device = new FakeGpuDevice();
            var refusal = Assert.Throws<NativeRendererException>(() =>
                new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: option));
            Assert.Equal(NativeRendererRefusal.ProviderNotNative, refusal.Reason);
            Assert.Equal(device.Backend, refusal.Backend);
        });
    }

    [Fact]
    public void NativeSelectionRefusesAGoldenWrite()
    {
        WithRenderer("native", () =>
        {
            string? prior = Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS");
            try
            {
                Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", "1");
                var refusal = Assert.Throws<NativeRendererException>(() =>
                    Render3DSnapshot.Capture(1, 1, _ => { }, _ => { }));
                Assert.Equal(NativeRendererRefusal.GoldenBakeRequiresManaged, refusal.Reason);
            }
            finally
            {
                Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", prior);
            }
        });
    }

    static void WithRenderer(string? value, Action test)
    {
        string? prior = Environment.GetEnvironmentVariable("KE_RENDERER");
        try
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", value);
            test();
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", prior);
        }
    }
}
