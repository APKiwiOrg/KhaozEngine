using System;
using System.Linq;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class ContactTerrainColumnCacheTests
{
    static ContactTerrainHeightBand Band => new(new(0, 0, 0.5f), new(1, 0, 0.5f), 0.25);

    [Fact]
    public void PreparedColumnRechecksASlopedOverlapWithTheCurrentBodyHeight() => RechecksObstruction(upright: false);

    [Fact]
    public void PreparedColumnRechecksAnUprightIntervalWithTheCurrentBodyHeight() => RechecksObstruction(upright: true);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void OverBudgetColumnKeepsTheColdVerdictWithoutRetainingGeometry(bool tallBody, bool expected)
    {
        var evidence = Evidence(1, ContactTerrainColumnCache.MaxObstaclesPerColumn + 2, upright: false, lowerLast: true);
        var cache = new ContactTerrainColumnCache(evidence, default);
        int bodyHeight = tallBody ? 3 : 1;
        Assert.Equal(expected, ContactTerrainDropCorridor.CertifyColumn(evidence, 0, 0, -1, 0, bodyHeight, default));
        Assert.Equal(expected, cache.Certify(0, 0, -1, 0, bodyHeight, Band));
        Assert.False(cache.Contains(0, 0));
    }

    [Fact]
    public void PreparationBudgetLeavesLaterObstructedColumnsOnTheColdPath()
    {
        const int perColumn = ContactTerrainColumnCache.MaxObstaclesPerColumn;
        const int admitted = ContactTerrainColumnCache.MaxObstaclesPerPreparation / perColumn;
        var evidence = Evidence(admitted + 1, perColumn, upright: true);
        var cache = new ContactTerrainColumnCache(evidence, default);
        for (int x = 0; x < admitted; x++)
        {
            Assert.True(cache.Certify(x, 0, -1, 0, 1, Band));
            Assert.True(cache.Contains(x, 0));
        }

        Assert.True(ContactTerrainDropCorridor.CertifyColumn(evidence, admitted, 0, -1, 0, 1, default));
        Assert.True(cache.Certify(admitted, 0, -1, 0, 1, Band));
        Assert.False(cache.Contains(admitted, 0));
    }

    static void RechecksObstruction(bool upright)
    {
        var evidence = Evidence(1, 1, upright);
        var cache = new ContactTerrainColumnCache(evidence, default);
        Assert.True(cache.Certify(0, 0, -1, 0, 1, Band));
        Assert.True(cache.Contains(0, 0));
        Assert.False(ContactTerrainDropCorridor.CertifyColumn(evidence, 0, 0, -1, 0, 3, default));
        Assert.False(cache.Certify(0, 0, -1, 0, 3, Band));
    }

    static PhysicsNavDescentEvidence Evidence(int width, int obstacles, bool upright, bool lowerLast = false)
    {
        var faces = new DescentFace[obstacles + 1];
        faces[0] = new(new("ground", 0, 0), new("world", "ground"), true, PhysicsEvidenceKind.Triangle,
            [new(-1, 0, -1), new(-1, 0, 4 * width), new(4 * width, 0, -1)], default, 0, 0);
        for (int i = 1; i < faces.Length; i++)
        {
            int y = lowerLast && i != obstacles ? 4 : 2;
            PhysicsEvidencePoint[] points = upright
                ? [new(0, y, 0.5), new(width, y + 1, 0.5), new(width, y, 0.5)]
                : [new(0.25, y, 0.25), new(0.25, y + 1, 0.75), new(0.75, y, 0.25)];
            faces[i] = new(new("obstacle", i, 0), new("world", "obstacle"), false, PhysicsEvidenceKind.Triangle,
                points, default, 0, 0);
        }

        var options = new PhysicsNavBakeOptions(0, 0, width, 1, 1, 10, 14, MathF.PI / 4, width, width);
        var starts = Enumerable.Range(0, width + 1).Select(x => x * faces.Length).ToArray();
        var columns = Enumerable.Range(0, width * faces.Length).Select(i => new DescentColumnFace(i % faces.Length, 0)).ToArray();
        var coverage = Enumerable.Repeat(DescentCoverage.Complete, width).ToArray();
        return new(options, width, 1, faces, starts, columns, coverage, [], faces.Select(_ => Array.Empty<int>()).ToArray());
    }
}
