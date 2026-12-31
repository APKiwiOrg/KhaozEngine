using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>The column of the path world where a map begins, and the origin of the path world.</summary>
internal readonly record struct PathWorldPlace(int X, int Z, float OriginX = 0f, float OriginZ = 0f)
{
    /// <summary>A map whose cells lie on the columns around the origin of the world.</summary>
    internal static PathWorldPlace OnTheGrid(PhysicsNavBakeOptions options) =>
        new((int)MathF.Round(options.MinX / options.CellSize), (int)MathF.Round(options.MinZ / options.CellSize));

    /// <summary>A map that begins at the origin of its path world, wherever its cells lie.</summary>
    internal static PathWorldPlace AtTheOrigin(PhysicsNavBakeOptions options) => new(0, 0, options.MinX, options.MinZ);

    /// <summary>A map that lies in four squares of its path world.</summary>
    internal static PathWorldPlace AcrossSquares(PhysicsNavBakeOptions options) =>
        new(-5, 250, options.MinX + 5 * options.CellSize, options.MinZ - 250 * options.CellSize);
}

/// <summary>Cuts a baked profile into the squares of a path world and reads them back.</summary>
internal static unsafe class PathWorldFixture
{
    internal const uint Rules = 3;
    private const uint AllBlocks = 0xffff;

    /// <summary>The path world of a whole profile with every block loaded.</summary>
    internal static NavNativeHandle Load(GroundNavigation navigation, PathWorldPlace? chosen = null,
        NavNativeHandle? budget = null)
    {
        PhysicsNavColumns ground = navigation.Footprint.Columns;
        PhysicsNavBakeOptions options = ground.Options;
        var body = new khaoz_nav_square_body { numbers = GroundNativeMapBuilder.Body(navigation) };
        PathWorldPlace place = chosen ?? PathWorldPlace.AtTheOrigin(options);
        var squares = new List<khaoz_nav_world_square>();
        var blocks = new List<ulong>();
        try
        {
            for (int z = Square(place.Z); z <= Square(place.Z + ground.Height - 1); z++)
                for (int x = Square(place.X); x <= Square(place.X + ground.Width - 1); x++)
                {
                    byte[] file = Write(navigation, ground, body, x, z, place);
                    ulong read = Read(file, body, x, z, options, place, Rules, out khaoz_nav_refusal refused);
                    Assert.Equal((0u, 0u), (refused.present, refused.reason));
                    blocks.Add(read);
                    squares.Add(new() { x = x, z = z });
                }
            fixed (khaoz_nav_world_square* square = squares.ToArray())
            fixed (ulong* block = blocks.ToArray())
            {
                var desc = new khaoz_nav_world_desc
                {
                    byte_size = (uint)sizeof(khaoz_nav_world_desc),
                    abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    bodies = &body,
                    squares = square,
                    blocks = block,
                    body_count = 1,
                    square_count = (uint)squares.Count,
                    block_count = (uint)blocks.Count,
                    rules = Rules,
                    cell_size = options.CellSize,
                    origin_x = place.OriginX,
                    origin_z = place.OriginZ,
                    edge = Edge(options),
                    budget = budget?.Token ?? 0,
                };
                NavNativeHandle? world = NavNativeHandle.CreateWorld(&desc, out khaoz_nav_refusal refusal);
                GC.KeepAlive(budget);
                Assert.Equal((0u, 0u), (refusal.present, refusal.reason));
                Assert.NotNull(world);
                return world;
            }
        }
        finally
        {
            foreach (ulong token in blocks) Assert.Equal(0, khaoz_nav_blocks_release(token));
        }
    }

    private static int Square(int column) => (int)Math.Floor(column / 256.0);

    private static khaoz_nav_world_edge Edge(PhysicsNavBakeOptions options) =>
        new() { min_x = options.MinX, min_z = options.MinZ, max_x = options.MaxX, max_z = options.MaxZ };

    internal static byte[] Write(GroundNavigation navigation, PhysicsNavColumns ground, khaoz_nav_square_body body,
        int x, int z, PathWorldPlace place)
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
                first_x = place.X,
                first_z = place.Z,
                edge = Edge(options),
                rules = Rules,
            };
            Assert.Equal(0, khaoz_nav_square_write(&desc, bytes, (ulong)file.Length, &needed, &refusal));
        }
        GC.KeepAlive(navigation);
        Assert.Equal(0u, refusal.present);
        return file[..(int)needed];
    }

    internal static ulong Read(byte[] file, khaoz_nav_square_body body, int x, int z, PhysicsNavBakeOptions options,
        PathWorldPlace place, uint rules, out khaoz_nav_refusal refusal)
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
            origin_x = place.OriginX,
            origin_z = place.OriginZ,
            edge = Edge(options),
        };
        ulong blocks = 0;
        fixed (byte* bytes = file)
        fixed (khaoz_nav_refusal* refused = &refusal)
            Assert.Equal(0, khaoz_nav_square_read(bytes, (ulong)file.Length, &expected, AllBlocks, &blocks, refused));
        return blocks;
    }
}
