using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>What the C# collector answers that no field shows. The rules themselves are asked of the native raster in KhaozEngine.Render.Tests.</summary>
public sealed class TileWorldInteriorsTests
{
    [Fact]
    public void OnePlaneBuildingCollectsBoundsAndRoofs()
    {
        var doc = new TileWorldDocument { PlaneCount = 4 };
        TileRegion region = doc.GetOrCreateRegion(default);
        for (int z = 10; z < 12; z++)
            for (int x = 10; x < 12; x++) doc.SetSettings(x, z, 0, TileSettings.Indoors);
        doc.SetCornerHeightCm(11, 11, 0, -100);
        doc.FillDerivedHeights(region, 1);
        doc.SetCornerHeightCm(11, 11, 1, 250);
        TileWorldCatalogs catalogs = TileWorldCatalogs.Greybox();
        TileObjectArchetype flat = catalogs.Archetype("roof_flat")!;
        flat.SizeX = flat.SizeZ = 2;
        flat.MeshRef = "roof";
        doc.AddObject("roof_flat", 10, 10, 1, 1);
        doc.AddObject("roof_flat", 14, 14, 1, 0);
        var source = new TileWorldInteriors(doc, catalogs, new Meshes());

        InteriorSourceResult result = source.Collect(new InteriorWindow(new Vector2(8f, -16f), 0.25f, 32));

        InteriorVolume volume = Assert.Single(result.Volumes);
        Assert.Equal(4, volume.Outline.Count);
        Assert.Contains(new Vector2(10f, -10f), volume.Outline);
        Assert.Contains(new Vector2(12f, -10f), volume.Outline);
        Assert.Contains(new Vector2(12f, -12f), volume.Outline);
        Assert.Contains(new Vector2(10f, -12f), volume.Outline);
        Assert.Equal(-1f, volume.FloorY);
        Assert.Equal(2.5f, volume.CeilingY);
        InteriorRoof roof = Assert.Single(volume.Roofs);
        Assert.NotEmpty(roof.Samples.Points);
        Vector3 placed = Vector3.Transform(Vector3.UnitX, roof.LocalToWorld);
        Assert.Equal(11f, placed.X, 5);
        Assert.Equal(2.5f, placed.Y, 5);
        Assert.Equal(-10f, placed.Z, 5);
        Assert.Empty(result.Issues);
        Assert.Empty(source.LastIssues);
    }

    [Fact]
    public void SampleCacheTracksMeshIdentity()
    {
        var meshes = new Meshes();
        var cache = new TileInteriorRoofSamples();
        ClearanceSamples first = cache.Get(meshes, "roof", 0.25f, out string? error)!;
        Assert.Null(error);
        Assert.Same(first, cache.Get(meshes, "roof", 0.25f, out error));
        Assert.Null(error);

        meshes.Mesh = Roof(2f);
        ClearanceSamples replacement = cache.Get(meshes, "roof", 0.25f, out error)!;
        Assert.Null(error);
        Assert.NotSame(first, replacement);
        Assert.NotEmpty(replacement.Points);
        Assert.All(replacement.Points, point => Assert.Equal(2f, point.Y));
        Assert.NotSame(replacement, cache.Get(meshes, "roof", 0.125f, out error));
        Assert.Null(error);
    }

    private static ClearanceMesh Roof(float height) => new(
        [new(-1f, height, -1f), new(1f, height, -1f), new(1f, height, 1f), new(-1f, height, 1f)], [0, 1, 2, 0, 2, 3]);

    private sealed class Meshes : ITileMeshGeometry
    {
        internal ClearanceMesh Mesh { get; set; } = Roof(1f);

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh, [NotNullWhen(false)] out string? error)
        {
            mesh = meshRef == "roof" ? Mesh : null;
            error = mesh is null ? "mesh missing" : null;
            return mesh is not null;
        }
    }
}
