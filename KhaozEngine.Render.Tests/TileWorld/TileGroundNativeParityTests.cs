using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The native ground mesher against the C# calculation it replaced, as raw vertex, index, upload stream and
/// audit values. Every case is meshed by both, full and coarse.</summary>
public sealed class TileGroundNativeParityTests
{
    // A dangling underlay and a dangling overlay, so the missing slot is compared along with the real ones.
    const ushort Dangling = 42;
    const ushort DanglingOverlay = 43;

    public static TheoryData<string, bool, float> Cases => new()
    {
        { "patchwork", true, TileColors.DefaultJitterAmplitude },
        { "patchwork", false, TileColors.DefaultJitterAmplitude },
        { "patchwork", true, 0f },
        { "edges", true, TileColors.DefaultJitterAmplitude },
        { "edges", false, 0.5f },
        { "greybox", true, TileColors.DefaultJitterAmplitude },
        { "river", true, TileColors.DefaultJitterAmplitude },
        { "bridge", false, TileColors.DefaultJitterAmplitude },
        { "steep", true, TileColors.DefaultJitterAmplitude },
        // Widths that the catalog rules refuse, set after the load. The options' width stands in for them.
        { "refused widths", true, TileColors.DefaultJitterAmplitude },
        { "wrapped key", true, TileColors.DefaultJitterAmplitude },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_native_mesh_and_its_upload_streams_are_the_reference_ones_bit_for_bit(string world,
        bool smoothNormals, float jitter)
    {
        (TileWorldDocument doc, TileWorldCatalogs catalogs) = World(world);
        var options = new TileGroundMesherOptions
        {
            SmoothNormals = smoothNormals,
            JitterAmplitude = jitter,
            // The steep set wants its textures, and no set builds from widths the catalog rules refuse.
            Slots = world is "steep" or "refused widths" ? IdentitySlotMap.Instance : TileGroundMaterials.Build(catalogs),
        };
        int drawn = 0;
        foreach (RegionCoord region in doc.Regions.Keys.ToArray())
            for (int plane = 0; plane < doc.PlaneCount; plane++)
                foreach (TileGroundLod lod in new[] { TileGroundLod.Full, TileGroundLod.Coarse4 })
                {
                    GltfMesh? expected = TileGroundReference.Build(doc, catalogs, region, plane, lod, options,
                        memoiseCorners: false);
                    TileGroundNativeMesh actual = TileGroundNative.BuildHere(doc, catalogs, region, plane, lod, options);
                    if (expected is null)
                    {
                        Assert.Null(actual.Ground);
                        continue;
                    }

                    drawn++;
                    Assert.NotNull(actual.Ground);
                    AssertSame(expected.Vertices, actual.Ground.Mesh.Vertices, $"vertices of {region} {plane} {lod}");
                    Assert.Equal(expected.Indices32, actual.Ground.Mesh.Indices32);
                    Assert.Equal(expected.IndexFormat, actual.Ground.Mesh.IndexFormat);
                    AssertStreams(expected, actual.Ground.Upload, $"{region} {plane} {lod}");
                }

        Assert.True(drawn > 0);
    }

    [Theory]
    [InlineData("patchwork")]
    [InlineData("edges")]
    [InlineData("river")]
    public void The_replayed_audit_reads_what_the_reference_read(string world)
    {
        (TileWorldDocument doc, TileWorldCatalogs catalogs) = World(world);
        var options = new TileGroundMesherOptions { Slots = TileGroundMaterials.Build(catalogs) };
        foreach (RegionCoord region in doc.Regions.Keys.ToArray())
            foreach (TileGroundLod lod in new[] { TileGroundLod.Full, TileGroundLod.Coarse4 })
            {
                var recorder = new TileGroundSurfaceAudit.Builder(doc, catalogs, 0, options);
                TileGroundReference.Build(doc, catalogs, region, 0, lod, options, memoiseCorners: true, recorder);
                TileGroundSurfaceAudit expected = recorder.Complete();

                TileGroundCpuBuild build = TileGroundCpuBuild.Build(doc, catalogs, region, 0, lod, options,
                    captureOpticalSurface: true);
                TileGroundSurfaceAudit actual = build.Surface!.SourceWitness;

                Assert.Equal(recorder.ReadCount, build.AuditReadCount);
                Assert.Equal(expected.RetainedBytes, actual.RetainedBytes);
                Assert.Equal(expected.Ranges.ToArray(), actual.Ranges.ToArray());
                Assert.Equal(expected.HeightReads.ToArray().Select(Read), actual.HeightReads.ToArray().Select(Read));
                for (int range = 0; range < expected.Ranges.Length; range++)
                    Assert.Equal(expected.HeightIndices(range).ToArray(), actual.HeightIndices(range).ToArray());
            }

        static (int, int, bool, TileCornerHeightRead, RegionCoord, short, short) Read(TileGroundHeightWitness height) =>
            (height.X, height.Z, height.Available, height.Value, height.MissingRegion, height.SourceHeightCm,
                height.GeometryHeightCm);
    }

    static void AssertStreams(GltfMesh mesh, PreparedGroundUpload upload, string what)
    {
        GroundUploadStreams expected = ExactGroundMeshReuse.Compact(mesh.Vertices,
            OutlineNormalBuilder.Build(mesh.Vertices, mesh.Indices32), mesh.Indices32);
        AssertSame(expected.Vertices, upload.Streams.Vertices, $"merged vertices of {what}");
        AssertSame(expected.OutlineNormals, upload.Streams.OutlineNormals, $"outline normals of {what}");
        Assert.Equal(expected.Indices, upload.Streams.Indices);
        Assert.Equal(mesh.IndexFormat == KhaozEngine.Gpu.GpuIndexFormat.UInt32
            ? null : MeshIndices.Narrow(expected.Indices), upload.Indices16);
    }

    static void AssertSame<T>(T[] expected, T[] actual, string what) where T : unmanaged
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.True(MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan())),
            $"the {what} differ");
    }

    static (TileWorldDocument, TileWorldCatalogs) World(string name) => name switch
    {
        "patchwork" => (Patchwork(), TileRenderTestData.Catalogs),
        "edges" => (Edges(), TileRenderTestData.Catalogs),
        "greybox" => (TileRenderTestData.GreyboxWorld(), TileRenderTestData.Catalogs),
        "river" => (TileRenderTestData.RiverWorld(), TileRenderTestData.Catalogs),
        "bridge" => (TileBridgeTestData.World(), TileBridgeTestData.Catalogs),
        "steep" => (SteepWallTestData.World(), SteepWallTestData.Catalogs()),
        "refused widths" => (Edges(), RefusedWidths()),
        "wrapped key" => (WrappedKey(), TileRenderTestData.Catalogs),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    // The origin of the second region wraps onto the first, whose ground it then draws.
    static TileWorldDocument WrappedKey()
    {
        var doc = new TileWorldDocument { Id = "wrapped-key", DisplayName = "Wrapped key" };
        doc.GetOrCreateRegion(new RegionCoord(0, 0));
        doc.GetOrCreateRegion(new RegionCoord(1 << 26, 0));
        doc.SetUnderlay(20, 20, 0, TileRenderTestData.Grass);
        doc.SetOverlay(20, 20, 0, TileRenderTestData.Road);
        return doc;
    }

    static TileWorldCatalogs RefusedWidths()
    {
        TileWorldCatalogs catalogs = TileRenderTestData.Catalogs;
        catalogs.Material(TileRenderTestData.Road)!.Feather = new GroundMaterialFeather { WidthMetres = float.NaN };
        catalogs.Material(TileRenderTestData.Dirt)!.Feather = new GroundMaterialFeather { WidthMetres = -1f };
        return catalogs;
    }

    // Nine regions of rolling ground under a three-material patchwork, with every overlay shape, NoDraw holes and a
    // dangling id scattered through them.
    static TileWorldDocument Patchwork()
    {
        var doc = new TileWorldDocument { Id = "ground-parity", DisplayName = "Ground parity" };
        for (int rz = 0; rz < 3; rz++)
            for (int rx = 0; rx < 3; rx++)
                doc.GetOrCreateRegion(new RegionCoord(rx, rz));

        var rng = new Random(20260923);
        int size = 3 * TileRegion.Size;
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
            {
                doc.SetCornerHeightCm(x, z, 0,
                    (short)(120 * Math.Sin(x * 0.11) * Math.Cos(z * 0.07) + rng.Next(-15, 16)));
                ushort underlay = (ushort)((x / 7 + z / 5 + rng.Next(0, 2)) % 3 + 1);
                doc.SetUnderlay(x, z, 0, rng.Next(0, 200) == 0 ? Dangling : underlay);
                int roll = rng.Next(0, 100);
                if (roll < 6)
                {
                    doc.SetOverlay(x, z, 0, TileRenderTestData.Road);
                }
                else if (roll < 12)
                {
                    doc.SetOverlay(x, z, 0, TileRenderTestData.Road);
                    doc.SetOverlayShape(x, z, 0, (TileOverlayShape)(1 + roll % 3));
                    doc.SetOverlayRotation(x, z, 0, rng.Next(0, 4));
                }
                else if (roll < 13)
                {
                    doc.SetSettings(x, z, 0, TileSettings.NoDraw);
                }
            }
        return doc;
    }

    // Feathered overlays on region borders, bridges, a second plane, a tile size that rounds, a neighbour that was
    // never made and one that is known and unloaded.
    static TileWorldDocument Edges()
    {
        var doc = new TileWorldDocument { Id = "ground-edges", DisplayName = "Ground edges", TileSize = 1.37f };
        RegionCoord[] regions = { new(0, 0), new(1, 0), new(-1, 0), new(0, 1) };
        foreach (RegionCoord region in regions) doc.GetOrCreateRegion(region);
        doc.UnloadedRegionHashes.Add(new RegionCoord(0, -1), "unloaded");

        var rng = new Random(20261230);
        foreach (RegionCoord region in regions)
            for (int lz = 0; lz < TileRegion.Size; lz++)
                for (int lx = 0; lx < TileRegion.Size; lx++)
                {
                    int x = region.OriginX + lx, z = region.OriginZ + lz;
                    bool nearEdge = lx < 3 || lz < 3 || lx > 60 || lz > 60 || (lx is > 20 and < 26 && lz is > 20 and < 26);
                    doc.SetCornerHeightCm(x, z, 0, (short)rng.Next(-60, 61));
                    // Mostly one material, so that coarse cells are drawn whole and with transitions.
                    doc.SetUnderlay(x, z, 0, rng.Next(0, 90) == 0 ? TileRenderTestData.Water : TileRenderTestData.Grass);
                    if (lx % 16 == 5 && lz % 16 == 5) doc.SetUnderlay(x, z, 0, 0);
                    if (!nearEdge) continue;
                    int roll = rng.Next(0, 10);
                    if (roll < 6)
                    {
                        doc.SetOverlay(x, z, 0,
                            roll == 0 ? DanglingOverlay : roll == 1 ? TileRenderTestData.Dirt : TileRenderTestData.Road);
                        doc.SetOverlayShape(x, z, 0, (TileOverlayShape)rng.Next(0, 4));
                        doc.SetOverlayRotation(x, z, 0, rng.Next(0, 4));
                        if (rng.Next(0, 3) > 0) doc.SetSettings(x, z, 0, TileSettings.FeatherOverlay);
                    }
                    else if (roll == 6)
                    {
                        doc.SetSettings(x, z, 0, TileSettings.Bridge);
                    }
                    else if (roll == 7)
                    {
                        doc.SetSettings(x, z, 0, TileSettings.NoDraw);
                    }
                }

        // A plane above with derived heights in one region and authored ones in another.
        for (int lz = 10; lz < 30; lz++)
            for (int lx = 10; lx < 30; lx++)
            {
                doc.SetUnderlay(lx, lz, 1, TileRenderTestData.WoodFloor);
                doc.SetUnderlay(TileRegion.Size + lx, lz, 1, TileRenderTestData.WoodFloor);
                doc.SetCornerHeightCm(TileRegion.Size + lx, lz, 1, (short)(300 + lx));
            }
        return doc;
    }
}
