using System;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public sealed class DescentColumnOverlapTests
{
    [Theory]
    [InlineData(7d / 1024, true)]
    [InlineData(8d / 1024, true)]
    [InlineData(9d / 1024, false)]
    [InlineData(0.05d, false)]
    public void TheAuthoredReachMustExceedThatFacesDrift(double reach, bool strip)
    {
        const float drift = 1f / 128;
        var authored = CrossingColumn(reach);
        var represented = Array.ConvertAll(authored, point => point with { X = point.X + drift / 2 });
        Assert.Equal(strip, DescentColumnOverlap.IsStrip(Triangle(represented, authored, drift), 0, 0, 1));
    }

    [Fact]
    public void ASlantwiseStripNeedsAnEdgeNormalToExposeItsWidth()
    {
        const float drift = 1f / 128;
        PhysicsEvidencePoint[] authored = [new(-1, 0, -1), new(2, 0, 2), new(2, 1, 2 + drift / 2)];
        Assert.True(DescentColumnOverlap.IsStrip(Triangle(authored, authored, drift), 0, 0, 1));
    }

    [Fact]
    public void AVerticalAuthoredTriangleCanAcquirePositiveInstalledArea()
    {
        const float drift = 1f / 128;
        PhysicsEvidencePoint[] authored = [new(.25, 0, .25), new(.25, 1, .25), new(.75, 0, .75)];
        PhysicsEvidencePoint[] represented = [authored[0], authored[1] with { X = .25 + drift / 2 }, authored[2]];
        Assert.True(DescentColumnOverlap.IsStrip(Triangle(represented, authored, drift), 0, 0, 1));
    }

    [Theory]
    [InlineData(0d, true)]
    [InlineData(1d / 1024, false)]
    public void ExactFacesUsePositiveAreaWithoutACutoff(double reach, bool strip)
    {
        Assert.Equal(strip, DescentColumnOverlap.IsStrip(Triangle(CrossingColumn(reach)), 0, 0, 1));
    }

    static PhysicsEvidencePoint[] CrossingColumn(double reach) =>
        [new(reach, 0, 0), new(reach, 1, 1), new(-1, 0, .5)];

    static DescentFace Triangle(PhysicsEvidencePoint[] represented, PhysicsEvidencePoint[]? authored = null, float drift = 0) =>
        new(default, default, true, PhysicsEvidenceKind.Triangle, represented, default, 0, 0)
        {
            AuthoredDriftMetres = drift,
            Installed = authored is null ? null : new(0, 0, authored),
        };
}
