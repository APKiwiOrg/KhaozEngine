using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The exact brightness that the ground mesh carries for a tile. A change of the hash would repaint every world.</summary>
public sealed class TileGroundBrightnessTests
{
    [Theory]
    [InlineData(0, 0, 0, null, 0.96f)]
    [InlineData(1, 2, 0, null, 1.0167209f)]
    [InlineData(2, 1, 0, null, 0.9642713f)]
    [InlineData(39, 40, 0, null, 1.032561f)]
    [InlineData(-1, -1, 0, null, 1.0287682f)]
    [InlineData(-130, 77, 0, null, 1.0075178f)]
    [InlineData(3, 4, 0, null, 0.9916753f)]
    [InlineData(3, 4, 1, null, 1.0292344f)]
    [InlineData(7, 9, 1, null, 0.974114f)]
    [InlineData(100000, -70000, 2, null, 1.0287352f)]
    [InlineData(7, 9, 1, 0.5f, 0.6764248f)]
    [InlineData(-130, 77, 3, 0.5f, 1.3246891f)]
    [InlineData(7, 9, 1, 0f, 1f)]
    public void A_lone_tile_has_its_own_brightness_at_every_corner(int x, int z, int plane, float? amplitude, float expected)
    {
        var doc = new TileWorldDocument { Id = "brightness", DisplayName = "Brightness", PlaneCount = plane + 1 };
        RegionCoord region = RegionCoord.Of(x, z);
        doc.GetOrCreateRegion(region);
        doc.SetUnderlay(x, z, plane, TileRenderTestData.Grass);

        GltfMesh mesh = Build(doc, region, plane, amplitude);

        Assert.Equal(6, mesh.Vertices.Length);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(expected, vertex.Tangent.Z));
    }

    [Theory]
    [InlineData(null, 0.9965423f)]
    [InlineData(0.5f, 0.9567789f)]
    public void A_corner_of_four_regions_has_the_mean_of_its_four_tiles(float? amplitude, float expected)
    {
        var doc = new TileWorldDocument { Id = "brightness", DisplayName = "Brightness" };
        for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
            {
                doc.GetOrCreateRegion(RegionCoord.Of(x, z));
                doc.SetUnderlay(x, z, 0, TileRenderTestData.Grass);
            }

        foreach (RegionCoord region in doc.Regions.Keys)
        {
            Vector3 origin = TileGroundMesher.WorldMatrix(doc, region).Translation;
            int shared = 0;
            foreach (ModelVertex vertex in Build(doc, region, 0, amplitude).Vertices)
            {
                if (vertex.Position + origin != Vector3.Zero) continue;
                Assert.Equal(expected, vertex.Tangent.Z);
                shared++;
            }
            Assert.True(shared > 0, $"no vertex of {region} is on the shared corner");
        }
    }

    static GltfMesh Build(TileWorldDocument doc, RegionCoord region, int plane, float? amplitude)
    {
        var options = new TileGroundMesherOptions();
        if (amplitude is { } given) options.JitterAmplitude = given;
        GltfMesh? mesh = TileGroundMesher.Build(doc, TileRenderTestData.Catalogs, region, plane, options);
        Assert.NotNull(mesh);
        return mesh;
    }
}
