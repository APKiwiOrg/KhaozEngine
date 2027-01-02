using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>The blocks of one baked profile and the path world that they are loaded into, as a loader would.</summary>
internal sealed unsafe class PathWorldLoader : IDisposable
{
    private GroundNavigation _whole;
    private GroundNativeDescents? _descents;
    private readonly PathWorldPlace _place;
    private readonly khaoz_nav_square_body _body;
    private readonly NavNativeHandle _budget;
    private readonly Dictionary<NavBlockPlace, byte[]> _files = [];
    private readonly SortedDictionary<int, PhysicsNavWater> _edits = [];
    private readonly HashSet<NavBlockPlace> _loaded = [];

    /// <summary>Makes a path world with no block loaded.</summary>
    internal PathWorldLoader(GroundNavigation whole, PathWorldPlace? place = null,
        ulong oldBlockBytes = KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES, uint blockLimit = 0)
    {
        _whole = whole;
        _place = place ?? PathWorldPlace.Hidden(whole);
        _body = new() { numbers = GroundNativeMapBuilder.Body(whole) };
        _budget = NavNativeHandle.CreateBudget(oldBlockBytes);
        PhysicsNavBakeOptions options = whole.Footprint.Columns.Options;
        NavNativeHandle world = PathWorldFixture.Create(whole, _body, _place, [], _budget);
        World = new(world, new(options.CellSize, _place.OriginX, _place.OriginZ, PathWorldFixture.Edge(options)), blockLimit);
        Navigation = new(World, 0, whole.Identity.Tuning, whole.Footprint.Areas, new GroundProfileOptions
        {
            Aquatic = whole.Aquatic, MaxDropMetres = whole.MaxDropMetres, AllowTerrainDescents = whole.AllowTerrainDescents,
        });
        PhysicsNavColumns ground = whole.Footprint.Columns;
        for (int z = Block(_place.Z); z <= Block(_place.Z + ground.Height - 1); z++)
            for (int x = Block(_place.X); x <= Block(_place.X + ground.Width - 1); x++)
                Blocks.Add(new(x, z));
    }

    internal NavPathWorld World { get; }

    /// <summary>The profile over the path world.</summary>
    internal GroundNavigation Navigation { get; }

    /// <summary>Every block of the map, by row and column.</summary>
    internal List<NavBlockPlace> Blocks { get; } = [];

    /// <summary>The block of a point.</summary>
    internal NavBlockPlace BlockAt(Vector3 point)
    {
        (int x, int z) = World.Frame.ColumnOf(point.X, point.Z);
        return new(Block(x), Block(z));
    }

    /// <summary>What the last change allocated in C# beside the loader's own lists.</summary>
    internal long LastChangeBytes { get; private set; }

    internal khaoz_nav_old_blocks OldBlocks => _budget.OldBlocks();

    /// <summary>Whether a path world can hold the map. A square has limits that a whole map does not have.</summary>
    internal bool CanLoad() => Blocks.TrueForAll(block => Written(SquareOf(block)) is not null);

    internal PathWorldLoader LoadAll()
    {
        Load([.. Blocks]);
        return this;
    }

    internal void Load(params NavBlockPlace[] places) => Assert.Equal(0u, Change(places, []).reason);

    internal void Unload(params NavBlockPlace[] places) => Assert.Equal(0u, Change([], places).reason);

    /// <summary>Edits a block without a change to any route, and puts in every loaded square whose file is another one
    /// then. Water far below the ground is such an edit.</summary>
    internal khaoz_nav_refusal Edit(NavBlockPlace place)
    {
        PhysicsNavColumns ground = _whole.Footprint.Columns;
        int x = Math.Clamp(64 * place.X + 32 - _place.X, 0, ground.Width - 1);
        int z = Math.Clamp(64 * place.Z + 32 - _place.Z, 0, ground.Height - 1);
        int cell = z * ground.Width + x;
        float height = _edits.TryGetValue(cell, out PhysicsNavWater before) ? before.SurfaceY - 1f : -1000f;
        _edits[cell] = new(cell, height, 0u);
        var old = new Dictionary<NavBlockPlace, byte[]>(_files);
        _files.Clear();
        return Change([.. _loaded.Where(held => !old[SquareOf(held)].AsSpan().SequenceEqual(File(SquareOf(held))))], []);
    }

    /// <summary>Replaces every loaded block with that of another profile of the same columns. Its records are its own or
    /// these.</summary>
    internal void Show(GroundNavigation other, GroundNativeDescents? descents = null)
    {
        _whole = other;
        _descents = descents;
        _files.Clear();
        Load([.. _loaded]);
    }

    internal khaoz_nav_refusal Change(NavBlockPlace[] places, NavBlockPlace[] remove)
    {
        NavBlockChange kind = places.Any(_loaded.Contains) ? NavBlockChange.Replaces : NavBlockChange.LoadsOrRemoves;
        ulong[] blocks = [.. places.Select(Read)];
        try
        {
            khaoz_nav_block_place[] gone = [.. remove.Select(place => new khaoz_nav_block_place { x = place.X, z = place.Z })];
            long before = GC.GetAllocatedBytesForCurrentThread();
            khaoz_nav_refusal refusal = World.Change(blocks, gone, kind);
            LastChangeBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (refusal.present != 0) return refusal;
            _loaded.UnionWith(places);
            _loaded.ExceptWith(remove);
            return refusal;
        }
        finally
        {
            foreach (ulong token in blocks) Assert.Equal(0, khaoz_nav_blocks_release(token));
        }
    }

    /// <summary>Loads what the movers asked for since the last call, and says how much that was.</summary>
    internal int LoadWanted()
    {
        var wanted = new List<NavBlockPlace>();
        World.TakeWanted(wanted);
        if (wanted.Count > 0) Load([.. wanted]);
        return wanted.Count;
    }

    private ulong Read(NavBlockPlace place)
    {
        NavBlockPlace square = SquareOf(place);
        uint chosen = 1u << (place.X - 4 * square.X + 4 * (place.Z - 4 * square.Z));
        ulong blocks = PathWorldFixture.Read(File(square), _body, square.X, square.Z, _whole.Footprint.Columns.Options,
            _place, PathWorldFixture.Rules, out khaoz_nav_refusal refused, chosen);
        Assert.Equal(0u, refused.present);
        return blocks;
    }

    private byte[] File(NavBlockPlace square) => Assert.IsType<byte[]>(Written(square));

    private byte[]? Written(NavBlockPlace square)
    {
        if (_files.TryGetValue(square, out byte[]? file)) return file;
        PhysicsNavColumns ground = _whole.Footprint.Columns;
        PhysicsNavWater[] water = [.. ground.Water.ToArray().Where(row => !_edits.ContainsKey(row.Cell))
            .Concat(_edits.Values).OrderBy(row => row.Cell)];
        file = PathWorldFixture.TryWrite(_whole, ground, _body, square.X, square.Z, _place, water,
            _descents ??= GroundNativeDescents.Of(_whole));
        if (file is not null) _files.Add(square, file);
        return file;
    }

    private static int Block(int column) => column >> NavWorldFrame.BlockShift;

    private static NavBlockPlace SquareOf(NavBlockPlace block) => new(block.X >> 2, block.Z >> 2);

    public void Dispose()
    {
        World.Dispose();
        _budget.Dispose();
    }
}
