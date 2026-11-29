using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Diagnostics;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class PostProgramWiringTests
{
    public static TheoryData<string, string[]> ChainSettings => new()
    {
        { "defaults", [PostProgramIds.Blit] },
    };

    [Theory, MemberData(nameof(ChainSettings))]
    public void Each_post_pass_draws_with_its_bundled_program(string settingsName, string[] expectedProgramIds)
    {
        using var rig = new HeadlessSceneRig();
        List<RecordingGpuCommandList.Command> trace = [];
        using var commands = new RecordingGpuCommandList(rig.Device.Factory.CreateCommandList()) { CommandTrace = trace };
        var blit = new BlitPassDraws(trace);
        rig.Scene.PassObserver = blit;
        rig.Frame(commands: commands);

        var programIds = trace
            .Where(command => command.Kind == "draw")
            .Select(command => (command.Pipeline as FakePipeline)?.Request?.ProgramId)
            .OfType<string>()
            .ToHashSet();
        Assert.True(programIds.IsSupersetOf(expectedProgramIds),
            $"Post settings '{settingsName}' did not draw: {string.Join(", ", expectedProgramIds.Except(programIds))}.");
        Assert.NotEmpty(blit.Draws);
        Assert.All(blit.Draws, draw => Assert.Equal(PostProgramIds.Blit, (draw.Pipeline as FakePipeline)?.Request?.ProgramId));
    }

    sealed class BlitPassDraws(List<RecordingGpuCommandList.Command> trace) : IRenderPassObserver
    {
        const string PassId = "post.blit";
        int _start;

        internal List<RecordingGpuCommandList.Command> Draws { get; } = [];

        public void BeginPass(IGpuCommandList commands, RenderPassKey key)
        {
            if (key.Id == PassId) _start = trace.Count;
        }

        public void EndPass(IGpuCommandList commands, RenderPassKey key)
        {
            if (key.Id == PassId)
                Draws.AddRange(trace.Skip(_start).Where(command => command.Kind == "draw"));
        }

        public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
        public void BeginCpuPhase(string id) { }
        public void EndCpuPhase(string id) { }
    }
}
