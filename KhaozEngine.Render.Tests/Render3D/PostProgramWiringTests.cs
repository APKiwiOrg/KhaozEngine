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

    public static TheoryData<string, string[]> ChainSettings => new()
    {
        { "defaults", [PostProgramIds.Tonemap] },
        { "hdr-off", [] },
        { "color-grade", [GradeProgramId] },
    };

    [Theory, MemberData(nameof(ChainSettings))]
    public void Each_post_pass_draws_with_its_bundled_program(string settingsName, string[] expectedToneProgramIds)
    {
        using var rig = new HeadlessSceneRig();
        if (settingsName == "hdr-off")
            rig.Scene.Post.Hdr.Enabled = false;
        if (settingsName == "color-grade")
            rig.Scene.Post.ColorGrade.Look = new ColorGradeLut(new Vector3[ColorGradeLut.SampleCount]);

        List<RecordingGpuCommandList.Command> trace = [];
        using var commands = new RecordingGpuCommandList(rig.Device.Factory.CreateCommandList()) { CommandTrace = trace };
        var post = new PostPassDraws(trace);
        rig.Scene.PassObserver = post;
        rig.Frame(commands: commands);

        AssertDrawPrograms(post.Blit, [PostProgramIds.Blit]);
        AssertDrawPrograms(post.Tone, expectedToneProgramIds);
        if (expectedToneProgramIds.Length == 0)
            Assert.DoesNotContain(trace, draw => draw.Kind == "draw" && ProgramId(draw) is PostProgramIds.Tonemap or GradeProgramId);
    }

    static void AssertDrawPrograms(IEnumerable<RecordingGpuCommandList.Command> draws, string[] expectedIds)
    {
        HashSet<string?> observedIds = draws.Select(ProgramId).ToHashSet();
        Assert.True(observedIds.SetEquals(expectedIds),
            $"Expected program IDs [{string.Join(", ", expectedIds)}], observed [{string.Join(", ", observedIds.Select(id => id ?? "<unbundled>"))}].");
    }

    static string? ProgramId(RecordingGpuCommandList.Command draw) => (draw.Pipeline as FakePipeline)?.Request?.ProgramId;

    sealed class PostPassDraws(List<RecordingGpuCommandList.Command> trace) : IRenderPassObserver
    {
        int _start;

        internal List<RecordingGpuCommandList.Command> Blit { get; } = [];
        internal List<RecordingGpuCommandList.Command> Tone { get; } = [];

        List<RecordingGpuCommandList.Command>? DrawsFor(string id) => id switch
        {
            "post.blit" => Blit,
            "post.tonemap" or "post.tonemap-grade" => Tone,
            _ => null,
        };

        public void BeginPass(IGpuCommandList commands, RenderPassKey key)
        {
            if (DrawsFor(key.Id) is not null) _start = trace.Count;
        }

        public void EndPass(IGpuCommandList commands, RenderPassKey key)
        {
            DrawsFor(key.Id)?.AddRange(trace.Skip(_start).Where(command => command.Kind == "draw"));
        }

        public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
        public void BeginCpuPhase(string id) { }
        public void EndCpuPhase(string id) { }
    }
}
