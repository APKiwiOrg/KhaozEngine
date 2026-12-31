using System;
using System.IO;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_parameter;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_presence;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileProductReadTests
{
    private static ulong Check(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_operation operation) =>
        TileVersionReads.Check(lease, TileVersionReads.Request(context, operation)).generation;

    private static khaoz_tiles_admission_reason Reason(ulong lease, khaoz_tiles_read_context context,
        khaoz_tiles_operation operation) =>
        Assert.Throws<TileAdmissionException>(() => Check(lease, context, operation)).Reason;

    /// <summary>One plane with one raised corner.</summary>
    private static TileWorldDocument OnePlane()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.Heights = new(TileRegion.TileCount);
        plane.Heights[0] = 1;
        return document;
    }

    [NativeFact]
    public void EarlierPairStaysOnItsPublicationAcrossRefreshAndDisposal()
    {
        var document = Complete();
        var first = Catalogs();
        using var owner = TileVersionReads.Open(document);
        using var held = Read(document, first);
        ulong lease = held.ProductLease(out var context);

        document.GetRegion(default)!.Planes[0].Heights![0] = 70;
        using var restored = Read(document, first);
        Assert.True(restored.Version.Generation > held.Version.Generation);
        ulong currentToken = restored.ProductLease(out var current);
        Assert.Equal(restored.Version.Generation, Check(currentToken, current, KHAOZ_TILES_RESIDENTS));
        Assert.Equal(context, current);

        var different = Catalogs();
        different.Archetypes["oak"].SizeX = 3;
        using var replaced = Read(document, different);
        ulong newer = replaced.ProductLease(out current);
        Assert.Equal(context.expected_lineage, current.expected_lineage);
        Assert.NotEqual(context.expected_binding, current.expected_binding);
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Reason(newer, context, KHAOZ_TILES_CATALOG));
        Assert.Equal(replaced.Version.Generation, Check(newer, context, KHAOZ_TILES_RESIDENTS));

        owner.Dispose();
        using var cleared = Read(document, null);
        newer = cleared.ProductLease(out current);
        Assert.Equal(0UL, current.expected_binding);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE, Reason(newer, current, KHAOZ_TILES_CATALOG));

        var other = Complete();
        using var otherOwner = TileVersionReads.Open(other);
        using var foreign = Read(other, first);
        foreign.ProductLease(out current);
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Reason(lease, current, KHAOZ_TILES_RESIDENTS));

        Assert.Equal(lease, held.ProductLease(out current));
        Assert.Equal(context, current);
        Assert.Equal(held.Version.Generation, Check(lease, context, KHAOZ_TILES_CATALOG));
        Assert.Equal(25, held.CopyRegion(default).Planes[0].Heights![0]);
    }

    [Fact]
    public void OutcomesRebuildTheFailureEachManagedReadThrows()
    {
        const uint key = (uint)KHAOZ_TILES_OUTCOME_HAS_KEY;
        var layers = OnePlane();
        Assert.Equal(1, layers.CornerHeightCm(0, 0, 0));
        Assert.Equal(TileSettings.None, layers.GetSettings(63, 63, 0));
        Assert.Equal(0, layers.GetUnderlay(63, 63, 0));
        AssertSameFailure(() => layers.GetUnderlay(64, 0, 1), Argument(KHAOZ_TILES_PARAMETER_PLANE));
        layers.PlaneCount = 2;
        Assert.Equal(0, layers.GetUnderlay(64, 0, 1));
        AssertSameFailure(() => layers.GetUnderlay(0, 0, 1), Argument(KHAOZ_TILES_PARAMETER_P));
        AssertSameFailure(() => _ = layers.GetRegion(default)!.Plane(1).Heights![0], Argument(KHAOZ_TILES_PARAMETER_P));
        Assert.IsType<ArgumentException>(TileProductOutcome.Read(new()
        {
            kind = (byte)KHAOZ_TILES_OUTCOME_ARGUMENT,
        }).ToException());

        const int last = int.MaxValue / TileRegion.Size;
        Assert.Equal(last * TileRegion.Size, new RegionCoord(last - 1, 0).Rect.X1);
        AssertSameFailure(() => _ = new RegionCoord(last, 0).Rect.X1, new()
        {
            kind = (byte)KHAOZ_TILES_OUTCOME_INVALID_OPERATION, field = (byte)KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE,
            presence = key, rx = last,
        });

        var map = new TileCollisionMap(1);
        AssertSameFailure(() => TileCollision.CanStand(map, 0, 0, 0, 0), Argument(KHAOZ_TILES_PARAMETER_AGENT_SIZE));
        AssertSameFailure(() => TileCollision.CanStep(map, 0, 0, 0, (TileDirection)9), Argument(KHAOZ_TILES_PARAMETER_D));
        AssertSameFailure(() => new TileRect(0, 0, 1, 1).Expand(int.MaxValue), Argument(KHAOZ_TILES_PARAMETER_N) with
        {
            presence = (uint)KHAOZ_TILES_OUTCOME_HAS_INDEX, index = int.MaxValue,
        });
        AssertSameFailure(() => new TileCollisionMap(0), Argument(KHAOZ_TILES_PARAMETER_PLANE_COUNT));
        AssertSameFailure(() => TilePathfinder.FindPath(map, 0, new(0, 0, 0), new(1, 0, 0), maxRadius: 0),
            Argument(KHAOZ_TILES_PARAMETER_MAX_RADIUS));
        AssertSameFailure(() => TilePathfinder.FindPath(map, 0, new(int.MaxValue, 0, 0), new(0, 0, 0)),
            Argument(KHAOZ_TILES_PARAMETER_START));

        static khaoz_tiles_product_outcome Argument(khaoz_tiles_outcome_parameter parameter) => new()
        {
            kind = (byte)KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, parameter = (byte)parameter,
        };
    }

    [Fact]
    public void FailedQueryRowsHoldTheExactExceptionKindAndItsParameterName()
    {
        Assert.Equal("0700000002000000" + "8403000002010100000001" + "850300000b01090000006d6178526164697573",
            Frame(new ArgumentOutOfRangeException("maxRadius")));
        Assert.Equal("0700000002000000" + "8403000002010100000004" + "850300000b0000000000",
            Frame(new InvalidOperationException()));
        Exception[] others = [new ObjectDisposedException("map"), new ArgumentNullException("plane"), new InvalidDataException()];
        foreach (var other in others)
            Assert.Same(other, Assert.ThrowsAny<Exception>(() => TileOutcomeRows.Failure(other)));

        static string Frame(Exception error) =>
            Convert.ToHexStringLower(TileRowCodec.EncodeFrame(7, TileOutcomeRows.Failure(error)).Bytes);
    }

    [Fact]
    public void ZeroIdentifiersCountOnlyWithTheirPresenceBit()
    {
        var value = new khaoz_tiles_product_outcome { kind = (byte)KHAOZ_TILES_OUTCOME_NULL_REFERENCE };
        var absent = TileProductOutcome.Read(value);
        Assert.Null(absent.Region);
        Assert.Null(absent.Plane);
        Assert.Null(absent.Index);
        value.presence = 7;
        var present = TileProductOutcome.Read(value);
        Assert.Equal(default(RegionCoord), present.Region);
        Assert.Equal(0, present.Plane);
        Assert.Equal(0u, present.Index);
        Assert.IsType<NullReferenceException>(present.ToException());
    }

    [Fact]
    public void MalformedOutcomesAreNotManagedFailures()
    {
        khaoz_tiles_product_outcome[] malformed =
        [
            new() { kind = byte.MaxValue },
            new() { kind = (byte)KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE },
            new() { kind = (byte)KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, parameter = 9 },
            new() { kind = (byte)KHAOZ_TILES_OUTCOME_NULL_REFERENCE, parameter = (byte)KHAOZ_TILES_PARAMETER_PLANE },
            new() { kind = (byte)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, field = 11 },
            new() { kind = (byte)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, presence = 8 },
            new() { kind = (byte)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, reserved = 1 },
            new() { presence = (uint)KHAOZ_TILES_OUTCOME_HAS_INDEX },
        ];
        foreach (var value in malformed)
            Assert.Throws<InvalidDataException>(() => TileProductOutcome.Read(value));
    }

    [Fact]
    public void ARefusalOrTransportErrorIsReportedBeforeAnOutcome()
    {
        var outcome = new khaoz_tiles_product_outcome { kind = (byte)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE };
        var refusal = new khaoz_tiles_refusal
        {
            present = 1, has_reason = 1, reason = (uint)KHAOZ_TILES_WRONG_LINEAGE,
            family = (byte)khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_ADMISSION,
        };
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Assert.Throws<TileAdmissionException>(() =>
            TileProductOutcome.ThrowIfFailed((int)KHAOZ_OK, outcome, refusal)).Reason);
        Assert.Throws<InvalidOperationException>(() =>
            TileProductOutcome.ThrowIfFailed((int)KHAOZ_ERROR_STALE_HANDLE, outcome, default));
        Assert.Throws<IndexOutOfRangeException>(() => TileProductOutcome.ThrowIfFailed((int)KHAOZ_OK, outcome, default));
        TileProductOutcome.ThrowIfFailed((int)KHAOZ_OK, default, default);
    }
}
