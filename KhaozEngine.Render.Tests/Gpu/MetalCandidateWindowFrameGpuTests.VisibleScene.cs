using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests
{
    const string GameScene = "native-visible";

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task AGameWithoutASystemWindowDrawsNativeLikeManaged() => RunGame(WindowSceneHost.Layer);

    [MetalVisibleWindowTheory]
    [InlineData("silk")]
    [InlineData("native")]
    [Trait("Category", "MetalWindowQualification")]
    public Task AGameInAVisibleWindowDrawsNativeLikeManaged(string host) => RunGame(host);

    async Task RunGame(string host) => output.WriteLine(await Run($"{GameScene}:{host}",
        MetalWindowFixtureFactAttribute.Fixture, sdlHost: host == "native", hidden: false));

    [SupportedOSPlatform("macos")]
    static void VerifyGameScene(MetalWindowFrameFixture fixture, string host)
    {
        string? folder = MetalVisibleWindowTheoryAttribute.Folder;
        if (host != WindowSceneHost.Layer && folder is null)
            throw new InvalidOperationException($"Set {MetalVisibleWindowTheoryAttribute.Variable} before a run that shows a window.");

        var managed = PlayGame(fixture, host, RendererKind.Managed, out var managedRun);
        var native = PlayGame(fixture, host, RendererKind.Native, out var nativeRun);
        var compared = managed.ToDictionary(frame => frame.Key, frame => PairedPixelComparison.Compare(0, 0,
            frame.Value.Rgba, native[frame.Key].Rgba, frame.Value.Width, frame.Value.Height));
        if (folder is not null)
        {
            foreach (var (kind, frames) in new[] { ("managed", managed), ("native", native) })
                foreach (var (name, frame) in frames)
                    GoldenCompare.WriteEvidence(folder, name, host, kind, frame.Rgba, frame.Width, frame.Height);
            File.WriteAllText(Path.Combine(folder, $"result.{host}.json"), JsonSerializer.Serialize(new
            {
                host, managed = managedRun, native = nativeRun,
                frames = compared.Select(entry => new
                {
                    name = entry.Key, managed[entry.Key].Width, managed[entry.Key].Height,
                    SamePacket = managed[entry.Key].Digest == native[entry.Key].Digest,
                    entry.Value.MaxChannelDifference, entry.Value.PixelsAboveOne, SamePixels = entry.Value.Passed,
                }),
            }, new JsonSerializerOptions { WriteIndented = true }));
        }

        Assert.Equal(["last", "moving", "resized"], managed.Keys.Order());
        Assert.True(managed["resized"].Width > managed["moving"].Width);
        Assert.NotEqual(managed["resized"].Rgba, managed["last"].Rgba);
        foreach (var (name, frame) in managed)
        {
            AssertScene(frame, (_, _) => false);
            PairedPixelComparison.AssertWithinBar(frame.Digest, native[name].Digest, frame.Rgba, native[name].Rgba,
                frame.Width, frame.Height, $"game_{name}_{host}", "metal-window", folder ?? GoldenCompare.EvidenceDir(), new ChildOutput());
        }
        foreach (var run in new[] { managedRun, nativeRun })
        {
            Console.WriteLine(run);
            Assert.Equal(WindowSceneGame.Frames, run.Drawn);
            Assert.InRange(run.Presents, WindowSceneGame.Frames / 2u, ulong.MaxValue);
        }
    }

    [SupportedOSPlatform("macos")]
    static Dictionary<string, WindowPixels> PlayGame(MetalWindowFrameFixture fixture, string host, RendererKind renderer,
        out GameRun result)
    {
        long started = Stopwatch.GetTimestamp();
        Environment.SetEnvironmentVariable("KE_RENDERER", renderer.ToString());
        var options = WindowSceneGame.Options();
        options.GraphicsBackendPreference = GpuBackendKind.MetalNative;
        GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
        if (host == WindowSceneHost.Layer)
            options.WindowFactory = _ => WindowSceneHost.Open(fixture, host, WindowSceneGame.Width, WindowSceneGame.Height);
        using var game = new WindowSceneGame(options, renderer,
            device => ((CppMetalDevice)device).ReadPresentation().acquisitions != 0,
            frame => frame switch { 50 => "moving", 75 => "resized", 115 => "last", _ => null });
        game.Run();
        var device = (CppMetalDevice)game.Device;
        device.WaitForIdle();
        var presentation = device.ReadPresentation();
        // The system reports a shown drawable late or never, so this only records what it said.
        var receipt = fixture.Receipt(device);
        for (int wait = 0; wait < 50 && receipt.PresentedCallback == 0; wait++)
        {
            Thread.Sleep(10);
            receipt = fixture.Receipt(device);
        }
        result = new(renderer.ToString(), game.DrawnFrames, presentation.acquisitions, presentation.presents,
            receipt.PresentedTime, Stopwatch.GetElapsedTime(started).TotalSeconds);
        return game.Captured;
    }

    sealed record GameRun(string Renderer, int Drawn, ulong Acquisitions, ulong Presents, double LastPresentedTime,
        double Seconds);
}

internal sealed class MetalVisibleWindowTheoryAttribute : TheoryAttribute
{
    internal const string Variable = "KE_METAL_VISIBLE_WINDOW_DIR";

    /// <summary>The folder for the captures, which also allows a run to show windows.</summary>
    internal static string? Folder => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder ? folder : null;

    public MetalVisibleWindowTheoryAttribute() => Skip = new MetalWindowFixtureFactAttribute().Skip
        ?? (Folder is null ? "Requires KE_METAL_VISIBLE_WINDOW_DIR, because it shows windows." : null);
}
