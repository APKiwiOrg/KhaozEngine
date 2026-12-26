using System;
using System.Collections.Generic;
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

public sealed class TileProductReadTests
{
    private static readonly TileReadScope Height = new([default], Layers: 1, Plane: 0);

    private static unsafe ulong Check(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_operation operation)
    {
        var request = new khaoz_tiles_requirement
        {
            byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            operation = (byte)operation, context = context,
        };
        return TilePatchTests.Check(lease, request).generation;
    }

    private static khaoz_tiles_admission_reason Reason(ulong lease, khaoz_tiles_read_context context,
        khaoz_tiles_operation operation) =>
        Assert.Throws<TileAdmissionException>(() => Check(lease, context, operation)).Reason;

    private static void Admitted(in TileNativeRead read)
    {
        ulong lease = read.ProductLease(out var context);
        Assert.Equal(read.Generation, Check(lease, context, KHAOZ_TILES_RESIDENTS));
    }

    private static T Denied<T>(in TileNativeRead read) where T : Exception => Refused<T>(read, borrow =>
    {
        var context = new khaoz_tiles_read_context { expected_lineage = 1, expected_binding = 1 };
        try
        {
            _ = borrow.ProductLease(out context);
        }
        finally
        {
            Assert.Equal(default, context);
        }
    });

