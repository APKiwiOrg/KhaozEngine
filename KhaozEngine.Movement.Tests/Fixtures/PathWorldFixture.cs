using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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

    /// <summary>Cuts a map somewhere inside, at a column that follows from its numbers and that no test chose. Every
    /// second map lies across squares, the others across blocks of one.</summary>
    internal static PathWorldPlace Hidden(GroundNavigation whole)
    {
        PhysicsNavColumns ground = whole.Footprint.Columns;
        PhysicsNavBakeOptions options = ground.Options;
        var random = new Random(31 * ground.Width + 17 * ground.Height + ground.Surfaces.Length);
        int border = random.Next(2) * 64;
        int x = border - (ground.Width > 1 ? random.Next(1, ground.Width) : 0);
        int z = border - (ground.Height > 1 ? random.Next(1, ground.Height) : 0);
        var hidden = new PathWorldPlace(x, z, options.MinX - x * options.CellSize, options.MinZ - z * options.CellSize);
        return hidden.KeepsCentres(ground) ? hidden : AtTheOrigin(options);
    }

    /// <summary>Whether a path world can hold the profile: heights on every layer, one frame and no yaw.</summary>
    internal static bool CanBeCut(GroundNavigation whole)
    {
        PhysicsNavBakeOptions options = whole.Footprint.Columns.Options;
        foreach (NavGrid grid in whole.Graph.Space.Layers)
            if (!grid.HasSurfaceHeights || grid.YawRadians != 0f || grid.CellSize != options.CellSize ||
                grid.OriginX != options.MinX || grid.OriginZ != options.MinZ) return false;
        return true;
    }

    private bool KeepsCentres(PhysicsNavColumns ground)
    {
        PhysicsNavBakeOptions options = ground.Options;
        for (int i = 0; i < Math.Max(ground.Width, ground.Height); i++)
            if (OriginX + (X + i + 0.5f) * options.CellSize != options.MinX + (i + 0.5f) * options.CellSize ||
                OriginZ + (Z + i + 0.5f) * options.CellSize != options.MinZ + (i + 0.5f) * options.CellSize) return false;
        return true;
    }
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
        var blocks = new List<ulong>();
        try
        {
            foreach (khaoz_nav_world_square at in Squares(ground, place))
            {
                byte[] file = Write(navigation, ground, body, at.x, at.z, place);
                ulong read = Read(file, body, at.x, at.z, options, place, Rules, out khaoz_nav_refusal refused);
                Assert.Equal((0u, 0u), (refused.present, refused.reason));
                blocks.Add(read);
            }
            return Create(navigation, body, place, [.. blocks], budget);
        }
        finally
        {
            foreach (ulong token in blocks) Assert.Equal(0, khaoz_nav_blocks_release(token));
        }
    }

    private static List<khaoz_nav_world_square> Squares(PhysicsNavColumns ground, PathWorldPlace place)
    {
        var squares = new List<khaoz_nav_world_square>();
        for (int z = Square(place.Z); z <= Square(place.Z + ground.Height - 1); z++)
            for (int x = Square(place.X); x <= Square(place.X + ground.Width - 1); x++)
                squares.Add(new() { x = x, z = z });
        return squares;
    }

    /// <summary>The path world of a profile with these blocks.</summary>
    internal static NavNativeHandle Create(GroundNavigation navigation, khaoz_nav_square_body body, PathWorldPlace place,
        ulong[] blocks, NavNativeHandle? budget)
    {
        PhysicsNavColumns ground = navigation.Footprint.Columns;
        PhysicsNavBakeOptions options = ground.Options;
        khaoz_nav_world_square[] squares = [.. Squares(ground, place)];
        fixed (khaoz_nav_world_square* square = squares)
        fixed (ulong* block = blocks)
        {
            var desc = new khaoz_nav_world_desc
            {
                byte_size = (uint)sizeof(khaoz_nav_world_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                bodies = &body,
                squares = square,
                blocks = block,
                body_count = 1,
                square_count = (uint)squares.Length,
                block_count = (uint)blocks.Length,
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

    private static int Square(int column) => (int)Math.Floor(column / 256.0);

    internal static khaoz_nav_world_edge Edge(PhysicsNavBakeOptions options) =>
        new() { min_x = options.MinX, min_z = options.MinZ, max_x = options.MaxX, max_z = options.MaxZ };

    internal static byte[] Write(GroundNavigation navigation, PhysicsNavColumns ground, khaoz_nav_square_body body,
        int x, int z, PathWorldPlace place)
        => Assert.IsType<byte[]>(TryWrite(navigation, ground, body, x, z, place, ground.Water));

    /// <summary>The file of a square, or nothing for a map that no path world can hold.</summary>
    internal static byte[]? TryWrite(GroundNavigation navigation, PhysicsNavColumns ground, khaoz_nav_square_body body,
        int x, int z, PathWorldPlace place, ReadOnlySpan<PhysicsNavWater> water, GroundNativeDescents? descents = null,
        int capacity = 1 << 20)
    {
        descents ??= GroundNativeDescents.Of(navigation);
        PhysicsNavBakeOptions options = ground.Options;
        ulong map = navigation.NativeView.Token;
        var file = new byte[capacity];
        var trial = new khaoz_nav_drop_trial
        {
            slice_seconds = options.EdgeProbeSeconds,
            slices = (uint)options.MaxEdgeProbeSteps,
            live_faces = (uint)options.MaxLayerCells,
        };
        ulong needed = 0;
        khaoz_nav_refusal refusal;
        fixed (int* starts = ground.Starts)
        fixed (PhysicsNavSurface* surfaces = ground.Surfaces)
        fixed (PhysicsNavWater* wetRows = water)
        fixed (byte* bytes = file)
        fixed (khaoz_nav_descent* drops = CollectionsMarshal.AsSpan(descents.Drops))
        fixed (khaoz_nav_descent_face* faces = CollectionsMarshal.AsSpan(descents.Faces))
        fixed (khaoz_nav_shape_point* points = CollectionsMarshal.AsSpan(descents.Points))
        fixed (khaoz_nav_shape_owner* owners = CollectionsMarshal.AsSpan(descents.Owners))
        fixed (byte* names = CollectionsMarshal.AsSpan(descents.Names))
        fixed (byte* fringe = CollectionsMarshal.AsSpan(descents.Fringe))
        {
            var records = new khaoz_nav_descents
            {
                drops = drops,
                faces = faces,
                points = points,
                owners = owners,
                names = names,
                fringe = fringe,
                drop_count = (uint)descents.Drops.Count,
                face_count = (uint)descents.Faces.Count,
                point_count = (uint)descents.Points.Count,
                owner_count = (uint)descents.Owners.Count,
                name_bytes = (uint)descents.Names.Count,
                fringe_bytes = (uint)descents.Fringe.Count,
                drifted = descents.Drifted ? 1u : 0u,
            };
            var desc = new khaoz_nav_square_desc
            {
                byte_size = (uint)sizeof(khaoz_nav_square_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                maps = &map,
                bodies = &body,
                trials = &trial,
                descents = &records,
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
                water = (khaoz_nav_water*)wetRows,
                body_count = 1,
                water_count = (uint)water.Length,
                square_x = x,
                square_z = z,
                first_x = place.X,
                first_z = place.Z,
                edge = Edge(options),
                rules = Rules,
            };
            int status = khaoz_nav_square_write(&desc, bytes, (ulong)file.Length, &needed, &refusal);
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
                return TryWrite(navigation, ground, body, x, z, place, water, descents, (int)needed);
            Assert.Equal(0, status);
        }
        GC.KeepAlive(navigation);
        return refusal.present == 0 ? file[..(int)needed] : null;
    }

    internal static ulong Read(byte[] file, khaoz_nav_square_body body, int x, int z, PhysicsNavBakeOptions options,
        PathWorldPlace place, uint rules, out khaoz_nav_refusal refusal, uint chosen = AllBlocks)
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
            Assert.Equal(0, khaoz_nav_square_read(bytes, (ulong)file.Length, &expected, chosen, &blocks, refused));
        return blocks;
    }
}
