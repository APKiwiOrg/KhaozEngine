using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_fatal;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_issue_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_issue_presence;
using static KhaozEngine.Native.Interop.khaoz_tiles_clearance_mesh_failure;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native clearance checks with the live TileWorldClearance, and reads their results for the clearance steps.</summary>
public sealed unsafe class TileClearanceParityTests
{
    private const byte Canary = 0xa5;

    /// <summary>The two facts that a native check takes from its caller.</summary>
    internal readonly record struct Arithmetic(bool FusedSteps, bool SseInverse)
    {
        internal static Arithmetic OfRuntime => new(TileRuntimeMath.FusedSteps, TileRuntimeMath.SseInverse);
    }

    private readonly record struct Room(int Rows, int Tags, int Text);

    /// <summary>One native result, which needs neither its plan nor its meshes.</summary>
    internal sealed class Result(ulong token) : IDisposable
    {
        internal Report Copy()
        {
            Fill(token, default, out var sizes, out _);
            Room room = new((int)sizes.rows_required, (int)sizes.tags_required, (int)sizes.text_required);
            Assert.Equal((int)KHAOZ_OK, Fill(token, room, out var counts, out var report));
            Assert.Equal(room, new((int)counts.rows_written, (int)counts.tags_written, (int)counts.text_written));
            return report;
        }

        internal int Copy(int rows, int tags, int text, out khaoz_tiles_clearance_issue_counts counts, out Report report) =>
            Fill(token, new(rows, tags, text), out counts, out report);

        public void Dispose() => Assert.Equal((int)KHAOZ_OK, khaoz_tiles_release_clearance_result(token));
    }

    /// <summary>The copied records of one result.</summary>
    internal sealed record Report(khaoz_tiles_clearance_issue[] Issues, khaoz_tiles_text_range[] Tags, byte[] Text, khaoz_tiles_clearance_failure Failure)
    {
        internal string? TextOf(khaoz_tiles_text_range range) => TileWalkRowsParityTests.Text(Text, range);

        internal string?[] TagsOf(khaoz_tiles_clearance_issue issue) =>
            Array.ConvertAll(Tags.AsSpan((int)issue.tag_offset, (int)issue.tag_count).ToArray(), TextOf);

        internal byte[] AllBytes() =>
            [.. MemoryMarshal.AsBytes<khaoz_tiles_clearance_issue>(Issues), .. MemoryMarshal.AsBytes<khaoz_tiles_text_range>(Tags), .. Text];

        /// <summary>The rows of a check step, or those of a report step, which add the identifiers behind each issue.</summary>
        internal IEnumerable<TileRow> Rows(bool report)
        {
            if (Failure.kind == (byte)KHAOZ_TILES_CLEARANCE_FATAL_NONE)
                return [new(1, TileFieldType.U32, (uint)Issues.Length), .. Issues.SelectMany(issue => Fields(issue, report))];
            Assert.Equal((byte)KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT, Failure.kind);
            return
            [
                .. TileOutcomeRows.Failure(TileProductOutcome.Read(Failure.outcome).ToException()!),
                Whole(19, Failure.region.rx), Whole(20, Failure.region.rz), new(21, TileFieldType.U32, Failure.slot),
                new(22, TileFieldType.I64, (ulong)Failure.object_id), Whole(23, Failure.plane),
            ];
        }

