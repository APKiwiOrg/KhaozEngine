using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests(ITestOutputHelper output)
{
    const string NativeScene = "native-scene";
    static readonly Color HudGreen = new(0, 1, 0), HudBlue = new(0, 0, 1);
    // The first frame after a resize is laid out for the new size and drawn into the old extent. The HUD's eighths are
    // whole pixels of both on every display scale, because these sizes in points divide by eight.
    static readonly (int Width, int Height)[] ResizeSteps =
        [(WindowSceneHost.Width, WindowSceneHost.Height), (144, 112), (64, 48)];
    static ReadOnlySpan<byte> GreenPixel => [0, 255, 0, 255];
    static ReadOnlySpan<byte> SurvivorPixel => [255, 0, 255, 255];

    [MetalWindowFixtureTheory]
    [InlineData("frames", WindowSceneHost.Layer)]
    [InlineData("frames", "silk")]
    [InlineData("frames", "native")]
    [InlineData("uncleared", WindowSceneHost.Layer)]
    [InlineData("uncleared", "silk")]
    [InlineData("uncleared", "native")]
    [InlineData("resize", WindowSceneHost.Layer)]
    [InlineData("resize", "silk")]
    [InlineData("resize", "native")]
    [InlineData("suppressed", WindowSceneHost.Layer)]
    [InlineData("suppressed", "silk")]
    [InlineData("suppressed", "native")]
    [InlineData("preview", WindowSceneHost.Layer)]
    [InlineData("preview", "silk")]
    [InlineData("preview", "native")]
    [InlineData("lifetime", WindowSceneHost.Layer)]
    [InlineData("lifetime", "silk")]
    [InlineData("lifetime", "native")]
    [InlineData("close", WindowSceneHost.Layer)]
    [InlineData("close", "silk")]
    [InlineData("close", "native")]
    [Trait("Category", "MetalWindowQualification")]
    public async Task ANativeSceneInAWindowMatchesTheManagedOne(string scenario, string host)
        => output.WriteLine(await Run($"{NativeScene}:{scenario}:{host}", MetalWindowFixtureFactAttribute.Fixture,
            sdlHost: host == "native"));

    // An exit code, because an abort can raise the system's crash dialog over the desktop.
    [SupportedOSPlatform("macos")]
    static int RunScene(MetalWindowFrameFixture fixture, string[] scene)
    {
        try
        {
            switch (scene)
            {
                case [NativeScene, var scenario, var host]: VerifyNativeScene(fixture, scenario, host); break;
                case [GameScene, var host]: VerifyGameScene(fixture, host); break;
                default: throw new ArgumentException("Unknown native scene scenario.", nameof(scene));
            }
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
        return 0;
    }

    [SupportedOSPlatform("macos")]
    static void VerifyNativeScene(MetalWindowFrameFixture fixture, string scenario, string host)
    {
        if (scenario == "close")
        {
            VerifyNativeSceneClose(fixture, host);
            return;
        }

        using var window = WindowSceneHost.Open(fixture, host);
        var previews = new List<byte[]>();
        var leaving = new List<WindowPixels>();
        Action<WindowSceneRun, RendererKind> steps = scenario switch
        {
            "frames" => (run, _) =>
            {
                for (int frame = 0; frame < 3; frame++) run.Draw(frame, Hud(run.White));
            },
            "uncleared" => (run, _) =>
            {
                for (int drawable = 0; drawable < 3; drawable++) run.Fill();
                for (int frame = 0; frame < 3; frame++) run.Draw(frame, hostClears: false);
            },
            "resize" => (run, _) =>
            {
                int frame = 0;
                foreach (var (width, height) in ResizeSteps)
                {
                    window.Resize(width, height);
                    window.ServiceWindow();
                    run.Draw(frame++, Hud(run.White));
                    run.Draw(frame++, Hud(run.White));
                }
                window.Resize(WindowSceneHost.Width, WindowSceneHost.Height);
                window.ServiceWindow();
                // A pending extent applies with the next present, and the other renderer starts at this size.
                run.Fill();
            },
            "suppressed" => (run, _) =>
            {
                run.Draw(0, Hud(run.White));
                run.Draw(1, suppressed: true);
                run.Draw(2, Hud(run.White));
                run.Skip();
                run.Draw(3, Hud(run.White));
            },
            "preview" => (run, renderer) => previews.Add(DrawWithPreview(run, window, renderer)),
            "lifetime" => (run, renderer) => leaving.Add(DrawAcrossSceneLifetimes(fixture, run, window, renderer, host)),
            _ => throw new ArgumentException("Unknown native scene scenario.", nameof(scenario)),
        };

        var managed = Draw(fixture, window, RendererKind.Managed, steps, host);
        var native = Draw(fixture, window, RendererKind.Native, steps, host);
        if (scenario == "lifetime") (managed, native) = ([leaving[0], .. managed], [leaving[1], .. native]);
        CompareFrames($"window_{scenario}_{host}", managed, native);
        if (scenario == "resize") AssertResizedExtents(managed, window.FramebufferWidth / window.WindowWidth);
        if (scenario == "preview")
        {
            AssertPreview(managed[^1], previews[0]);
            AssertPreview(native[^1], previews[1]);
            return;
        }
        foreach (var frame in managed.Concat(native))
            if (scenario == "uncleared") AssertNoSurvivor(frame);
            else AssertHud(frame);
    }

    [SupportedOSPlatform("macos")]
    static IReadOnlyList<WindowPixels> Draw(MetalWindowFrameFixture fixture, AppWindow window, RendererKind renderer,
        Action<WindowSceneRun, RendererKind> steps, string host)
    {
        using var run = new WindowSceneRun(fixture, window, renderer, host);
        steps(run, renderer);
        if (host == WindowSceneHost.Layer) Assert.True(run.Drawables.Count > 1, "The layer handed out one drawable only.");
        return run.Read();
    }

    static void CompareFrames(string name, IReadOnlyList<WindowPixels> managed, IReadOnlyList<WindowPixels> native)
    {
        Assert.NotEmpty(managed);
        Assert.Equal(managed.Select(frame => (frame.Width, frame.Height)), native.Select(frame => (frame.Width, frame.Height)));
        Assert.NotEqual(managed[0].Rgba, managed[^1].Rgba);
        for (int i = 0; i < managed.Count; i++)
            PairedPixelComparison.AssertWithinBar(managed[i].Digest, native[i].Digest, managed[i].Rgba, native[i].Rgba,
                managed[i].Width, managed[i].Height, $"{name}_{i}", "metal-window", GoldenCompare.EvidenceDir(), new ChildOutput());
    }

    static void AssertResizedExtents(IReadOnlyList<WindowPixels> frames, int scale)
        => Assert.Equal(ResizeSteps.SelectMany((size, step) => new[] { ResizeSteps[Math.Max(step - 1, 0)], size })
                .Select(size => (size.Width * scale, size.Height * scale)),
            frames.Select(frame => (frame.Width, frame.Height)));

    static Rect HudClip(int width, int height) => new(width / 8, height / 8, width / 4, height / 4);

    static Rect HudBadge(int width, int height) => new(width / 2, height - height / 8, width / 4, height / 8);

    static Action<SpriteBatch, Frame> Hud(Texture2D white) => (batch, frame) =>
    {
        batch.SetScissor(HudClip(frame.Width, frame.Height));
        batch.Draw(white, new Rect(0, 0, frame.Width, frame.Height), HudGreen);
        batch.ClearScissor();
        batch.Draw(white, HudBadge(frame.Width, frame.Height), HudBlue);
    };

    static bool Inside(Rect rect, int x, int y) =>
        x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height;

    static void AssertHud(WindowPixels frame)
    {
        Rect clip = HudClip(frame.Width, frame.Height), badge = HudBadge(frame.Width, frame.Height);
        AssertFilled(frame, clip, GreenPixel.ToArray());
        AssertFilled(frame, badge, [0, 0, 255, 255]);
        AssertScene(frame, (x, y) => Inside(clip, x, y) || Inside(badge, x, y));
        for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
                if (!Inside(clip, x, y))
                    Assert.False(frame.At(x, y).SequenceEqual(GreenPixel), $"The clip leaked to {x}, {y}.");
    }

    static void AssertFilled(WindowPixels frame, Rect rect, byte[] expected)
    {
        for (int y = (int)rect.Y; y < rect.Y + rect.Height; y++)
            for (int x = (int)rect.X; x < rect.X + rect.Width; x++)
                Assert.Equal(expected, frame.At(x, y).ToArray());
    }

    static void AssertScene(WindowPixels frame, Func<int, int, bool> covered)
        => Assert.InRange(frame.ColoursOutside(covered), 16, int.MaxValue);

    static void AssertNoSurvivor(WindowPixels frame)
    {
        AssertScene(frame, (_, _) => false);
        for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
                Assert.False(frame.At(x, y).SequenceEqual(SurvivorPixel), $"The old colour is left at {x}, {y}.");
    }

    const int PreviewSize = 48;

    static Rect PreviewPlace(int width) => new(width - PreviewSize - 4, 4, PreviewSize, PreviewSize);

    static void AssertPreview(WindowPixels frame, byte[] preview)
    {
        var place = PreviewPlace(frame.Width);
        AssertScene(frame, (x, y) => Inside(place, x, y));
        for (int y = 0; y < PreviewSize; y++)
            Assert.Equal(preview.AsSpan(y * PreviewSize * 4, PreviewSize * 4).ToArray(),
                frame.Rgba.AsSpan(((y + (int)place.Y) * frame.Width + (int)place.X) * 4, PreviewSize * 4).ToArray());
    }

    [SupportedOSPlatform("macos")]
    static byte[] DrawWithPreview(WindowSceneRun run, AppWindow window, RendererKind renderer)
    {
        using var preview = OpenPreview(window, renderer);
        var box = preview.Scene.LoadMesh(MeshPrimitives.Box(1.6f));
        void Capture(int frame) => preview.Capture(scene =>
            scene.Draw(box, Matrix4x4.CreateRotationY(frame * .3f), new Color(.9f, .6f, .1f)));

        for (int frame = 0; frame < 4; frame++)
        {
            Action<int>? before = frame % 2 == 0 ? Capture : null, inside = frame % 2 == 0 ? null : Capture;
            run.Draw(frame, (batch, target) => batch.Draw(preview.Texture, PreviewPlace(target.Width), Color.White),
                before, inside);
            Assert.Equal(renderer, preview.Scene.LastFrameRenderer);
        }
        return preview.ReadbackRgba();
    }

    internal static Render3DPreview OpenPreview(AppWindow window, RendererKind renderer)
    {
        // A preview takes its renderer from the environment only.
        Environment.SetEnvironmentVariable("KE_RENDERER", renderer == RendererKind.Native ? "native" : "managed");
        var preview = new Render3DPreview(window, PreviewSize, PreviewSize);
        preview.Scene.Post.TransparentBackground = false;
        preview.Scene.Post.Background = BackgroundMode.Solid;
        preview.Scene.Post.BackgroundColor = new Color(.5f, .1f, .3f);
        preview.Scene.Camera.Frame(Vector3.Zero, new Vector3(1.2f));
        return preview;
    }

    [SupportedOSPlatform("macos")]
    static WindowPixels DrawAcrossSceneLifetimes(MetalWindowFrameFixture fixture, WindowSceneRun run, AppWindow window,
        RendererKind renderer, string host)
    {
        run.Draw(0, Hud(run.White));
        WindowSceneRun.Close(new Render3DSurface(window, WindowSceneRun.Shadows(), renderer), renderer);
        run.Draw(1, Hud(run.White));

        var device = (CppMetalDevice)window.GpuDevice;
        MetalWindowFrameFixture.CommandHold? hold = null;
        void Release() => Interlocked.Exchange(ref hold, null)?.Dispose();
        using var leaving = new WindowSceneRun(fixture, window, renderer, host);
        using var completion = device.Factory.CreateFence();
        using var last = device.Factory.CreateCommandList();
        try
        {
            leaving.Draw(0, Hud(leaving.White), beforeRecord: commands => hold = fixture.HoldCommands(device, commands));
            last.Begin();
            last.End();
            device.Submit(last, completion);
            Assert.False(completion.Signaled);
            // Disposal waits for the GPU, so the held frame has to finish while it does.
            using var release = new Timer(_ => Release(), null, 250, Timeout.Infinite);
            WindowSceneRun.Close(leaving.Surface, renderer);
            Assert.True(completion.Signaled);
        }
        finally { Release(); }
        run.Draw(2, Hud(run.White));
        return Assert.Single(leaving.Read());
    }

    [SupportedOSPlatform("macos")]
    static void VerifyNativeSceneClose(MetalWindowFrameFixture fixture, string host)
    {
        var closed = new List<IReadOnlyList<WindowPixels>>();
        foreach (var renderer in new[] { RendererKind.Managed, RendererKind.Native, RendererKind.Native })
        {
            var window = WindowSceneHost.Open(fixture, host);
            var device = (CppMetalDevice)window.GpuDevice;
            ulong identity = device.Identity;
            var run = new WindowSceneRun(fixture, window, renderer, host);
            run.Draw(0, Hud(run.White));
            run.Draw(1, Hud(run.White));
            closed.Add(run.Read());
            run.Draw(2, Hud(run.White));
            run.CloseWindow();
            Assert.Equal(khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, NativePresentationStatus(identity));
        }
        CompareFrames($"window_close_{host}", closed[0], closed[1]);
        CompareFrames($"window_reopened_{host}", closed[0], closed[2]);
    }

    /// <summary>Prints a child's comparisons for the parent's log.</summary>
    sealed class ChildOutput : ITestOutputHelper
    {
        public void WriteLine(string message) => Console.WriteLine(message);
        public void WriteLine(string format, params object[] args) => Console.WriteLine(format, args);
    }
}

internal sealed class MetalWindowFixtureTheoryAttribute : TheoryAttribute
{
    public MetalWindowFixtureTheoryAttribute() => Skip = new MetalWindowFixtureFactAttribute().Skip;
}