    [NativeFact]
    public void NarrowBorrowCannotSpendFullCoverage()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var mirror = document.StartNativeMirror();
        var full = Read(document, catalogs);
        Admitted(full);
        TileReadScope[] narrower =
            [TileReadScope.Full with { Catalog = false }, TileReadScope.Full with { Clearance = false }, Height];
        foreach (var scope in narrower)
        {
            using var restricted = TileNativeMirror.Read(document, catalogs, scope);
            Assert.True(restricted.SharesPublicationForTests(full));
            Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Denied<TileAdmissionException>(restricted).Reason);
            Admitted(full);
        }

        var copy = full;
        Admitted(copy);
        using var sibling = Read(document, catalogs);
        copy.Dispose();
        using var reused = Read(document, catalogs);
        Denied<ObjectDisposedException>(full);
        Denied<ObjectDisposedException>(copy);
        Admitted(sibling);
        Admitted(reused);
    }

    [NativeFact]
    public void EarlierPairStaysOnItsPublicationAcrossRefreshAndDisposal()
    {
        var document = Complete();
        var first = Catalogs();
        using var mirror = document.StartNativeMirror();
        using var held = Read(document, first);
        ulong lease = held.ProductLease(out var context);

        document.GetRegion(default)!.Planes[0].Heights![0] = 70;
        using var keyed = TileNativeMirror.Read(document, null, Height);
        Assert.True(keyed.Generation > held.Generation);
        Assert.Equal(KHAOZ_TILES_INCOMPLETE_SCOPE, Denied<TileAdmissionException>(keyed).Reason);
        using var restored = Read(document, first);
        Admitted(restored);
        restored.ProductLease(out var current);
        Assert.Equal(context, current);

        using var replaced = Read(document, Catalogs());
        ulong newer = replaced.ProductLease(out current);
        Assert.Equal(context.expected_lineage, current.expected_lineage);
        Assert.NotEqual(context.expected_binding, current.expected_binding);
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Reason(newer, context, KHAOZ_TILES_CATALOG));
        Assert.Equal(replaced.Generation, Check(newer, context, KHAOZ_TILES_RESIDENTS));

        using var cleared = Read(document, null);
        newer = cleared.ProductLease(out current);
        Assert.Equal(0UL, current.expected_binding);
        Assert.Equal(KHAOZ_TILES_CATALOG_UNAVAILABLE, Reason(newer, current, KHAOZ_TILES_CATALOG));

        var other = Complete();
        using var otherMirror = other.StartNativeMirror();
        using var foreign = Read(other, first);
        foreign.ProductLease(out current);
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Reason(lease, current, KHAOZ_TILES_RESIDENTS));

        mirror.Dispose();
        Assert.Equal(lease, held.ProductLease(out current));
        Assert.Equal(context, current);
        Assert.Equal(held.Generation, Check(lease, context, KHAOZ_TILES_CATALOG));
        Assert.Equal(25, held.CopyRegion(default).Planes[0].Heights![0]);
    }

    [NativeFact]
    public void ValuesThatFailOnlyWhenReachedLeaveTheirWorldAdmissible()
    {
        var shortLayers = ShortLayers();
        using var mirror = shortLayers.StartNativeMirror();
        using var held = Read(shortLayers, null);
        Admitted(held);
        shortLayers.PlaneCount = 2;
        using var edited = Read(shortLayers, null);
        Assert.True(edited.Generation > held.Generation);
        Admitted(edited);
        Admitted(held);
        Assert.Equal(1, held.CopyManifestForTests().PlaneCount);
        Assert.Equal(2, edited.CopyManifestForTests().PlaneCount);
        Assert.Single(edited.CopyRegion(default).Planes);

        var nullSlots = NullSlots();
        using var slotMirror = nullSlots.StartNativeMirror();
        using var holes = Read(nullSlots, null);
        Admitted(holes);
        Assert.Equal(0, holes.Admit(KHAOZ_TILES_REGION).canonical_valid);
        Assert.Null(Assert.Single(holes.CopyRegion(default).Objects));
    }

    [Fact]
    public void UnrepresentableInputKeepsItsReasonAndReleasesNoPair()
    {
        var nullPlane = Complete();
        nullPlane.GetRegion(default)!.Planes[1] = null!;
        var nullRegion = Complete();
        ((IDictionary<RegionCoord, TileRegion>)nullRegion.Regions)[default] = null!;
        var nullArchetype = Catalogs();
        ((IDictionary<string, TileObjectArchetype>)nullArchetype.Archetypes)["oak"] = null!;

        Ineligible(nullPlane, Catalogs(), TileLiveIssue.NullPlane);
        Ineligible(nullRegion, Catalogs(), TileLiveIssue.InvalidResident);
        Ineligible(Complete(), nullArchetype, TileLiveIssue.InvalidCatalogEntry);

        static void Ineligible(TileWorldDocument document, TileWorldCatalogs catalogs, TileLiveIssue issue)
        {
            using var mirror = document.StartNativeMirror();
            using var read = Read(document, catalogs);
            Assert.Equal(issue, read.Reason);
            Assert.IsType<InvalidOperationException>(Denied<InvalidOperationException>(read));
        }
    }

    [Fact]
    public void OutcomesRebuildTheFailureEachManagedReadThrows()
    {
        const uint key = (uint)KHAOZ_TILES_OUTCOME_HAS_KEY, plane = (uint)KHAOZ_TILES_OUTCOME_HAS_PLANE,
            index = (uint)KHAOZ_TILES_OUTCOME_HAS_INDEX;
        var layers = ShortLayers();
        Assert.Equal(1, layers.CornerHeightCm(0, 0, 0));
        Assert.Equal(TileSettings.None, layers.GetSettings(63, 63, 0));
        Assert.Equal(0, layers.GetUnderlay(63, 63, 0));
        AssertSameFailure(() => layers.CornerHeightCm(1, 0, 0), new()
        {
            kind = (byte)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, field = (byte)KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
            presence = key | plane | index, index = 1,
        });
        AssertSameFailure(() => layers.GetOverlayShape(0, 0, 0), new()
        {
            kind = (byte)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, field = (byte)KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE,
            presence = key | plane | index,
        });
        AssertSameFailure(() => layers.GetUnderlay(64, 0, 1), Argument(KHAOZ_TILES_PARAMETER_PLANE));
        layers.PlaneCount = 2;
        Assert.Equal(0, layers.GetUnderlay(64, 0, 1));
        AssertSameFailure(() => layers.GetUnderlay(0, 0, 1), Argument(KHAOZ_TILES_PARAMETER_P));
        AssertSameFailure(() => layers.CornerHeightCm(0, 0, 1), Argument(KHAOZ_TILES_PARAMETER_P));

        var holes = NullSlots();
        Assert.Equal(12, holes.CornerHeightCm(63, 63, 0));
        AssertSameFailure(() => TileCollisionBaker.Bake(holes, new()), new()
        {
            kind = (byte)KHAOZ_TILES_OUTCOME_NULL_REFERENCE, field = (byte)KHAOZ_TILES_OUTCOME_FIELD_OBJECTS,
            presence = key | index,
        });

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
        AssertSameFailure(() => new TileRect(0, 0, 1, 1).Expand(int.MaxValue), Argument(KHAOZ_TILES_PARAMETER_N));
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
    }

    [Fact]
    public void MalformedOutcomesAreNotManagedFailures()
    {
        khaoz_tiles_product_outcome[] malformed =
        [
            new() { kind = 5 },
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