        private TileRow[] Fields(khaoz_tiles_clearance_issue issue, bool report)
        {
            TileRow kind = new(2, TileFieldType.U8, issue.code);
            switch ((khaoz_tiles_clearance_issue_code)issue.code)
            {
                case KHAOZ_TILES_CLEARANCE_RULE_ISSUE:
                    TileRow[] tags = [new(24, TileFieldType.U32, issue.tag_count), .. TagsOf(issue).Select(tag => Units(25, tag))];
                    return [kind, Units(3, issue.rule), new(4, TileFieldType.Bool, issue.side), .. report ? tags : []];
                case KHAOZ_TILES_CLEARANCE_MESH_ISSUE:
                    var failure = (khaoz_tiles_clearance_mesh_failure)issue.mesh_failure;
                    bool refused = failure is >= KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE and <= KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE;
                    string? parameter = !refused ? null : failure == KHAOZ_TILES_CLEARANCE_MESH_POSITION_NOT_FINITE ? "positions" : "indices";
                    int reason = refused ? ClearanceRulesOracle.RefusedGeometry
                        : failure == KHAOZ_TILES_CLEARANCE_MESH_TOO_MANY_CELLS ? ClearanceRulesOracle.TooManyCells : (int)failure;
                    return
                    [
                        kind, Units(5, issue.piece), Units(6, report || reason != ClearanceRulesOracle.Blank ? issue.mesh_ref : default),
                        new(7, TileFieldType.U8, (uint)reason),
                        new(8, TileFieldType.I64, (ulong)issue.requested_cells, Present: Has(KHAOZ_TILES_CLEARANCE_HAS_CELLS)),
                        TileRow.String(9, TileFieldType.Utf8, parameter),
                        new(10, TileFieldType.U32, issue.element, Present: Has(KHAOZ_TILES_CLEARANCE_HAS_ELEMENT)),
                        .. report ? [new(26, TileFieldType.U32, issue.resource, Present: Has(KHAOZ_TILES_CLEARANCE_HAS_RESOURCE))] : Array.Empty<TileRow>(),
                    ];
                case KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE:
                    Assert.True(Has(KHAOZ_TILES_CLEARANCE_HAS_PLACE));
                    var (subject, obstacle) = (issue.subject, issue.obstacle);
                    TileRow[] objects = [Units(27, subject.archetype), Units(28, obstacle.archetype), .. Tile(29, obstacle.tile)];
                    return
                    [
                        kind, Units(3, issue.rule), Whole(11, issue.region.rx), Whole(12, issue.region.rz), .. Tile(13, subject.tile),
                        new(16, TileFieldType.I64, (ulong)subject.id), new(17, TileFieldType.I64, (ulong)obstacle.id), TileRow.Float(18, issue.depth),
                        .. report ? objects : [],
                    ];
                default:
                    throw new InvalidOperationException($"Unknown issue code {issue.code}.");
            }

            bool Has(khaoz_tiles_clearance_issue_presence part) => (issue.presence & (byte)part) != 0;
        }

        private static TileRow[] Tile(uint first, khaoz_tiles_tile_coord tile) => [Whole(first, tile.x), Whole(first + 1, tile.z), Whole(first + 2, tile.plane)];

        private TileRow Units(uint id, khaoz_tiles_text_range range) => Units(id, TextOf(range));

        private static TileRow Units(uint id, string? text) => TileRow.String(id, TileFieldType.RawUtf16LE, text);

