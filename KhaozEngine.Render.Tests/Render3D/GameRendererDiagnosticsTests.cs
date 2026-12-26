using System;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;
using Silk.NET.Input;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
public sealed class GameRendererDiagnosticsTests
{
    [Fact]
    public void AppPreviewUsesTheAppRendererWhileAnIndependentPreviewUsesTheEnvironment()
    {
        string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
        try
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", "native");
            using var app = new TestApp(Options());
            using var preview = app.OpenPreview();
            preview.Capture(static _ => { });
            Assert.Equal(RendererKind.Managed, preview.Scene.LastFrameRenderer);

            var refusal = Assert.Throws<NativeRendererException>(app.OpenIndependentPreview);
            Assert.Equal(NativeRendererRefusal.ProviderNotNative, refusal.Reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", previous);
        }
    }

    static GameAppOptions Options()
    {
        var options = GameAppOptions.For("Renderer contract", 48, 32);
        options.Renderer = RendererKind.Managed;
        options.WindowFactory = _ => new AppWindow(LayerWindow.Create(new(48, 32)), new WindowDevice(),
            DefaultProxy.For<IInputContext>());
        options.DisableDiagnosticsOverlay = true;
        options.SuppressCrashReportFile = true;
        options.SuppressParentConsoleAttach = true;
        return options;
    }

    sealed class TestApp(GameAppOptions options) : GameApp3D(options)
    {
        internal Render3DPreview OpenPreview() => CreatePreview(48, 32);
        internal Render3DPreview OpenIndependentPreview() => new(Window, 48, 32);
    }

    sealed class WindowDevice : FakeGpuDevice
    {
        readonly IGpuTexture color;
        readonly IGpuFramebuffer framebuffer;

        internal WindowDevice()
        {
            color = Factory.CreateTexture(GpuTextureDescription.Texture2D(
                48, 32, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            framebuffer = Factory.CreateFramebuffer(null, color);
            OnDispose = () =>
            {
                framebuffer.Dispose();
                color.Dispose();
            };
        }

        public override IGpuFramebuffer SwapchainFramebuffer => framebuffer;
    }
}
