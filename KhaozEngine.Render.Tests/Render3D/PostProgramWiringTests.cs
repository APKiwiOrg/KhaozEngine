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

    static readonly Dictionary<string, string> PassPrograms = new(StringComparer.Ordinal)
    {
        ["post.blit"] = PostProgramIds.Blit,
        ["post.tonemap"] = PostProgramIds.Tonemap,
        ["post.tonemap-grade"] = GradeProgramId,
        ["post.bloom.bright"] = PostProgramIds.BloomBright,
        ["post.bloom.horizontal"] = PostProgramIds.BloomBlur,
        ["post.bloom.vertical"] = PostProgramIds.BloomBlur,
        ["post.bloom.composite"] = PostProgramIds.BloomComposite,
        ["post.fxaa"] = PostProgramIds.Fxaa,
        ["post.quantize"] = PostProgramIds.Palette,
        ["post.distortion-apply"] = PostProgramIds.DistortionApply,
    };

    public static TheoryData<string, string[]> ChainSettings => new()
    {
        { "defaults", [PostProgramIds.Blit, PostProgramIds.Tonemap] },
        { "hdr-off", [PostProgramIds.Blit] },
        { "color-grade", [PostProgramIds.Blit, GradeProgramId] },
        { "bloom", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.BloomBright,
            PostProgramIds.BloomBlur, PostProgramIds.BloomComposite] },
        { "fxaa", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.Fxaa] },
        { "quantize", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.Palette] },
        { "distortion", [PostProgramIds.Blit, PostProgramIds.Tonemap, PostProgramIds.DistortionApply] },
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
        if (settingsName == "fxaa")
            rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
        if (settingsName == "quantize")
            rig.Scene.Post.Quantize = true;
        if (settingsName == "distortion")
            draw = scene => scene.DrawDistortion(new DistortionSprite { Position = Vector3.UnitY, Size = 1f, Strength = 0.5f });

        List<RecordingGpuCommandList.Command> trace = [];
        using var commands = new RecordingGpuCommandList(rig.Device.Factory.CreateCommandList()) { CommandTrace = trace };
        var post = new PostPassDraws(trace);
        rig.Scene.PassObserver = post;
        rig.Frame(draw, commands: commands);

        foreach (var (pass, program) in PassPrograms)
            AssertDrawPrograms(pass, post.Draws[pass], expectedProgramIds.Contains(program) ? [program] : []);

        var postPrograms = PassPrograms.Values.ToHashSet(StringComparer.Ordinal);
        AssertDrawPrograms("frame", trace.Where(command => command.Kind == "draw" && ProgramId(command) is { } id
            && postPrograms.Contains(id)), expectedProgramIds);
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
        int _start;

        internal Dictionary<string, List<RecordingGpuCommandList.Command>> Draws { get; } =
            PassPrograms.Keys.ToDictionary(pass => pass, _ => new List<RecordingGpuCommandList.Command>(), StringComparer.Ordinal);

        public void BeginPass(IGpuCommandList commands, RenderPassKey key)
        {
            if (Draws.ContainsKey(key.Id)) _start = trace.Count;
        }

        public void EndPass(IGpuCommandList commands, RenderPassKey key)
        {
            if (Draws.TryGetValue(key.Id, out var draws))
                draws.AddRange(trace.Skip(_start).Where(command => command.Kind == "draw"));
        }

        public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
        public void BeginCpuPhase(string id) { }
        public void EndCpuPhase(string id) { }
    }
}
