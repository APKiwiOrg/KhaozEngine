using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.TileWorld.TileWalkSurfaceTestData;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The questions a frame or a server tick asks a layer about one tile allocate nothing, and neither does a write to a layer that nobody shares or a walk over one.</summary>
[Collection("AllocSensitive")]
public class TileLayerAllocationTests
{
    private const int X = 21, Z = 21, Pond = 5;

    // Each answer is a number that only the authored tile gives, so a question that reads nothing fails.
    private static readonly Dictionary<string, (Func<TileWorldDocument, TileWorldCatalogs, float> Ask, float Answer)> Cases = new()
    {
        ["drawn height"] = ((doc, _) => TileGroundHeight.TrySample(doc, CentreX, CentreZ, 0, out float height) ? height : 99f, BedCm * 0.01f),
        ["drawn tile"] = ((doc, _) => TileGroundTriangles.IsDrawable(doc, X, Z, 0) ? 1f : 0f, 1f),
        ["water tile"] = ((doc, catalogs) => TileWaterBodies.IsWater(doc, catalogs, Pond, Pond, 0) ? 1f : 0f, 1f),
        ["tile description"] = ((doc, _) =>
        {
            Span<TileLatticeTriangle> triangles = stackalloc TileLatticeTriangle[TileTriangulation.MaxTriangles];
            return TileGroundTriangles.TryDescribe(doc, X, Z, 0, out TileGroundCell cell, triangles) ? cell.TriangleCount : 0f;
        }, 2f),
        ["lattice point"] = ((doc, _) => TileGroundTriangles.LatticePosition(doc, X, Z, 0, TileLatticePoint.Ne, 0, 0).Y, BedCm * 0.01f),
        ["ground ray"] = ((doc, _) => TileRaycast.Pick(doc, 0, new Vector3(CentreX, 10f, CentreZ), -Vector3.UnitY)?.Distance ?? 0f, 10f - BedCm * 0.01f),
        ["walk ray"] = ((doc, catalogs) =>
            TileWalkSurfaces.Raycast(doc, catalogs, 0, new Vector3(CentreX, 10f, CentreZ), -Vector3.UnitY, 100f)?.Distance ?? 0f, 10f - DeckTop),
        ["placement"] = ((doc, catalogs) =>
        {
            TileObject bridge = doc.GetRegion(default)!.Objects[0];
            return TileObjectPlacement.LocalToWorld(doc, catalogs.Archetype(bridge.ArchetypeId)!, bridge).M42;
        }, BedCm * 0.01f),
        ["corner height"] = ((doc, _) =>
        {
            doc.SetCornerHeightCm(X, Z, 0, 25);
            return doc.GetRegion(default)!.Plane(0).Heights![TilePlaneData.Index(X, Z)] * 0.01f;
        }, 0.25f),
        ["live corner height"] = ((doc, _) => doc.CornerHeight(X, Z, 0), BedCm * 0.01f),
        ["underlay"] = ((doc, _) => { doc.SetUnderlay(X, Z, 0, 2); return doc.GetUnderlay(X, Z, 0); }, 2f),
        ["overlay"] = ((doc, _) => { doc.SetOverlay(X, Z, 0, 3); return doc.GetOverlay(X, Z, 0); }, 3f),
        ["overlay shape"] = ((doc, _) =>
        {
            doc.SetOverlayShape(X, Z, 0, TileOverlayShape.CornerQuarter);
            return (float)doc.GetOverlayShape(X, Z, 0);
        }, (float)TileOverlayShape.CornerQuarter),
        ["overlay rotation"] = ((doc, _) => { doc.SetOverlayRotation(X, Z, 0, 1); return doc.GetOverlayRotation(X, Z, 0); }, 1f),
        ["settings"] = ((doc, _) => { doc.SetSettings(X, Z, 0, TileSettings.Indoors); return (float)doc.GetSettings(X, Z, 0); }, (float)TileSettings.Indoors),
        ["foreach over a layer"] = ((doc, _) =>
        {
            int sum = 0;
            foreach (ushort material in doc.GetRegion(default)!.Planes[0].Underlay!) sum += material;
            return sum;
        }, TileRegion.TileCount + 3),
        ["foreach over planes"] = ((doc, _) =>
        {
            int mask = 0;
            foreach (TilePlaneData plane in doc.GetRegion(default)!.Planes)
                mask = (mask << 1) | (plane.Underlay is null ? 0 : 1);
            return mask;
        }, 0b1000),
    };

    public static TheoryData<string> Names => [.. Cases.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void A_question_a_write_and_a_walk_allocate_nothing(string name)
    {
        TileWorldDocument doc = BridgeWorld();
        doc.SetUnderlay(Pond, Pond, 0, 4);
        TileWorldCatalogs catalogs = Catalogs();
        (Func<TileWorldDocument, TileWorldCatalogs, float> ask, float expected) = Cases[name];
        // The first write makes the layer, and the first walk of a catalog's values makes the collection it keeps.
        Assert.Equal(expected, ask(doc, catalogs), 1e-4f);

        float answer = 0f;
        AllocAssert.NoPerCallAllocation(name, () =>
        {
            for (int i = 0; i < 64; i++) answer = ask(doc, catalogs);
        });
        Assert.Equal(expected, answer, 1e-4f);
    }

    // The read hands the written region over and the next write takes a layer of its own again.
    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    public void A_corner_written_and_read_again_allocates_a_fixed_amount_in_any_world(int regions)
    {
        const int pairs = 64;
        const long bytesPerPair = 1536;
        var doc = new TileWorldDocument { PlaneCount = 2 };
        for (int i = 0; i < regions; i++) doc.GetOrCreateRegion(new RegionCoord(i % 8, i / 8));
        float answer = 0f;
        void WriteAndRead()
        {
            for (int i = 1; i <= pairs; i++)
            {
                doc.SetCornerHeightCm(X, Z, 0, (short)i);
                answer = doc.CornerHeight(X, Z, 0);
            }
        }
        WriteAndRead();

        long allocated = AllocationMeasurement.Measure("a corner written and read", WriteAndRead);

        Assert.Equal(pairs * 0.01f, answer);
        Assert.InRange(allocated, 0, pairs * bytesPerPair);
    }
}
