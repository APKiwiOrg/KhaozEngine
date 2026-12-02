using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class TemporalDetailGateWiringTests
{
    [Theory]
    [InlineData(TemporalUpscale.Native, "classify-store", "original")]
    [InlineData(TemporalUpscale.Quality, "classify", "original")]
    [InlineData(TemporalUpscale.Native, "resolve", "original")]
    [InlineData(TemporalUpscale.Native, "update", "copy-up")]
    [InlineData(TemporalUpscale.Native, "debug", "original")]
    [InlineData(TemporalUpscale.Native, "probe", "original")]
    public void Fine_submits_the_program_chosen_for_its_diagnostic_role(TemporalUpscale upscale, string pass, string variant)
    {
        using var rig = new HeadlessSceneRig(historyDetail: TemporalHistoryDetail.Fine);
        rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        rig.Scene.Post.Temporal.Upscale = upscale;
        if (pass == "debug") rig.Scene.DebugView = SceneDebugView.Shimmer;
        if (pass == "probe") rig.Scene.RequestTemporalCounts();
        rig.Scene.InstallTemporalResolveForTests((role, usesVisibility) =>
        {
            if (role == TemporalProgramRole.DetailUpdate && pass == "update")
                return new TemporalProgramChoice(TemporalDetailFixturePrograms.Get(pass, variant), usesVisibility);
            return TemporalDetailFixturePrograms.GateChoice(role, usesVisibility, TemporalDetailGate.Original);
        });
        using var recorder = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
        rig.Frame(commands: recorder);
        var draw = Assert.Single(recorder.Steps!, step =>
            (step.Pipeline as FakePipeline)?.Request?.Program is { } program
            && program.Id == TemporalDetailFixturePrograms.Prefix + pass && program.Variant == variant);
        if (pass is "debug" or "probe")
        {
            var history = rig.Scene.TemporalHistory;
            Assert.Same(history.DetailStore!.ReadSet(history.WriteIndex), pass == "debug" ? draw.Set2 : draw.Set1);
        }
    }
}
