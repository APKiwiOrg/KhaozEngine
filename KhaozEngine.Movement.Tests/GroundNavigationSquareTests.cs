using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.Movement;

public sealed unsafe class GroundNavigationSquareTests
{
    private const uint Rules = 3;
    private const uint AllBlocks = 0xffff;

    // The channel lies around the origin, so its 16 by 8 columns stand in four squares of the path world.
    [Fact]
    public void ACapturedChannelComesBackOutOfItsPackedSquares()
    {
        using var world = AquaticProfileTests.ChannelWorld();
        using var context = new GroundMoveContext(AquaticProfileTests.ChannelGround, physics: world,
            medium: AquaticProfileTests.ChannelMedium);
        using var capture = PhysicsNavBake.Capture(context, AquaticProfileTests.Wet, _ => 0u);
        GroundNavigation duck = capture.BuildProfile(SwimTraversalProbeTests.Duck, default,
            new GroundProfileOptions { Aquatic = true });
        PhysicsNavColumns ground = capture.Columns;
        var body = new khaoz_nav_square_body { numbers = GroundNativeMapBuilder.Body(duck) };
        body.source[0] = 9;
        int firstX = (int)MathF.Round(ground.Options.MinX / ground.Options.CellSize);
        int firstZ = (int)MathF.Round(ground.Options.MinZ / ground.Options.CellSize);

        var surfaces = new List<khaoz_nav_block_surface>();
        var water = new List<PhysicsNavWater>();
        for (int z = -1; z <= 0; z++)
            for (int x = -1; x <= 0; x++)
            {
                byte[] file = Write(duck, ground, body, x, z, firstX, firstZ);
                byte[] packed = new byte[BrotliEncoder.GetMaxCompressedLength(file.Length)];
                Assert.True(BrotliEncoder.TryCompress(file, packed, out int size, quality: 9, window: 22));
                byte[] unpacked = new byte[file.Length];
                Assert.True(BrotliDecoder.TryDecompress(packed.AsSpan(0, size), unpacked, out int length));
                Assert.Equal(file.Length, length);
                ulong blocks = Read(unpacked, body, x, z, ground.Options, Rules, out khaoz_nav_refusal refusal);
                Assert.Equal(0u, refusal.present);
                try
                {
                    for (uint block = 0; block < 16; block++)
                        AddFacts(blocks, block, x, z, firstX, firstZ, ground.Width, surfaces, water);
                }
                finally
                {
                    Assert.Equal(0, khaoz_nav_blocks_release(blocks));
                }
            }

        NavGrid grid = Assert.Single(duck.Space.Layers);
        NavTraversalLayer graph = duck.Graph.Layers[0];
        khaoz_nav_block_surface[] stands = [.. surfaces.Where(row => row.may_stand != 0)
            .OrderBy(row => row.z).ThenBy(row => row.x)];
        int next = 0;
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
            {
                if (!graph.IsAccepted(x, z)) continue;
                khaoz_nav_block_surface row = stands[next++];
                Assert.Equal((x + firstX, z + firstZ), (row.x, row.z));
                Assert.Equal(Bits(grid.SurfaceHeightAt(x, z)!.Value), Bits(row.height));
                Assert.Equal(Bits((grid.RestingHeightAt(x, z) ?? grid.SurfaceHeightAt(x, z))!.Value), Bits(row.resting));
                Assert.Equal(graph.ExitMask(x, z), row.steps);
            }
        Assert.NotEqual(0, next);
        Assert.Equal(next, stands.Length);
        Assert.NotEqual(0, ground.Water.Length);
        Assert.Equal(ground.Water.ToArray(), water.OrderBy(entry => entry.Cell));
    }

    [Fact]
    public void ASquareOfOtherRulesIsRefusedWithItsReason()
    {
        GroundNavigation flat = SegmentAdmissionFixture.Flat(4, 4, 0.25f);
        PhysicsNavColumns ground = flat.Footprint.Columns;
        var body = new khaoz_nav_square_body { numbers = GroundNativeMapBuilder.Body(flat) };
        byte[] file = Write(flat, ground, body, 0, 0, 0, 0);

        ulong blocks = Read(file, body, 0, 0, ground.Options, Rules + 1, out khaoz_nav_refusal refusal);

        Assert.Equal(0ul, blocks);
        Assert.Equal(1u, refusal.present);
        Assert.Equal((uint)khaoz_nav_piece_reason.KHAOZ_NAV_PIECE_REASON_RULES, refusal.reason);
    }