        private static TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value);
    }

    [NativeFact]
    public void ResultOutlivesItsPlanAndOwnsEveryIdentifier()
    {
        const string rule = "caf\u00e9", first = "\ud800", second = "\ud83d\ude00";
        var document = new TileWorldDocument { PlaneCount = 2 };
        document.GetOrCreateRegion(default).Objects.AddRange([
            new() { Id = 7, ArchetypeId = "o", X = 1, Z = 2 }, new() { Id = -3, ArchetypeId = "s", X = 2, Z = 1 }, new() { Id = 5, ArchetypeId = "m" }]);
        document.SetClearance(new("meshes", 1f, rules: [new("lost", ["s"], [first, second]), new(rule, ["s"], ["o"])]));
        var catalogs = Load(['m', 'o', 's']);
        foreach (var (key, id, mesh, tag) in ((string, string, string, string)[])[("m", "x\udc00", "\u3042", "s"), ("o", "o", "slab", "o"), ("s", "z", "dot", "s")])
            (catalogs.Archetypes[key].Id, catalogs.Archetypes[key].MeshRef, catalogs.Archetypes[key].Tags) = (id, mesh, [tag]);
        ClearanceRulesOracle.Source[] sources =
        [
            Loaded("slab", [new(-2f, 2f, -2f), new(2f, 2f, -2f), new(-2f, 2f, 2f), new(2f, 2f, 2f), default], 0, 1, 2, 1, 3, 2),
            Loaded("dot", [new(0f, 0.5f, 0f)], 0, 0, 0), new("\u3042", ClearanceRulesOracle.Missing, [], []),
        ];
        Result held;
        using (document.NativeMirror) held = Check(document, catalogs, sources, Arithmetic.OfRuntime);
        using var result = held;

        // One array at a time is one short. Its own canaries and those of the arrays with room stay as they are.
        const int rows = 3, tags = 2, text = 2 * (4 + 1 + 2 + 2 + 1 + 4 + 1 + 1);
        foreach (var (rowRoom, tagRoom, textRoom) in ((int, int, int)[])[(rows - 1, tags, text), (rows, tags - 1, text), (rows, tags, text - 1), (0, 0, 0)])
        {
            Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, result.Copy(rowRoom, tagRoom, textRoom, out var counts, out var untouched));
            Assert.Equal(Bytes(new khaoz_tiles_clearance_issue_counts { rows_required = rows, tags_required = tags, text_required = text }), Bytes(counts));
            Assert.All(untouched.AllBytes(), value => Assert.Equal(Canary, value));
        }

        var report = result.Copy();
        Assert.Equal((rows, tags, text), (report.Issues.Length, report.Tags.Length, report.Text.Length));
        Assert.Equal(Bytes(default(khaoz_tiles_clearance_failure)), Bytes(report.Failure));
        var (lost, missing, overlap) = (report.Issues[0], report.Issues[1], report.Issues[2]);
        Assert.Equal(("lost", (byte)khaoz_tiles_clearance_side.KHAOZ_TILES_CLEARANCE_OBSTACLE), (report.TextOf(lost.rule), lost.side));
        Assert.Equal<string?[]>([first, second], report.TagsOf(lost));
        Assert.Equal(("x\udc00", "\u3042", (byte)KHAOZ_TILES_CLEARANCE_MESH_MISSING, 1u),
            (report.TextOf(missing.piece), report.TextOf(missing.mesh_ref), missing.mesh_failure, missing.resource));
        Assert.Equal((rule, "s", "o", 0.5f), (report.TextOf(overlap.rule), report.TextOf(overlap.subject.archetype), report.TextOf(overlap.obstacle.archetype), overlap.depth));
        Assert.Equal((-3L, 2, 1, 7L, 1, 2), (overlap.subject.id, overlap.subject.tile.x, overlap.subject.tile.z, overlap.obstacle.id, overlap.obstacle.tile.x, overlap.obstacle.tile.z));
        Assert.Equal(report.AllBytes(), result.Copy().AllBytes());
    }

    [NativeFact]
    public void GenericTurnsFarFromTheOriginMatchTheLiveCheck()
    {
        const int obstacles = 12, dots = 24;
        (int X, int Z)[] places = [(2003, -1511), (-20011, 13007), (-120011, 90007)];
        int[] keys = [.. Enumerable.Range('A', obstacles), .. Enumerable.Range('a', dots)];
        var catalogs = Load(keys);
        var sources = new List<ClearanceRulesOracle.Source> { Loaded("slab", [new(-1f, 2f, -1f), new(1f, 2f, -1f), new(-1f, 2f, 1f), new(1f, 2f, 1f), default], 0, 1, 2, 1, 3, 2) };
        for (int i = 0; i < keys.Length; i++)
        {
            var archetype = catalogs.Archetypes[Id(keys[i])!];
            (archetype.YawOffsetDegrees, archetype.Tags, archetype.MeshRef) = (i * 23.7f + 4.1f, [i < obstacles ? "o" : "s"], i < obstacles ? "slab" : $"dot{i}");
            if (i >= obstacles) sources.Add(Loaded(archetype.MeshRef, [new((i * 7 % 19 - 9) * 0.1f, 1f, (i * 11 % 19 - 9) * 0.1f)], 0, 0, 0));
        }

        // The depth of a dot at half the height of its slab is its distance from the nearest side, one step for each cell.
        Arithmetic[] forms = [new(false, false), new(true, false), new(true, true), new(false, true)];
        var answers = Array.ConvertAll(forms, _ => new List<TileRow>());
        foreach (var (x, z) in places)
        {
            var document = new TileWorldDocument { PlaneCount = 1 };
            using var mirror = document.NativeMirror;
            var listed = document.GetOrCreateRegion(RegionCoord.Of(x, z)).Objects;
            for (int i = 0; i < obstacles; i++)
            {
                listed.Add(new() { Id = i, ArchetypeId = Id(keys[i])!, X = x + 4 * i, Z = z, Rotation = i });
                for (int dot = 0; dot < dots; dot++)
                    listed.Add(new() { Id = obstacles * (dot + 1) + i, ArchetypeId = Id(keys[obstacles + dot])!, X = x + 4 * i, Z = z, Rotation = dot });
            }
            document.SetClearance(new("meshes", TileClearanceSettings.MinCellSize, rules: [new("near", ["s"], ["o"])]));

            for (int form = 0; form < forms.Length; form++)
            {
                using var result = Check(document, catalogs, [.. sources], forms[form]);
                TileRow[] rows = [.. result.Copy().Rows(report: false)];
                answers[form].AddRange(rows);
                if (forms[form] == Arithmetic.OfRuntime)
                    TileClearanceRuleRows.AssertLive(rows, () => TileWorldClearance.Check(document, catalogs, new TileClearanceRuleRows.Meshes([.. sources])));
            }
        }

        // Without fused steps a turn has the same inverse in both forms, so only the first three answers have to differ.
        for (int form = 1; form < 3; form++)
            for (int other = 0; other < form; other++) Assert.NotEqual(answers[other], answers[form]);
    }

    private static ClearanceRulesOracle.Source Loaded(string reference, Vector3[] points, params int[] indices) =>
        new(reference, ClearanceRulesOracle.Loaded, points, indices);

    /// <summary>Checks a live world natively. The plan and the copied geometry are gone when this returns.</summary>
    internal static Result Check(TileWorldDocument document, TileWorldCatalogs catalogs, ClearanceRulesOracle.Source[] sources, Arithmetic math)
    {
        using var read = Read(document, catalogs);
        using var plan = TilePlanParityTests.Prepare(read, out _)!;
        ClearanceRulesOracle.Source[] acquired = [.. plan.Copy().Select(demand => sources.Single(source => source.Reference == demand.Mesh))];
        Vector3[] positions = [.. acquired.SelectMany(source => source.Points)];
        int[] indices = [.. acquired.SelectMany(source => source.Indices)];
        var meshes = new khaoz_tiles_clearance_mesh_desc[acquired.Length];
        ulong token;
        fixed (Vector3* points = positions)
        fixed (int* corners = indices)
        fixed (khaoz_tiles_clearance_mesh_desc* rows = meshes)
        {
            var point = (khaoz_tiles_vec3*)points;
            int* corner = corners;
            for (int i = 0; i < acquired.Length; i++)
            {
                var source = acquired[i];
                rows[i] = new()
                {
                    byte_size = (uint)sizeof(khaoz_tiles_clearance_mesh_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION, ordinal = (uint)i,
                    outcome = (byte)(source.Outcome switch
                    {
                        ClearanceRulesOracle.Loaded => khaoz_tiles_acquisition.KHAOZ_TILES_ACQUISITION_LOADED,
                        ClearanceRulesOracle.Missing => khaoz_tiles_acquisition.KHAOZ_TILES_ACQUISITION_MISSING,
                        ClearanceRulesOracle.NullSuccess => khaoz_tiles_acquisition.KHAOZ_TILES_ACQUISITION_NULL_SUCCESS,
                        ClearanceRulesOracle.ArgumentFailure => khaoz_tiles_acquisition.KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE,
                        _ => throw new InvalidOperationException($"Unknown source outcome {source.Outcome}."),
                    }),
                    positions = point, position_count = (uint)source.Points.Length, indices = corner, index_count = (uint)source.Indices.Length,
                };
                point += source.Points.Length;
                corner += source.Indices.Length;
            }
            var facts = new khaoz_tiles_clearance_math
            {
                byte_size = (uint)sizeof(khaoz_tiles_clearance_math), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                fused_steps = (byte)(math.FusedSteps ? 1 : 0), sse_inverse = (byte)(math.SseInverse ? 1 : 0),
            };
            khaoz_tiles_refusal refusal;
            TileNativeRefusal.ThrowIfFailed(khaoz_tiles_check_clearance(plan.Token, &facts, rows, (uint)meshes.Length, &token, &refusal), refusal);
        }
        MemoryMarshal.AsBytes(positions.AsSpan()).Fill(Canary);
        MemoryMarshal.AsBytes(indices.AsSpan()).Fill(Canary);
        return new(token);
    }

    private static byte[] Bytes<T>(T record) where T : unmanaged => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in record)).ToArray();

    /// <summary>Copies into fresh arrays of this size that hold canaries before the call.</summary>
    private static int Fill(ulong result, Room room, out khaoz_tiles_clearance_issue_counts counts, out Report report)
    {
        var (issues, tags, text) = (new khaoz_tiles_clearance_issue[room.Rows], new khaoz_tiles_text_range[room.Tags], new byte[room.Text]);
        MemoryMarshal.AsBytes(issues.AsSpan()).Fill(Canary);
        MemoryMarshal.AsBytes(tags.AsSpan()).Fill(Canary);
        text.AsSpan().Fill(Canary);
        khaoz_tiles_refusal refusal;
        int status;
        fixed (khaoz_tiles_clearance_issue* rows = issues)
        fixed (khaoz_tiles_text_range* ranges = tags)
        fixed (byte* units = text)
        fixed (khaoz_tiles_clearance_issue_counts* sizes = &counts)
        {
            var buffers = new khaoz_tiles_clearance_issue_buffers
            {
                rows = rows, row_capacity = (uint)issues.Length, tags = ranges, tag_capacity = (uint)tags.Length, text = units, text_capacity = (uint)text.Length,
            };
            status = khaoz_tiles_read_clearance_issues(result, &buffers, sizes, &refusal);
        }
        Assert.Equal(default, refusal);
        report = new(issues, tags, text, counts.failure);
        return status;
    }
}
