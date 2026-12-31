using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares standing and stepping on a leased flag map and on the live one with the frozen rules, and replays the movement steps.</summary>
public sealed unsafe class TileMovementParityTests
{
    /// <summary>One step of a body, or its standing when there is no direction.</summary>
    internal readonly record struct Query(TileCoord Tile, TileDirection? Direction, int BodySize)
    {
        internal bool Live(TileCollisionMap map) => Direction is { } direction
            ? TileCollision.CanStep(map, Tile.X, Tile.Z, Tile.Plane, direction, BodySize)
            : TileCollision.CanStand(map, Tile.X, Tile.Z, Tile.Plane, BodySize);

        internal bool Frozen(MovementOracle.Map map) => Direction is { } direction
            ? MovementOracle.CanStep(map, Tile.X, Tile.Z, Tile.Plane, (byte)direction, BodySize)
            : MovementOracle.CanStand(map, Tile.X, Tile.Z, Tile.Plane, BodySize);
    }

    /// <summary>A live map and its native copy, which have to answer every query as the frozen rules do.</summary>
    private sealed class MirroredMap : IDisposable
    {
        private readonly TileCollisionMap _live;
        private readonly MovementOracle.Map _frozen;
        private readonly TileStoreHandle _owner, _lease;
        private readonly khaoz_tiles_read_context _context;

        internal MirroredMap(TileCollisionMap live)
        {
            _live = live;
            _frozen = TileFrozenMaps.Of(live);
            _owner = TileVersionReads.Create(out ulong writer);
            _context = TileMapParityTests.Context(TileMapParityTests.Send(writer, TileMapParityTests.Capture(live), [], default));
            _lease = TileVersionReads.Lease(writer, out _);
        }

        internal bool Allows(Query query)
        {
            bool allowed = _lease.Borrow(token => Ask(token, _context, query, out var outcome) && outcome.kind == 0);
            bool expected = query.Frozen(_frozen);
            Assert.Equal((query, expected, expected), (query, allowed, query.Live(_live)));
            return allowed;
        }

        public void Dispose()
        {
            _lease.Dispose();
            _owner.Dispose();
        }
    }

    [NativeFact]
    public void DestinationWallStopsAnOtherwiseOpenStep()
    {
        TileCoord near = new(-1, 9, 0), far = new(0, 9, 0);
        using var walled = new MirroredMap(Seam(TileCollisionFlags.WallW));
        using var clear = new MirroredMap(Seam(TileCollisionFlags.None));
        Query[] crossings =
        [
            new(near, TileDirection.E, 1), new(far, TileDirection.W, 1), new(near with { X = -2 }, TileDirection.E, 2),
            new(near with { Z = 8 }, TileDirection.NE, 1), new(near, null, 2),
        ];
        foreach (var crossing in crossings)
        {
            Assert.False(walled.Allows(crossing));
            Assert.True(clear.Allows(crossing));
        }
        Assert.True(walled.Allows(new(near, TileDirection.N, 1)));

        TileCollisionMap Seam(TileCollisionFlags wall)
        {
            var map = new TileCollisionMap(1);
            map.EnsureRegion(near.Region);
            map.EnsureRegion(far.Region);
            map.Or(far.X, far.Z, 0, wall);
            return map;
        }
    }

    [NativeFact]
    public void EachFlagNearABodyAnswersAsTheLiveMap()
    {
        // One flag on one of the 25 tiles that a body of up to three tiles can stand on or step to.
        const int flags = 16, reach = 5, square = 8, row = TileRegion.Size / square;
        var map = new TileCollisionMap(1);
        var bodies = new List<TileCoord>();
        for (int i = 0; i < flags * reach * reach; i++)
        {
            RegionCoord region = new(i / (row * row) - 3, -1);
            map.EnsureRegion(region);
            TileCoord body = new(region.OriginX + i % row * square + 2, region.OriginZ + i / row % row * square + 2, 0);
            int near = i / flags;
            map.Or(body.X + near % reach - 1, body.Z + near / reach - 1, 0, (TileCollisionFlags)(1 << i % flags));
            bodies.Add(body);
        }

        using var mirrored = new MirroredMap(map);
        TileDirection?[] moves = [null, .. TileDirections.All];
        bool[] answers = [.. bodies.SelectMany(body => moves.SelectMany(move => Enumerable.Range(1, 3)
            .Select(size => mirrored.Allows(new(body, move, size)))))];
        Assert.Contains(true, answers);
        Assert.Contains(false, answers);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        uint operation = payload.ReadUInt32();
        if (operation is not (MovementOracle.CanStandOperation or MovementOracle.CanStepOperation))
            throw new InvalidDataException($"Unknown movement operation {operation}.");
        var map = new TileCollisionMap(payload.ReadInt32());
        Query[] queries = TileMapParityTests.Many(payload, () => new Query(
            new(payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32()),
            operation == MovementOracle.CanStepOperation ? (TileDirection)checked((byte)payload.ReadUInt32()) : null, payload.ReadInt32()));

        List<TileRow> live = [], asked = [];
        TileMapParityTests.PublishPatches(payload, map,
            () => live.AddRange(queries.SelectMany(query => LiveRows(map, query))),
            (lease, context) => asked.AddRange(queries.SelectMany(query => NativeRows(lease, context, query))));
        TileOracleTests.AssertRows(command, [.. live]);
        return TileOracleTests.AssertRows(command, [.. asked]);
    }

    private static TileRow[] LiveRows(TileCollisionMap map, Query query)
    {
        try
        {
            return Row(query.Live(map));
        }
        catch (ArgumentOutOfRangeException error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] NativeRows(ulong lease, khaoz_tiles_read_context context, Query query)
    {
        bool allowed = Ask(lease, context, query, out var outcome);
        return TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : Row(allowed);
    }

    private static TileRow[] Row(bool allowed) => [new(1, TileFieldType.Bool, allowed ? 1u : 0u)];

    private static bool Ask(ulong lease, khaoz_tiles_read_context context, Query query, out khaoz_tiles_product_outcome outcome)
    {
        var tile = new khaoz_tiles_tile_coord { x = query.Tile.X, z = query.Tile.Z, plane = query.Tile.Plane };
        byte result;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = query.Direction is { } direction
            ? khaoz_tiles_can_step(lease, &context, tile, (byte)direction, query.BodySize, &result, &failure, &refusal)
            : khaoz_tiles_can_stand(lease, &context, tile, query.BodySize, &result, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        Assert.InRange(result, 0, failure.kind == 0 ? 1 : 0);
        return result != 0;
    }
}
