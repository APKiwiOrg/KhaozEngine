using System;
using KhaozEngine.Diagnostics;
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
            ClearAppNotes();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachWayBackKeepsAnAppAndItsPreviewsManagedOnANativeDevice(bool byVariable)
    {
        string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
        try
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", byVariable ? "managed" : null);
            var options = Options();
            options.Renderer = byVariable ? null : RendererKind.Managed;
            options.WindowFactory = _ => Window(new TokenWindowDevice());
            using var app = new TestApp(options);
            using var preview = app.OpenPreview();

            Assert.Equal(RendererKind.Managed, app.SurfaceRenderer);
            Assert.Equal(RendererKind.Managed, preview.Scene.SelectedRenderer);
            if (!byVariable) return;
            using var independent = app.OpenIndependentPreview();
            Assert.Equal(RendererKind.Managed, independent.Scene.SelectedRenderer);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", previous);
            ClearAppNotes();
        }
    }

    [Fact]
    public void CrashReportContainsTheSelectedRendererAndRefusedFeature()
    {
        try
        {
            new TestApp(Options()).Dispose();
            var refusal = new NativeRendererException(NativeRendererRefusal.FeatureUnported, "Cannot record the requested frame.")
            {
                Feature = NativeRendererFeature.Beams,
                AssetKind = NativeRendererAssetKind.Mesh,
                AssetField = NativeRendererAssetField.Program,
                ProgramIndex = 0,
                ProgramId = "program-id",
                ProgramVariant = "program-variant",
                NativeReasonCode = 14,
            };
            Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
            Assert.Equal(NativeRendererFeature.Beams, refusal.Feature);
            Assert.Equal(NativeRendererAssetKind.Mesh, refusal.AssetKind);
            Assert.Equal(NativeRendererAssetField.Program, refusal.AssetField);
            Assert.Equal((0u, "program-id", "program-variant"), (refusal.ProgramIndex, refusal.ProgramId, refusal.ProgramVariant));
            Assert.Equal(14u, refusal.NativeReasonCode);

            string report = CrashReport.Format("game", "Unhandled exception", refusal, null, DateTimeOffset.UnixEpoch);
            Assert.Contains($"renderer: {RendererKind.Managed}", report);
            Assert.Contains($"{nameof(refusal.Feature)}={refusal.Feature}", report);
            Assert.Contains($"{nameof(refusal.AssetKind)}={refusal.AssetKind}", report);
            Assert.Contains($"{nameof(refusal.AssetField)}={refusal.AssetField}", report);
            Assert.Contains($"{nameof(refusal.ProgramIndex)}={refusal.ProgramIndex}", report);
            Assert.Contains($"{nameof(refusal.ProgramId)}={refusal.ProgramId}", report);
            Assert.Contains($"{nameof(refusal.ProgramVariant)}={refusal.ProgramVariant}", report);
            Assert.Contains($"{nameof(refusal.NativeReasonCode)}={refusal.NativeReasonCode}", report);

            var options = Options();
            options.Renderer = RendererKind.Native;
            var startup = Assert.Throws<NativeRendererException>(() =>
            {
                using var unexpected = new TestApp(options);
            });
            Assert.Equal(NativeRendererRefusal.ProviderNotNative, startup.Reason);
            string surfaceReport = CrashReport.Format("game", "Unhandled exception", startup, null, DateTimeOffset.UnixEpoch);

            new TestApp(Options()).Dispose();
            options.Renderer = (RendererKind)int.MaxValue;
            var invalid = Assert.Throws<ArgumentOutOfRangeException>(() => new TestApp(options));
            Assert.Equal("Renderer", invalid.ParamName);
            string optionsReport = CrashReport.Format("game", "Unhandled exception", invalid, null, DateTimeOffset.UnixEpoch);

            new TestApp(Options()).Dispose();
            options = Options();
            var windowFailure = new InvalidOperationException("The fake window could not open.");
            options.WindowFactory = _ => throw windowFailure;
            var opening = Assert.Throws<InvalidOperationException>(() => new TestApp(options));
            Assert.Same(windowFailure, opening);
            string windowReport = CrashReport.Format("game", "Unhandled exception", opening, null, DateTimeOffset.UnixEpoch);

            Assert.All(new[] { surfaceReport, optionsReport, windowReport }, failed => Assert.DoesNotContain("renderer:", failed));
        }
        finally
        {
            ClearAppNotes();
        }
    }

    static void ClearAppNotes()
    {
        CrashReport.Note("renderer", null);
        CrashReport.Note("backend", null);
    }

    static GameAppOptions Options()
    {
        var options = GameAppOptions.For("Renderer contract", 48, 32);
        options.Renderer = RendererKind.Managed;
        options.WindowFactory = _ => Window(new WindowDevice());
        options.DisableDiagnosticsOverlay = true;
        options.SuppressCrashReportFile = true;
        options.SuppressParentConsoleAttach = true;
        return options;
    }

    static AppWindow Window(WindowDevice device) =>
        new(LayerWindow.Create(new(48, 32)), device, DefaultProxy.For<IInputContext>());

    sealed class TestApp(GameAppOptions options) : GameApp3D(options)
    {
        internal RendererKind SurfaceRenderer => Scene.SelectedRenderer;
        internal Render3DPreview OpenPreview() => CreatePreview(48, 32);
        internal Render3DPreview OpenIndependentPreview() => new(Window, 48, 32);
    }

    sealed class TokenWindowDevice : WindowDevice, INativeGpuToken
    {
        public ulong NativeToken => 1;
    }

    class WindowDevice : FakeGpuDevice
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