    private static khaoz_nav_world_edge Edge(PhysicsNavBakeOptions options) =>
        new() { min_x = options.MinX, min_z = options.MinZ, max_x = options.MaxX, max_z = options.MaxZ };

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static byte[] Write(GroundNavigation navigation, PhysicsNavColumns ground, khaoz_nav_square_body body,
        int x, int z, int firstX, int firstZ)
    {
        PhysicsNavBakeOptions options = ground.Options;
        ulong map = navigation.NativeView.Token;
        var file = new byte[1 << 20];
        ulong needed = 0;
        khaoz_nav_refusal refusal;
        fixed (int* starts = ground.Starts)
        fixed (PhysicsNavSurface* surfaces = ground.Surfaces)
        fixed (PhysicsNavWater* water = ground.Water)
        fixed (byte* bytes = file)
        {
            var desc = new khaoz_nav_square_desc
            {
                byte_size = (uint)sizeof(khaoz_nav_square_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                maps = &map,
                bodies = &body,
                ground = new()
                {
                    starts = (uint*)starts,
                    surfaces = (khaoz_nav_surface*)surfaces,
                    width = ground.Width,
                    height = ground.Height,
                    min_x = options.MinX,
                    min_z = options.MinZ,
                    max_x = options.MaxX,
                    max_z = options.MaxZ,
                    cell_size = options.CellSize,
                },
                water = (khaoz_nav_water*)water,
                body_count = 1,
                water_count = (uint)ground.Water.Length,
                square_x = x,
                square_z = z,
                first_x = firstX,
                first_z = firstZ,
                edge = Edge(options),
                rules = Rules,
            };
            Assert.Equal(0, khaoz_nav_square_write(&desc, bytes, (ulong)file.Length, &needed, &refusal));
        }
        GC.KeepAlive(navigation);
        Assert.Equal(0u, refusal.present);
        return file[..(int)needed];
    }

    private static ulong Read(byte[] file, khaoz_nav_square_body body, int x, int z, PhysicsNavBakeOptions options,
        uint rules, out khaoz_nav_refusal refusal)
    {
        var expected = new khaoz_nav_square_expected
        {
            byte_size = (uint)sizeof(khaoz_nav_square_expected),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            bodies = &body,
            body_count = 1,
            square_x = x,
            square_z = z,
            rules = rules,
            cell_size = options.CellSize,
            edge = Edge(options),
        };
        ulong blocks = 0;
        fixed (byte* bytes = file)
        fixed (khaoz_nav_refusal* refused = &refusal)
            Assert.Equal(0, khaoz_nav_square_read(bytes, (ulong)file.Length, &expected, AllBlocks, &blocks, refused));
        return blocks;
    }

    private static void AddFacts(ulong blocks, uint block, int x, int z, int firstX, int firstZ, int width,
        List<khaoz_nav_block_surface> surfaces, List<PhysicsNavWater> water)
    {
        var rows = new khaoz_nav_block_rows
        {
            byte_size = (uint)sizeof(khaoz_nav_block_rows),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        int status = khaoz_nav_blocks_facts(blocks, block, 0, 0, &rows);
        if (rows.surfaces_needed == 0 && rows.water_needed == 0) return;
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY, status);
        var foundSurfaces = new khaoz_nav_block_surface[rows.surfaces_needed];
        var foundLinks = new khaoz_nav_block_link[rows.links_needed];
        var foundWater = new khaoz_nav_water[rows.water_needed];
        fixed (khaoz_nav_block_surface* firstSurface = foundSurfaces)
        fixed (khaoz_nav_block_link* firstLink = foundLinks)
        fixed (khaoz_nav_water* firstWater = foundWater)
        {
            rows.surfaces = firstSurface;
            rows.links = firstLink;
            rows.water = firstWater;
            rows.surface_capacity = (uint)foundSurfaces.Length;
            rows.link_capacity = (uint)foundLinks.Length;
            rows.water_capacity = (uint)foundWater.Length;
            Assert.Equal(0, khaoz_nav_blocks_facts(blocks, block, 0, 0, &rows));
        }
        surfaces.AddRange(foundSurfaces);
        int blockX = x * 256 + (int)(block % 4) * 64 - firstX, blockZ = z * 256 + (int)(block / 4) * 64 - firstZ;
        foreach (khaoz_nav_water entry in foundWater)
            water.Add(new((blockZ + (int)(entry.column / 64)) * width + blockX + (int)(entry.column % 64), entry.height,
                entry.areas));
    }
}
