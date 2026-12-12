using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Movement.CornerFeatureOracle;
using static KhaozEngine.Tests.Movement.CornerFeatureControlScene;

namespace KhaozEngine.Tests.Movement;

public class LowLipFeaturePolicyControls
{
    // Catches blanket completion, omitted incidence, incorrect front-side topology, or curved-leaf fallback.
    [Theory]
    [InlineData("open")]
    [InlineData("convex")]
    [InlineData("concave")]
    [InlineData("competing")]
    [InlineData("underside")]
    [InlineData("wall")]
    [InlineData("dome")]
    [InlineData("unsupported-compound")]
    public void InstalledFiniteNeighborhoodHasTheIndependentlyRequiredCorrespondence(string fixture)
    {
        using var scene = new CornerFeatureControlScene(fixture);
        CapsuleFeatureResult result = scene.AssertCorrespondence(out CapsuleIncidentFace[] faces);
        if (!scene.ExpectedEligibility) return;

        int supporting = 0;
        for (int i = 0; i < result.Written; i++)
        {
            R normalY = R.From(faces[i].Normal.Y), error = R.From(faces[i].NormalError);
            Assert.True(normalY - error >= R.Zero,
                "Every actual incident face must prove a nonnegative upward derivative, including exact zero at the wall.");
            if (normalY - error >= R.From(0.9f)) supporting++;
        }
        Assert.Equal(1, supporting);
        Assert.True(R.From(result.SeparationNormal.Y) - R.From(result.NormalError) >= R.From(0.9f));
        if (fixture == "convex") Assert.Equal(2, result.Written);
    }

    [Fact]
    public void ActualConvexEdgeCallerCapacityRefusesAtomically()
    {
        // Catches publication of the first face when the actual two-face edge does not fit.
        using var scene = new CornerFeatureControlScene("convex");
        CapsuleIncidentFace[] faces = Sentinels(1), original = (CapsuleIncidentFace[])faces.Clone();
        CapsuleFeatureResult result = scene.Query(faces);
        AssertRefused(result, faces, original, CapsuleFeatureStatus.CapacityExceeded, required: 2);
        scene.Lease.AssertCurrent();
    }
}
