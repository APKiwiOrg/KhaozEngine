using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact]
    public void CoplanarNeighbourCertificateMatchesKernel()
    {
        var kernel = new SupportSegmentPolygon();
        int positive = 0, negative = 0, fallback = 0;
        foreach (Vector3 centre in new[] { Vector3.Zero, LiftedCentre })
        {
            SupportPolygon polygon = Installed([new(-0.75f, 0.5f, -0.5f), new(0.625f, 0.5f, -0.25f),
                new(-0.125f, 0.5f, 0.875f)], centre);
            double y = polygon.Vertices[0].Y.Value;
            foreach ((_, float x, float z) in BoundarySamples(polygon))
                foreach (double height in new[] { 0.125, 0.25, 0.2501f })
                {
                    FeaturePoint start = Represented(x, y + height, z);
                    FeaturePoint direction = FeaturePoint.Exact(new(0, 0.01f, 0));
                    GeometrySign actual = SupportPlanarNeighbour.Contact(polygon, start, direction, 0.25f, 0.0001f);
                    bool expected = ExhaustiveContact(kernel, polygon, start, direction, 0.25f);
                    if (actual == GeometrySign.Unresolved) fallback++;
                    else
                    {
                        Assert.Equal(expected, actual == GeometrySign.Positive);
                        positive += actual == GeometrySign.Positive ? 1 : 0;
                        negative += actual == GeometrySign.Negative ? 1 : 0;
                    }
                }
            // Sweep edge-interior and vertex disc tangencies, with represented steps on each side.
            foreach (double x in new[] { -1d, -0.8, -0.75, -0.5, 0, 0.5, 0.75, 1 })
                foreach (double z in new[] { -1d, -0.5, 0, 0.5, 1 })
                {
                    FeaturePoint start = Represented(x, y + 0.25, z);
                    FeaturePoint direction = FeaturePoint.Exact(new(0, 0.01f, 0));
                    GeometrySign actual = SupportPlanarNeighbour.Contact(polygon, start, direction, 0.25f, 0.0001f);
                    if (actual == GeometrySign.Unresolved) continue;
                    Assert.Equal(ExhaustiveContact(kernel, polygon, start, direction, 0.25f), actual == GeometrySign.Positive);
                    negative += actual == GeometrySign.Negative ? 1 : 0;
                }
        }
        Assert.True(positive > 0 && negative > 0 && fallback > 0,
            $"{positive} positive, {negative} negative, {fallback} fallback.");

        SupportPolygon square = World([(-1, 0, -1), (1, 0, -1), (1, 0, 1), (-1, 0, 1)]);
        double reach = 0.25 + (double)0.0001f;
        foreach (double gap in new[] { 0d, 0.125, 0.25 })
        {
            double distance = Math.Sqrt(reach * reach - gap * gap);
            foreach ((double x, double z) in new[] { (1 + distance, 0d),
                (1 + distance / Math.Sqrt(2), 1 + distance / Math.Sqrt(2)) })
                foreach (double offset in new[] { Math.BitDecrement(x), x, Math.BitIncrement(x) })
                {
                    FeaturePoint start = Represented(offset, gap, z);
                    FeaturePoint direction = FeaturePoint.Exact(new(0, 0.01f, 0));
                    GeometrySign verdict = SupportPlanarNeighbour.Contact(square, start, direction, 0.25f, 0.0001f);
                    if (verdict != GeometrySign.Unresolved)
                        Assert.Equal(ExhaustiveContact(kernel, square, start, direction, 0.25f),
                            verdict == GeometrySign.Positive);
                }
        }
        foreach (FeaturePoint direction in new[] { Represented(0.01, 0.01, 0), Represented(0, -0.01, 0),
            Represented(0, 0, 0), Represented(0, double.Epsilon, 0) })
            Assert.Equal(GeometrySign.Unresolved, SupportPlanarNeighbour.Contact(square, Represented(1.1, 0.125, 0),
                direction, 0.25f, 0.0001f));
        using (SupportReferenceEvaluation.Begin())
            Assert.Equal(GeometrySign.Unresolved, SupportPlanarNeighbour.Contact(square, Represented(1.1, 0.125, 0),
                Represented(0, 0.01f, 0), 0.25f, 0.0001f));
    }

    static object MeshForm(InstalledSupportMeshWorldCache cache, StaticHandle owner, int id) =>
        cache.PublishedFormForTests(owner, id);

    static InstalledSupportMeshWorldCache MeshForms(BepuPhysicsWorld world) =>
        (world.InstalledSupportGeometryForTests)
        .MeshWorldForms;
}
