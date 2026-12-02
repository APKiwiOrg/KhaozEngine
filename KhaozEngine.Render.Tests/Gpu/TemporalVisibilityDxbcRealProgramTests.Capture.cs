using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class TemporalVisibilityDxbcRealProgramTests
{
    [Fact]
    public void BundledCaptureRosterCoversProductionAndBothDecisionWitnesses()
    {
        var expected = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly).Programs
            .Where(program => program.Id.StartsWith("temporal.", StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant))
            .Append(("temporalVisibilityProbe.decision", ""))
            .Append(("temporalVisibilityProbe.decisionSlow", ""));
        var captured = TemporalDxbcCapture.Roster().ToArray();
        Assert.Equal(expected.Order(), captured.Order());

        var nativeSignatures = D3D11FxcValidationTests.TemporalSignatures()
            .Select(row => ((string)row[0], (string)row[1])).ToHashSet();
        Assert.All(captured, key => Assert.Contains(key, nativeSignatures));
    }
}
