using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Diagnostics;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class PostProgramWiringTests
{
    const string GradeProgramId = "post.tonemap/grade";

    static readonly Dictionary<string, string[]> PassPrograms = new(StringComparer.Ordinal)
    {
        ["post.blit"] = [PostProgramIds.Blit],
        ["post.tonemap"] = [PostProgramIds.Tonemap],
        ["post.tonemap-grade"] = [GradeProgramId],
        ["post.bloom.bright"] = [PostProgramIds.BloomBright],
        ["post.bloom.horizontal"] = [PostProgramIds.BloomBlur],
        ["post.bloom.vertical"] = [PostProgramIds.BloomBlur],
        ["post.bloom.composite"] = [PostProgramIds.BloomComposite],
        ["post.edge"] = [PostProgramIds.Edge],
        ["temporal.outline-inputs"] = [PostProgramIds.EdgeTemporal],
        ["post.fxaa"] = [PostProgramIds.Fxaa],
        ["post.quantize"] = [PostProgramIds.Palette],
        ["post.distortion-apply"] = [PostProgramIds.DistortionApply],
        ["display.transition"] = [PostProgramIds.TransitionSolid, PostProgramIds.TransitionCrossfade],
        ["display.debug"] = [PostProgramIds.MotionVectorsView],
    };

    public static TheoryData<string, string[]> ChainSettings => new()
    {
        { "defaults", [PostProgramIds.Blit, PostProgramIds.Tonemap] },
        { "hdr-off", [PostProgramIds.Blit] },
        { "color-grade", [PostProgramIds.Blit, GradeProgramId] },
        { "bloom", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.BloomBright,
            PostProgramIds.BloomBlur, PostProgramIds.BloomComposite] },
        { "outline", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.Edge] },
        { "temporal-outline", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.EdgeTemporal] },
        { "fxaa", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.Fxaa] },
        { "quantize", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.Palette] },
        { "distortion", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.DistortionApply] },
        { "hard-blink", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.TransitionSolid] },
        { "camera-dissolve", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.TransitionCrossfade] },
        { "motion-vectors", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.MotionVectorsView] },
    };

    [Theory, MemberData(nameof(ChainSettings))]
    public void Each_post_pass_draws_with_its_bundled_program(string settingsName, string[] expectedProgramIds)
    {
        using var rig = new HeadlessSceneRig();
        Action<Scene3D>? draw = null;
        if (settingsName == "hdr-off")
            rig.Scene.Post.Hdr.Enabled = false;
        if (settingsName == "color-grade")
            rig.Scene.Post.ColorGrade.Look = new ColorGradeLut(new Vector3[ColorGradeLut.SampleCount]);
        if (settingsName == "bloom")
            rig.Scene.Post.Bloom.Enabled = true;
        if (settingsName is "outline" or "temporal-outline")
        {
            rig.Scene.Post.Outline = true;
            rig.Scene.Post.Quality.AntiAliasing = settingsName == "temporal-outline" ? AntiAliasing.Temporal : AntiAliasing.Off;
        }
        if (settingsName == "fxaa")
            rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
        if (settingsName == "quantize")
            rig.Scene.Post.Quantize = true;
        if (settingsName == "distortion")
            draw = scene => scene.DrawDistortion(new DistortionSprite { Position = Vector3.UnitY, Size = 1f, Strength = 0.5f });
        if (settingsName == "motion-vectors")
            rig.Scene.DebugView = SceneDebugView.MotionVectors;
        if (settingsName is "hard-blink" or "camera-dissolve")
        {
            if (settingsName == "camera-dissolve") rig.Frame();
            IScreenTransition transition = settingsName == "hard-blink" ? new HardBlink() : new CameraDissolve();
            transition.Begin();
            rig.Scene.ScreenTransition = transition;
        }

        List<RecordingGpuCommandList.Command> trace = [];
        using var commands = new RecordingGpuCommandList(rig.Device.Factory.CreateCommandList()) { CommandTrace = trace };
        var post = new PostPassDraws(trace);
        rig.Scene.PassObserver = post;
        rig.Frame(draw, commands: commands);

        foreach (var (pass, programs) in PassPrograms)
        {
            var draws = post.DrawOwners.Where(entry => entry.Value == pass).Select(entry => trace[entry.Key]);
            AssertDrawPrograms(pass, draws, programs.Intersect(expectedProgramIds, StringComparer.Ordinal).ToArray());
        }

        var postPrograms = PassPrograms.Values.SelectMany(programs => programs).ToHashSet(StringComparer.Ordinal);
        for (int index = 0; index < trace.Count; index++)
        {
            var command = trace[index];
            if (command.Kind != "draw" || ProgramId(command) is not { } id || !postPrograms.Contains(id)) continue;

            post.DrawOwners.TryGetValue(index, out string? owner);
            Assert.True(owner is not null && PassPrograms.TryGetValue(owner, out string[]? programs) && programs.Contains(id),
                $"Draw {index} used {id} in {owner ?? "<no pass>"}.");
        }
    }

    static void AssertDrawPrograms(string pass, IEnumerable<RecordingGpuCommandList.Command> draws, string[] expectedIds)
    {
        HashSet<string?> observedIds = draws.Select(ProgramId).ToHashSet();
        Assert.True(observedIds.SetEquals(expectedIds),
            $"{pass}: expected program IDs [{string.Join(", ", expectedIds)}], observed [{string.Join(", ", observedIds.Select(id => id ?? "<unbundled>"))}].");
    }

    static string? ProgramId(RecordingGpuCommandList.Command draw) => (draw.Pipeline as FakePipeline)?.Request?.ProgramId;

    sealed class PostPassDraws(List<RecordingGpuCommandList.Command> trace) : IRenderPassObserver
    {
        readonly Stack<RenderPassKey> _passes = new();
        int _nextCommand;

        internal Dictionary<int, string> DrawOwners { get; } = [];

        public void BeginPass(IGpuCommandList commands, RenderPassKey key)
        {
            CaptureDraws();
            _passes.Push(key);
        }

        public void EndPass(IGpuCommandList commands, RenderPassKey key)
        {
            CaptureDraws();
            _passes.Pop();
        }

        void CaptureDraws()
        {
            if (_passes.TryPeek(out var pass))
                for (int index = _nextCommand; index < trace.Count; index++)
                    if (trace[index].Kind == "draw") DrawOwners.Add(index, pass.Id);
            _nextCommand = trace.Count;
        }

        public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
        public void BeginCpuPhase(string id) { }
        public void EndCpuPhase(string id) { }
    }
}
