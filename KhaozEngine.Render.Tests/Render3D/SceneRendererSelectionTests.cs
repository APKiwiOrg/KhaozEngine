using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
public sealed class SceneRendererSelectionTests
{
    [Theory]
    [InlineData(null, null, RendererKind.Managed)]
    [InlineData(null, null, RendererKind.Native)]
    [InlineData("unknown", null, RendererKind.Native)]
    [InlineData("MaNaGeD", null, RendererKind.Native)]
    [InlineData("native", RendererKind.Managed, RendererKind.Native)]
    public void ManagedSelectionRecordsAManagedFrame(string? environment, RendererKind? option, RendererKind defaultRenderer)
    {
        WithRenderer(environment, defaultRenderer, () =>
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
    [InlineData("NaTiVe", null)]
    public void NativeSelectionRefusesAManagedProvider(string environment, RendererKind? option)
    {
        WithRenderer(environment, RendererKind.Managed, () =>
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
        WithRenderer("native", RendererKind.Managed, () =>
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

    [Theory]
    [InlineData(null, RendererKind.Native)]
    [InlineData("unknown", RendererKind.Native)]
    [InlineData("MaNaGeD", RendererKind.Managed)]
    public void NativeDeviceUsesTheDefaultUnlessEnvironmentOverridesIt(string? environment, RendererKind expected)
    {
        WithRenderer(environment, RendererKind.Native, () =>
        {
            using var device = new TokenDevice();
            Assert.Equal(expected, RendererSelection.Resolve(device, null));
        });
    }

    sealed class TokenDevice : FakeGpuDevice, INativeGpuToken
    {
        public ulong NativeToken => 1;
    }

    static void WithRenderer(string? value, RendererKind defaultRenderer, Action test)
    {
        string? prior = Environment.GetEnvironmentVariable("KE_RENDERER");
        RendererKind? priorDefault = RendererSelection.DefaultForTests;
        try
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", value);
            RendererSelection.DefaultForTests = defaultRenderer;
            test();
        }
        finally
        {
            RendererSelection.DefaultForTests = priorDefault;
            Environment.SetEnvironmentVariable("KE_RENDERER", prior);
        }
    }
}
