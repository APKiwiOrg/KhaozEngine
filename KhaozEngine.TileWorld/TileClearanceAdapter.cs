using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_acquisition;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_fatal;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_issue_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_mesh_failure;

namespace KhaozEngine.TileWorld;

/// <summary>The native clearance check does not take this world. MeshRef names a mesh with too many samples, and is null when the native plan refused the world.</summary>
internal sealed class TileClearanceUnsupportedException(string? meshRef) : NotSupportedException(meshRef is null
    ? "The native clearance check does not take this world, for example because of an archetype without an id."
    : $"The native clearance check does not take mesh '{meshRef}', which needs too many samples.")
{
    internal string? MeshRef { get; } = meshRef;
}

/// <summary>What the source gave for one scheduled mesh. Its geometry is a copy, and its reason only goes into a message.</summary>
internal readonly record struct TileAcquiredMesh(khaoz_tiles_acquisition Outcome, Vector3[] Positions, int[] Indices, string? Reason = null);

/// <summary>The copied records of one native clearance result.</summary>
internal sealed record TileClearanceReport(khaoz_tiles_clearance_issue[] Issues, khaoz_tiles_text_range[] Tags, byte[] Text,
    khaoz_tiles_clearance_failure Failure)
{
    internal string? TextOf(khaoz_tiles_text_range range) => Read(Text, range);

    internal string?[] TagsOf(in khaoz_tiles_clearance_issue issue) =>
        Array.ConvertAll(Tags.AsSpan((int)issue.tag_offset, (int)issue.tag_count).ToArray(), TextOf);

    internal static string? Read(byte[] utf16, khaoz_tiles_text_range range)
    {
        if (range.present == 0) return null;
        if (((range.offset_bytes | range.length_bytes) & 1) != 0) throw new InvalidDataException("Invalid native clearance text.");
        return new(MemoryMarshal.Cast<byte, char>(utf16.AsSpan((int)range.offset_bytes, (int)range.length_bytes)));
    }
}

/// <summary>Runs the native clearance check on meshes that the calling thread loads.</summary>
internal static unsafe class TileClearanceAdapter
{
    /// <summary>The native answer to <see cref="TileWorldClearance.Check"/> for the borrowed world, whatever the source edits meanwhile.</summary>
    internal static IReadOnlyList<TileWorldIssue> Check(in TileVersionHold world, ITileMeshGeometry meshes,
        bool throwOnCorruptIndex = false)
    {
        ArgumentNullException.ThrowIfNull(meshes);
        using var plan = Prepare(world);
        string[] schedule = Schedule(plan);
        var acquired = new TileAcquiredMesh[schedule.Length];
        for (int i = 0; i < schedule.Length; i++) acquired[i] = Acquire(meshes, schedule[i]);
        using var result = Run(plan, acquired, TileRuntimeMath.FusedSteps, TileRuntimeMath.SseInverse);
        var report = Copy(result);
        if (throwOnCorruptIndex && Array.Exists(report.Issues,
                static issue => issue.mesh_failure == (byte)KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE))
            throw new IndexOutOfRangeException();
        if (ToException(report.Failure, schedule) is { } failure) throw failure;
        return Array.ConvertAll(report.Issues, issue => ToIssue(report, issue, acquired));
    }

    /// <summary>Fixes the world of one check before its first mesh. The plan needs neither the borrow nor the document.</summary>
    internal static TileStoreHandle Prepare(in TileVersionHold world)
    {
        ulong lease = world.ProductLease(out var context), token;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_prepare_clearance(lease, &context, &token, &outcome, &refusal);
        if (status == (int)KHAOZ_ERROR_UNSUPPORTED) throw new TileClearanceUnsupportedException(meshRef: null);
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        return TileStoreHandle.AdoptClearancePlan(token);
    }

    /// <summary>The meshes of a plan in the order of their loads, each once.</summary>
    internal static string[] Schedule(TileStoreHandle plan) => plan.Borrow(CopySchedule);

