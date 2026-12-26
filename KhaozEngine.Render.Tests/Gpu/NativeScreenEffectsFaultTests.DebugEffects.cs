using System.Numerics;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData("depth vertex", DelayBufferFailure, 1)]
    [InlineData("depth uniform", DelayBufferFailure, 2)]
    [InlineData("fill vertex", DelayBufferFailure, 1)]
    [InlineData("fill uniform", DelayBufferFailure, 2)]
    [InlineData("depth pipeline", DelayPipelineFailure, 1)]
    [InlineData("fill pipeline", DelayPipelineFailure, 1)]
    [InlineData("depth grown", DelayBufferFailure, 1)]
    [InlineData("fill grown", DelayBufferFailure, 1)]
    public void RefusedDebugEffectKeepsTheRecordedFrameAndRetries(string stage, byte fault, int creation)
    {
        bool fills = stage.StartsWith("fill ", System.StringComparison.Ordinal);
        bool growth = stage.EndsWith(" grown", System.StringComparison.Ordinal);
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 64);
        var scene = rig.Scene;
        scene.Camera.Frame(Vector3.Zero, new Vector3(5, 3, 5));
        rig.Record();
        if (growth) rig.Record(DrawSmall);
        var previous = rig.Pixels();
        var live = (rig.Live(), rig.LiveBuffers());

        scene.Begin();
        NativeRendererDebugEffectsTests.DrawQueues(scene, Vector3.Zero, grown: growth, fills: fills, lines: !fills);
        Assert.False(rig.TryRecordView(fault, creation));
        Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        Assert.Equal(previous, rig.Pixels());

        if (growth)
        {
            rig.Record(DrawSmall);
            Assert.Equal(previous, rig.Pixels());
            Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        }

        rig.Record(target => NativeRendererDebugEffectsTests.DrawQueues(target,
            Vector3.Zero, grown: growth, fills: fills, lines: !fills));
        Assert.NotEqual(previous, rig.Pixels());
        if (growth) Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
        rig.Close();

        void DrawSmall(KhaozEngine.Render3D.Scene3D target) =>
            NativeRendererDebugEffectsTests.DrawQueues(target, Vector3.Zero, grown: false, fills: fills, lines: !fills);
    }
}
