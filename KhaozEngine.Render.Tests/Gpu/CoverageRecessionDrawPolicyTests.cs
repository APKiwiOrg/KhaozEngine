using System.Linq;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class CoverageRecessionDrawPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coverage_vertices_and_carry_keep_precise_policy(bool temporal)
    {
        using var inert = new CoveragePublicationDevice();
        using var device = new CoverageRecessionObservedDevice(inert);
        using var scene = new CoverageRecessionNativeScene(device, new(4, 4), 1, true);
        scene.Scene.ForceTemporalForTests = temporal;
        using var list = device.Factory.CreateCommandList();
        for (int frame = 0; frame < 2; frame++)
        {
            scene.Prepare(frame);
            list.Begin(); scene.Render(list); list.End(); scene.Submission.Submit(list);
        }
        scene.AssertPublished();
        var coverage = device.CompiledGraphics.Values.Where(program =>
            program.Id.StartsWith("coverage.", System.StringComparison.Ordinal)).ToArray();
        Assert.Equal(BundledRender3DFragmentKeys.CoverageKeys().Select(key => key.Id).Distinct()
            .Where(id => temporal || !id.EndsWith("-motion", System.StringComparison.Ordinal)).Order(),
            coverage.Select(program => program.Id).Distinct().Order());
        Assert.All(coverage, program => Assert.True(program.VertexPreciseMath));
        var carry = device.CompiledCompute.Values.Where(program => program.Id.StartsWith("coverage.carry-", System.StringComparison.Ordinal)).ToArray();
        Assert.Equal(CoverageCarryKernelTests.ProgramIds, carry.Select(program => program.Id));
        Assert.All(carry, program => Assert.True(program.PreciseMath));
        Assert.All(device.GraphicsShaders, p => Assert.False(p.Options.PreciseMath));
    }
}