    /// <summary>Checks a plan with one entry for each scheduled mesh, in the arithmetic that the two facts name.</summary>
    internal static TileStoreHandle Run(TileStoreHandle plan, TileAcquiredMesh[] meshes, bool fusedSteps, bool sseInverse)
    {
        var math = new khaoz_tiles_clearance_math
        {
            byte_size = (uint)sizeof(khaoz_tiles_clearance_math), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            fused_steps = (byte)(fusedSteps ? 1 : 0), sse_inverse = (byte)(sseInverse ? 1 : 0),
        };
        var rows = new khaoz_tiles_clearance_mesh_desc[meshes.Length];
        var pins = new List<MemoryHandle>(2 * meshes.Length);
        try
        {
            for (int i = 0; i < meshes.Length; i++)
            {
                var (outcome, positions, indices, _) = meshes[i];
                rows[i] = new()
                {
                    byte_size = (uint)sizeof(khaoz_tiles_clearance_mesh_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    ordinal = (uint)i, outcome = (byte)outcome,
                    positions = (khaoz_tiles_vec3*)Pin(positions), position_count = (uint)positions.Length,
                    indices = (int*)Pin(indices), index_count = (uint)indices.Length,
                };
            }
            return TileStoreHandle.AdoptClearanceResult(plan.Borrow(token => CheckRows(token, math, rows)));
        }
        finally
        {
            foreach (var pin in pins) pin.Dispose();
        }

        void* Pin<T>(T[] values)
        {
            var pin = values.AsMemory().Pin();
            pins.Add(pin);
            return pin.Pointer;
        }
    }

    internal static TileClearanceReport Copy(TileStoreHandle result) => result.Borrow(CopyResult);

    /// <summary>What the managed check throws where a native one ended early, or null.</summary>
    internal static Exception? ToException(in khaoz_tiles_clearance_failure failure, string[] schedule) => (khaoz_tiles_clearance_fatal)failure.kind switch
    {
        KHAOZ_TILES_CLEARANCE_FATAL_NONE => null,
        KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT => TileProductOutcome.Read(failure.outcome).ToException()
            ?? throw new InvalidDataException("A failed placement without an outcome."),
        KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE => new ArgumentException("The obstacle transform is not invertible.", "obstacleToWorld"),
        KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES => new TileClearanceUnsupportedException(schedule[failure.resource]),
        _ => throw new InvalidDataException("Unknown native clearance failure."),
    };

    private static TileAcquiredMesh Acquire(ITileMeshGeometry source, string meshRef)
    {
        try
        {
            if (!source.TryLoad(meshRef, out ClearanceMesh? mesh, out string? error))
                return new(KHAOZ_TILES_ACQUISITION_MISSING, [], [], error ?? "the mesh could not be read");
            return mesh is null
                ? new(KHAOZ_TILES_ACQUISITION_NULL_SUCCESS, [], [], "the mesh source reported success but returned no mesh")
                : new(KHAOZ_TILES_ACQUISITION_LOADED, [.. mesh.Positions], [.. mesh.Indices]);
        }
        catch (ArgumentException refused)
        {
            return new(KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE, [], [], refused.Message);
        }
    }

    private static TileWorldIssue ToIssue(TileClearanceReport report, in khaoz_tiles_clearance_issue issue, TileAcquiredMesh[] acquired)
    {
        switch ((khaoz_tiles_clearance_issue_code)issue.code)
        {
            case KHAOZ_TILES_CLEARANCE_RULE_ISSUE:
                string side = issue.side == (byte)khaoz_tiles_clearance_side.KHAOZ_TILES_CLEARANCE_SUBJECT ? "subject" : "obstacle";
                return new(TileWorldClearance.RuleCode,
                    $"rule '{report.TextOf(issue.rule)}': {side} tags [{string.Join(", ", report.TagsOf(issue))}] match no archetype in the catalogs", null, null);
            case KHAOZ_TILES_CLEARANCE_MESH_ISSUE:
                return new(TileWorldClearance.MeshCode,
                    $"archetype '{report.TextOf(issue.piece)}' mesh '{report.TextOf(issue.mesh_ref)}' cannot be checked: {ReasonOf(issue, acquired)}", null, null);
            case KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE:
                var (rule, subject, obstacle) = (report.TextOf(issue.rule)!, issue.subject, issue.obstacle);
                return new(TileWorldClearance.OverlapCode,
                    string.Create(CultureInfo.InvariantCulture,
                        $"rule '{rule}': {report.TextOf(subject.archetype)} #{subject.id} at ({subject.tile.x}, {subject.tile.z}) plane {subject.tile.plane} is {issue.depth:0.000} m inside {report.TextOf(obstacle.archetype)} #{obstacle.id} at ({obstacle.tile.x}, {obstacle.tile.z}) plane {obstacle.tile.plane}"),
                    new RegionCoord(issue.region.rx, issue.region.rz), new TileCoord(subject.tile.x, subject.tile.z, subject.tile.plane))
                { Overlap = new TileClearanceOverlap(rule, subject.id, obstacle.id, issue.depth) };
            default:
                throw new InvalidDataException("Unknown native clearance issue.");
        }
    }

    private static string ReasonOf(in khaoz_tiles_clearance_issue issue, TileAcquiredMesh[] acquired) => (khaoz_tiles_clearance_mesh_failure)issue.mesh_failure switch
    {
        KHAOZ_TILES_CLEARANCE_MESH_BLANK_REFERENCE => "the archetype has no meshRef",
        KHAOZ_TILES_CLEARANCE_MESH_TOO_MANY_CELLS => new ClearanceTooLargeException(issue.requested_cells).Message,
        // ClearanceMesh accepted this geometry, so only a source that wrote into its arrays afterwards gets here without a reason.
        _ => acquired[issue.resource].Reason ?? "the mesh source changed the mesh to invalid geometry",
    };

    private static string[] CopySchedule(ulong plan)
    {
        khaoz_tiles_clearance_input_buffers buffers = default;
        khaoz_tiles_clearance_input_counts counts;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_clearance_inputs(plan, &buffers, &counts, &refusal);
        // A plan without meshes has nothing to size, so its first call already succeeds.
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var inputs = new khaoz_tiles_clearance_input[counts.rows_required];
        var text = new byte[counts.text_required];
        fixed (khaoz_tiles_clearance_input* rows = inputs)
        fixed (byte* units = text)
        {
            buffers = new() { rows = rows, row_capacity = (uint)inputs.Length, text = units, text_capacity = (uint)text.Length };
            status = khaoz_tiles_read_clearance_inputs(plan, &buffers, &counts, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
        }
        if (counts.rows_written != inputs.Length || counts.text_written != text.Length) throw new InvalidDataException();
        var schedule = new string[inputs.Length];
        for (int i = 0; i < schedule.Length; i++)
            schedule[i] = inputs[i].ordinal == i && TileClearanceReport.Read(text, inputs[i].mesh_ref) is { } mesh ? mesh : throw new InvalidDataException();
        return schedule;
    }

    private static ulong CheckRows(ulong plan, khaoz_tiles_clearance_math math, khaoz_tiles_clearance_mesh_desc[] meshes)
    {
        ulong token;
        khaoz_tiles_refusal refusal;
        fixed (khaoz_tiles_clearance_mesh_desc* rows = meshes)
        {
            int status = khaoz_tiles_check_clearance(plan, &math, rows, (uint)meshes.Length, &token, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
        }
        return token;
    }

    private static TileClearanceReport CopyResult(ulong result)
    {
        khaoz_tiles_clearance_issue_buffers buffers = default;
        khaoz_tiles_clearance_issue_counts counts;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_clearance_issues(result, &buffers, &counts, &refusal);
        // A result without issues has nothing to size, so its first call already succeeds.
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var issues = new khaoz_tiles_clearance_issue[counts.rows_required];
        var tags = new khaoz_tiles_text_range[counts.tags_required];
        var text = new byte[counts.text_required];
        fixed (khaoz_tiles_clearance_issue* rows = issues)
        fixed (khaoz_tiles_text_range* ranges = tags)
        fixed (byte* units = text)
        {
            buffers = new()
            {
                rows = rows, row_capacity = (uint)issues.Length, tags = ranges, tag_capacity = (uint)tags.Length,
                text = units, text_capacity = (uint)text.Length,
            };
            status = khaoz_tiles_read_clearance_issues(result, &buffers, &counts, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
        }
        if (counts.rows_written != issues.Length || counts.tags_written != tags.Length || counts.text_written != text.Length)
            throw new InvalidDataException();
        return new(issues, tags, text, counts.failure);
    }
}
