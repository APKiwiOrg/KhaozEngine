using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Checks the tile object's footprint anchor, yaw convention and portable model matrix.</summary>
public class TileObjectPlacementTests
{
    // The rule exactly as TileObjectProps held it before the move.
    static float YawBefore(TileObjectArchetype archetype, int rotation) =>
        -(rotation * 90f + archetype.YawOffsetDegrees) * (MathF.PI / 180f);

    static Vector3 AnchorBefore(TileWorldDocument doc, TileObjectArchetype archetype, TileObject o)
    {
        (int sizeX, int sizeZ) = TileFootprint.Rotated(archetype, o.Rotation);
        float cx = TileWorldSpace.WorldX(o.X + sizeX / 2f, doc.TileSize);
        float cz = TileWorldSpace.WorldZ(o.Z + sizeZ / 2f, doc.TileSize);
        return new Vector3(cx, doc.HeightAt(cx, cz, o.Plane), cz);
    }

    static TileWorldDocument Slope(float tileSize)
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        doc.TileSize = tileSize;
        for (int z = 0; z <= 16; z++)
            for (int x = 0; x <= 16; x++)
                doc.SetCornerHeightCm(x, z, 0, (short)(x * 37 - z * 11));
        return doc;
    }

    [Theory]
    [InlineData(1f, 0f)]
    [InlineData(1f, 37.5f)]
    [InlineData(2.5f, -90f)]
    [InlineData(0.75f, 12.25f)]
    public void Anchor_yaw_and_matrix_match_the_portable_placement_rule_bit_for_bit(float tileSize, float yawOffset)
    {
        TileWorldDocument doc = Slope(tileSize);
        var archetype = new TileObjectArchetype { Id = "bench", SizeX = 1, SizeZ = 3, YawOffsetDegrees = yawOffset };
        foreach (int rotation in new[] { 0, 1, 2, 3, 5, -1 })
        {
            foreach (int plane in new[] { 0, 2 })
            {
                var o = new TileObject { Id = 1, ArchetypeId = "bench", X = 4, Z = 7, Plane = plane, Rotation = rotation };

                AssertPortablePlacement(doc, archetype, o);
            }
        }
    }

    [NativeFact]
    public void Local_to_world_uses_the_correctly_rounded_yaw_basis()
    {
        TileWorldDocument doc = Slope(1f);
        var archetype = new TileObjectArchetype { Id = "bench", SizeX = 1, SizeZ = 3, YawOffsetDegrees = -53.3690071105957f };
        var o = new TileObject { Id = 1, ArchetypeId = "bench", X = 4, Z = 7 };

        AssertPortablePlacement(doc, archetype, o);
    }

    static void AssertPortablePlacement(TileWorldDocument doc, TileObjectArchetype archetype, TileObject o)
    {
        Vector3 expectedAnchor = AnchorBefore(doc, archetype, o);
        float expectedYaw = YawBefore(archetype, o.Rotation);
        Assert.Equal(expectedAnchor, TileObjectPlacement.AnchorPosition(doc, archetype, o));
        Assert.Equal(expectedYaw, TileObjectPlacement.YawRadians(archetype, o.Rotation));

        var basis = Matrix4x4.Identity;
        basis.M11 = basis.M33 = PortableMath.Cos(expectedYaw);
        basis.M31 = PortableMath.Sin(expectedYaw);
        basis.M13 = -basis.M31;
        Matrix4x4 expected = basis * Matrix4x4.CreateTranslation(expectedAnchor);
        Matrix4x4 actual = TileObjectPlacement.LocalToWorld(doc, archetype, o);
        Assert.Equal(MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in expected)).ToArray(),
            MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in actual)).ToArray());
    }

    // The anchor height is ONE sample at the footprint centre, never the highest lattice corner under the footprint,
    // and the package README says why. These are the two shapes that ruled the corner max out: a 3x3 deck spanning a
    // carved channel from rim to rim, which is authored against the bed its centre sits on and would rise the whole
    // carve, and a 1x1 prop on a steep tile, which would float by half the tile's rise.
    [Fact]
    public void The_anchor_height_is_the_centre_sample_not_the_highest_footprint_corner()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        for (int z = 0; z <= 16; z++)
        {
            // A channel three tiles wide at x 4..6. Its rim corner columns (4 and 7) stay at the bank, 0.
            doc.SetCornerHeightCm(5, z, 0, -80);
            doc.SetCornerHeightCm(6, z, 0, -80);
            // A 2 m rise across the one tile at x 10.
            doc.SetCornerHeightCm(11, z, 0, 200);
            doc.SetCornerHeightCm(12, z, 0, 200);
        }

        var deck = new TileObjectArchetype { Id = "deck", SizeX = 3, SizeZ = 3 };
        var overChannel = new TileObject { Id = 1, ArchetypeId = "deck", X = 4, Z = 6, Plane = 0, Rotation = 0 };
        float bank = doc.CornerHeight(4, 6, 0), bed = doc.CornerHeight(5, 6, 0);
        Assert.Equal(bank, HighestFootprintCorner(doc, deck, overChannel));
        Assert.Equal(bed, TileObjectPlacement.AnchorPosition(doc, deck, overChannel).Y);

        var rock = new TileObjectArchetype { Id = "rock", SizeX = 1, SizeZ = 1 };
        var onRise = new TileObject { Id = 2, ArchetypeId = "rock", X = 10, Z = 6, Plane = 0, Rotation = 0 };
        float top = doc.CornerHeight(11, 6, 0);
        Assert.Equal(top, HighestFootprintCorner(doc, rock, onRise));
        Assert.Equal(top * 0.5f, TileObjectPlacement.AnchorPosition(doc, rock, onRise).Y);
    }

    static float HighestFootprintCorner(TileWorldDocument doc, TileObjectArchetype archetype, TileObject o)
    {
        TileRect footprint = TileFootprint.Of(archetype, o.X, o.Z, o.Rotation);
        float highest = float.NegativeInfinity;
        for (int z = footprint.Z; z <= footprint.Z1; z++)
            for (int x = footprint.X; x <= footprint.X1; x++)
                highest = MathF.Max(highest, doc.CornerHeight(x, z, o.Plane));
        return highest;
    }

    // The query's own basis is the drawn rotation with exact axes on a quarter turn. It must agree with the matrix to
    // well under a millimetre on any turn, or the deck the query answers is not the deck on screen.
    [Theory]
    [InlineData(0f)]
    [InlineData(90f)]
    [InlineData(45f)]
    [InlineData(-22.5f)]
    public void The_planar_basis_is_the_drawn_rotation(float yawOffset)
    {
        var archetype = new TileObjectArchetype { Id = "a", YawOffsetDegrees = yawOffset };
        for (int rotation = -1; rotation <= 5; rotation++)
        {
            Matrix4x4 drawn = Matrix4x4.CreateRotationY(TileObjectPlacement.YawRadians(archetype, rotation));
            TileObjectPlacement.PlanarBasis(archetype, rotation, out float cos, out float sin);
            var local = new Vector3(2.5f, 0f, -1.5f);
            Vector3 expected = Vector3.Transform(local, drawn);
            Assert.Equal(expected.X, local.X * cos + local.Z * sin, 1e-5f);
            Assert.Equal(expected.Z, local.Z * cos - local.X * sin, 1e-5f);
        }
    }

    [Fact]
    public void A_quarter_turn_basis_is_exact()
    {
        var archetype = new TileObjectArchetype { Id = "a" };
        TileObjectPlacement.PlanarBasis(archetype, 1, out float cos, out float sin);
        Assert.Equal((0f, -1f), (cos, sin));
        archetype.YawOffsetDegrees = 180f;
        TileObjectPlacement.PlanarBasis(archetype, 1, out cos, out sin);
        Assert.Equal((0f, 1f), (cos, sin));
    }
}
