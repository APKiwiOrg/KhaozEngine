using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPreparedRoofTraceTests
{
    [Fact]
    public void PreparedByteBoundariesMatchTheManagedAdmission()
    {
        var rows = File.ReadAllLines(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "map", "roof-byte-limits.tsv"));
        var recorded = new List<string> { rows[0] };
        Assert.True(rows.Length > 1);
        using var documents = MapDocumentSource.FromDocument(new MapDocument());
        var captured = MapPreparedRoofFixture.Capture(documents);
        foreach (string row in rows.Skip(1))
        {
            string[] fields = row.Split('\t');
            int seed = int.Parse(fields[0], CultureInfo.InvariantCulture);
            int distant = int.Parse(fields[2], CultureInfo.InvariantCulture);
            var fixture = new MapPreparedRoofFixture(captured, seed, fields[1], "", true, false, distant);
            var measured = MapMembershipPreparation.Measure(fixture.Scene, out var demand, out _);
            Assert.Equal(MapSceneStatus.CompleteForScope, measured);
            long header = demand.Bytes;
            var admission = new MapSceneAdmission(new MapSceneLimits());
            var baseline = MapRoofEvaluationBuffer.Prepare(fixture.Scene, admission);
            Assert.NotNull(baseline.Buffer);
            baseline.Buffer.PreparationOwnership?.Dispose();
            long minimum = admission.PeakBytes;
            recorded.Add(FormattableString.Invariant($"{seed}\t{fields[1]}\t{distant}\t{header}\t{fields[4]}\t{minimum}"));

            MapRoofEvaluationBufferResult Prepare(long allowance) => MapRoofEvaluationBuffer.Prepare(
                fixture.Scene, new MapSceneAdmission(new MapSceneLimits(MaxPreparedBytes: allowance)));

            var early = Prepare(header - 1);
            Assert.Equal(MapSceneStatus.CapacityExceeded, early.Status);
            Assert.Equal("MaxPreparedBytes", early.Capacity!.LimitName);
            Assert.Equal(header, early.Capacity.Requested);
            var refused = Prepare(minimum - 1);
            Assert.Equal(MapSceneStatus.CapacityExceeded, refused.Status);
            Assert.Equal("MaxPreparedBytes", refused.Capacity!.LimitName);
            Assert.Equal(minimum, refused.Capacity.Requested);
            var accepted = Prepare(minimum);
            Assert.Equal(MapSceneStatus.CompleteForScope, accepted.Status);
            Assert.NotNull(accepted.Buffer);
            accepted.Buffer.PreparationOwnership?.Dispose();
        }
        Fixture("roof-byte-limits.tsv", recorded);
    }

    [Fact]
    public void PreparedRoofRowsAndFirstRefusalsMatchTheNativeTrace()
    {
        const int seeds = 24;
        var scenes = new List<string> { "scenario\tseed\tgeometry\tfault\tbytes\tfaces\tcomplete\twhole\tframe-x\tframe-z\tx0\tz0\tx1\tz1\tsnapshot\tdigest\tpolicy\twitness-complete" };
        var readable = new List<string> { "scenario\tkind\tresult" };
        var compared = new List<string>();
        var words = new MapGroundWords();
        var group = new MapGroundGroup();
        (int Seed, string Geometry, string Fault)[] edges = [
            (6, "", "nested-group"), (6, "", "repeated-room"), (6, "", "missing-room"),
            (6, "", "query-failure"), (6, "", "incomplete"), (6, "", "whole-world"),
            (6, "", "duplicate-roof"), (6, "", "duplicate-group"), (6, "", "missing-roof"),
            (6, "", "missing-group"), (6, "", "bad-first-link"), (6, "", "threshold-first"),
            (6, "", "header-below"), (6, "", "header-at"), (6, "", "header-above"),
            (1, "", "faces-below"), (1, "", "faces-at"), (1, "", "faces-above"),
            (1, "", "compile-below"), (1, "", "compile-at"), (1, "", "compile-above"),
            (6, "far-unloaded", "view-incomplete"),
            (6, "prism-precision", "complete-policy-bad"), (6, "", "complete-policy"),
            (6, "missing-space", "header-below"),
            (6, "", "duplicate-header"), (6, "", "later-higher"), (6, "", "empty-ids"),
            (6, "", "nan"), (6, "", "positive-infinity"), (6, "", "negative-infinity"),
            (6, "", "cold-overflow"), (6, "", "cold-reference-first"),
            (6, "pose-room", "turned-room-roof"), (4, "pose-legacy", "turned-chart"),
            (4, "pose-legacy", "faces-below"), (4, "pose-legacy", "faces-at"),
            (6, "pose-byte-grid", "transformed-bytes-below"), (2, "reused-bands", "reused-bands"),
            (6, "pose-prism-edge-order", "header-at"), (6, "pose-prism-later-record", "header-at"),
            (6, "concave-room", "complete-policy-concave"),
            (6, "nested-room", "complete-policy-nested"),
            (6, "twin-rooms", "complete-policy-peers"),
            (6, "pose-room", "complete-policy-turned"),
            (6, "coverage-outside", "complete-policy-outside"),
            (6, "", "complete-policy-validation-budget"),
            (6, "coverage-separation", "complete-policy-separation"),
            (6, "", "complete-policy-faces-24"), (6, "", "complete-policy-faces-28"),
            (6, "", "complete-policy-shared-24"), (6, "", "complete-policy-shared-28"),
            (6, "", "complete-policy-shared-prior"),
            (6, "", "complete-policy-refinement-faces"), (6, "", "complete-policy-context-faces"),
            (6, "", "complete-policy-source-faces"), (6, "nested-room", "complete-policy-depth"),
            (6, "prism-cycle", "complete-policy-cycle"),
            (6, "coverage-opening-wrong-kind", "complete-policy-opening"),
            (6, "coverage-opening-unreferenced", "complete-policy-opening"),
            (6, "coverage-opening-missing", "complete-policy-opening"),
            (6, "coverage-half-room", "complete-policy-pairs-1"),
            (6, "coverage-half-room", "complete-policy-pairs-2"),
            (6, "wide-border", "complete-policy-context-faces"),
            (6, "coverage-parent-order", "complete-policy-parent-order"),
        ];
        using var documents = MapDocumentSource.FromDocument(new MapDocument());
        var captured = MapPreparedRoofFixture.Capture(documents);
        for (int index = 0; index < seeds + edges.Length; index++)
        {
            var (seed, geometry, fault) = index < seeds ? (index, "", "") : edges[index - seeds];
            bool complete = fault != "incomplete", whole = fault == "whole-world";
            var fixture = new MapPreparedRoofFixture(captured, seed, geometry, fault, complete, whole);
            var scene = fixture.Scene;
            var view = scene.SurfaceView;
            var scope = view.Scope;
            var witness = view.ReadWitness;
            var limits = new MapSceneLimits();
            var measured = MapMembershipPreparation.Measure(scene, out var demand, out _);
            if (fault == "duplicate-header")
            {
                Assert.Equal(MapSceneStatus.CompleteForScope, measured);
                limits = limits with { MaxPreparedBytes = demand.Bytes - 1 };
            }
            if (fault.StartsWith("header-", StringComparison.Ordinal))
            {
                Assert.Equal(MapSceneStatus.CompleteForScope, measured);
                if (geometry.Length == 0)
                {
                    var links = Assert.IsType<MapRoofLinkDoc[]>(scene.CapturedBuildingIntent.RoofLinks);
                    links[0] = links[0] with { AboveY = 1e-25f };
                }
                limits = limits with { MaxPreparedBytes = demand.Bytes + Offset(fault) };
            }
            bool compilerLimit = fault.StartsWith("compile-", StringComparison.Ordinal);
            if (compilerLimit || fault.StartsWith("faces-", StringComparison.Ordinal))
            {
                var baseline = MapRoofEvaluationBuffer.Prepare(scene);
                var counts = Assert.IsType<MapRoofPreparationCounts>(baseline.Counts);
                long faces = counts.SpanFaces + counts.ChartFaces;
                Assert.True(faces > 0);
                if (compilerLimit)
                {
                    var opening = Assert.Single(MapSpaceGeometry.Records(view).OfType<MapHorizontalOpening>());
                    faces += counts.PhysicalFaces + 4L * opening.SlotCells.Count;
                }
                limits = limits with { MaxPreparedFaces = checked((int)faces + Offset(fault)) };
            }
            bool transformLimit = fault == "transformed-bytes-below";
            if (transformLimit) limits = limits with { MaxPreparedBytes = fixture.BytesBeforeTransform() };
            if (fault == "complete-policy-validation-budget")
                limits = limits with { MaxPreparedBytes = demand.Bytes + 32768L + 256L * demand.Records - 1 };
            if (fault is "complete-policy-faces-24" or "complete-policy-shared-24")
                limits = limits with { MaxPreparedFaces = 24 };
            if (fault is "complete-policy-faces-28" or "complete-policy-shared-28")
                limits = limits with { MaxPreparedFaces = 28 };
            if (fault == "complete-policy-shared-prior")
                limits = limits with { MaxPreparedFaces = 8 };
            scenes.Add(FormattableString.Invariant($"{index}\t{seed}\t{geometry}\t{fault}\t{limits.MaxPreparedBytes}\t{limits.MaxPreparedFaces}\t{Bit(complete)}\t{Bit(whole)}\t{scope.Frame.X}\t{scope.Frame.Z}\t{Bits(scope.LocalMin.X)}\t{Bits(scope.LocalMin.Y)}\t{Bits(scope.LocalMax.X)}\t{Bits(scope.LocalMax.Y)}\t{witness.SnapshotId}\t{witness.ScopedDigest}\t{witness.QueryPolicyVersion}\t{Bit(witness.Complete)}"));
            var admission = new MapSceneAdmission(limits);
            if (fault == "complete-policy-shared-prior")
                Assert.True(admission.TryReservePreparation(0, 7));
            MapRoofEvaluationBufferResult result;
            try
            {
                result = MapRoofEvaluationBuffer.Prepare(scene, admission, fault.StartsWith("complete-policy", StringComparison.Ordinal));
            }
            catch (MapBoundContextException error)
            {
                throw new InvalidOperationException($"Roof trace {index} ({geometry}, {fault}) did not prepare its bound context.", error);
            }
            if (fault == "complete-policy") Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
            string countsRow = Counts(result, demand);
            string capacity = result.Capacity is { } limit
                ? FormattableString.Invariant($"{limit.LimitName},{limit.Requested},{limit.Allowance}") : "-";
            if (transformLimit)
            {
                Assert.Equal(MapSceneStatus.CapacityExceeded, result.Status);
                Assert.Null(result.Buffer);
                Assert.Equal("MaxPreparedBytes", result.Capacity!.LimitName);
                Assert.Equal(result.Capacity.Requested, result.Counts!.Construction.Root.RefusedBytes);
                capacity = result.Capacity.LimitName;
            }
            Add(FormattableString.Invariant($"{index}\tprepare\t{result.Status}\t{capacity}\t{countsRow}"));
            if (fault.StartsWith("complete-policy", StringComparison.Ordinal) && result.Counts is { } validation)
                Add(FormattableString.Invariant($"{index}\tvalidation\t{validation.ValidationRawPieces},{validation.ValidationVertices},{validation.PeakValidationCandidates},{validation.PeakValidationUncovered}"));
            if ((fault.StartsWith("complete-policy-faces-", StringComparison.Ordinal) && result.Capacity is not null) ||
                fault.StartsWith("complete-policy-shared-", StringComparison.Ordinal))
                Add(FormattableString.Invariant($"{index}\tadmitted-faces\t{admission.PreparedFaces}"));
            if (fault is "complete-policy-refinement-faces" or "complete-policy-context-faces" or
                "complete-policy-source-faces" or "complete-policy-depth" or "complete-policy-cycle" or "complete-policy-opening"
                or "complete-policy-pairs-1" or "complete-policy-parent-order")
            {
                Assert.Equal(MapSceneStatus.Invalid, result.Status);
                var first = MapPrismCoverage.ValidateFindings(view, scope.Limits.Refinement ?? new()).First();
                string patch = first.Patch is { } key ? FormattableString.Invariant($"{key.SurfaceId}/{key.SlotX}/{key.SlotZ}") : "-";
                Add(FormattableString.Invariant($"{index}\tfinding\t{(int)first.Reason},{first.Budget ?? "-"},{first.ActualCount},{first.Limit},{(int?)first.RefinementStatus},{first.RecordId ?? "-"},{first.SpaceId ?? "-"},{first.SurfaceId ?? "-"},{patch},{first.RelatedRecordId ?? "-"},{first.FieldPath ?? "-"},{(int?)first.PatchStatus},{first.RecordType?.Name ?? "-"},{first.ExpectedRecordType?.Name ?? "-"}"));
            }
            MapDocumentRefusal? coverageRefusal = fault switch
            {
                "complete-policy-peers" => MapDocumentRefusal.SpaceOccupiedOverlap,
                "complete-policy-outside" => MapDocumentRefusal.SpacePrismOutsideParent,
                "complete-policy-separation" => MapDocumentRefusal.SpacePrismParentSeparationInvalid,
                _ => null
            };
            if (coverageRefusal is { } expected)
            {
                Assert.Equal(MapSceneStatus.Invalid, result.Status);
                var first = MapPrismCoverage.ValidateFindings(view, scope.Limits.Refinement ?? new()).First();
                Assert.Equal(expected, first.Reason);
                Add(FormattableString.Invariant($"{index}\trefusal\t{(int)first.Reason},{first.RecordId ?? "-"},{first.SpaceId ?? "-"},{first.RelatedRecordId ?? "-"}"));
            }
            if (result.Buffer is { } buffer)
            {
                int place = 0;
                foreach (var point in fixture.Points())
                    foreach (var mode in Enum.GetValues<MapRoofMode>())
                    {
                        buffer.Evaluate(point, mode);
                        Add(Observation(index, place++, buffer.Detach()));
                    }
            }
            if (fault is "incomplete" or "whole-world" or "threshold-first")
                Add(Observation(index, 18, MapRoofPolicy.Evaluate(scene, fixture.Points().First(), MapRoofMode.Auto)));
            if (fault is "query-failure" or "whole-world")
            {
                var point = fixture.Points().First();
                Assert.Throws<ArgumentException>(() => MapRoofPolicy.Evaluate(fixture.Resources, view, fixture.Points().ElementAt(3), MapRoofMode.Auto));
                Add(Observation(index, 19, MapRoofPolicy.Evaluate(fixture.Resources, view, point, MapRoofMode.Auto)));
            }
            if (fault is "nan" or "positive-infinity" or "negative-infinity" or "cold-overflow" or "cold-reference-first")
            {
                void ObserveCold() => MapRoofPolicy.Evaluate(fixture.Resources, view, fixture.Points().First(), MapRoofMode.Auto);
                if (fault == "cold-overflow") Assert.Throws<MapExactOverflowException>(ObserveCold);
                else if (fault == "cold-reference-first") Assert.Throws<KeyNotFoundException>(ObserveCold);
                else Assert.Throws<ArgumentException>(ObserveCold);
            }

            void Add(string row)
            {
                words.Clear();
                words.Add(row);
                group.Add(words.Digest());
                if (index < 2 || index >= seeds) readable.Add(row);
                compared.Add(row);
            }
        }
        Fixture("roof-scenes.tsv", scenes);
        Fixture("roof-cases.tsv", readable);
        Fixture("roof-groups.tsv", ["group\tcount\titems\tkinds\tsha256", group.Row("roof", seeds + edges.Length)]);
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_DUMP") is { } dump)
            File.WriteAllLines(Path.Combine(dump, "roof.managed.tsv"), compared);
    }

    static string Counts(MapRoofEvaluationBufferResult result, MapMembershipPreparation demand)
    {
        if (result.Counts is not { } c) return "-";
        long[] header = [c.HeaderBytes, demand.Faces, demand.Cells, demand.Records, demand.Footprints, demand.Prisms, demand.Parts];
        long[] planned = [.. header, c.UniqueTargetSlots, c.FootprintTargetSlots, c.IndoorTargetSlots, c.PortalTargetSlots,
            c.FaceFreeTargetSlots, c.PhysicalFaces, c.SpanFaces, c.ChartFaces, c.BoundAssociations];
        return Join([.. planned, c.FailedBoundAssociations, c.UniqueCellProducts, c.UniqueFootprintPolygons, c.Polygons,
            c.PolygonCorners, c.Triangles, c.SpanTriangles, c.LegacyTriangles, c.OpeningFaces, c.OpeningTriangles,
            c.PortalTriangles, c.FaceKeyRows]);
    }

    static string Observation(int index, int place, MapRoofIntentResult answer)
    {
        var witness = answer.Witness;
        var rows = string.Join(',', answer.Roofs.Select(row =>
            FormattableString.Invariant($"{row.RoofPlacementId}:{Bit(row.ColourVisible)}{Bit(row.CastShadows)}{Bit(row.CameraBoomBlocks)}{Bit(row.SkyPickingBlocks)}")));
        if (rows.Length == 0) rows = "-";
        return FormattableString.Invariant($"{index}\t{place}\t{(int)answer.Status}\t{answer.SpaceId ?? "-"}\t{witness.SnapshotId},{witness.ScopedDigest},{witness.Frame.X},{witness.Frame.Z},{witness.QueryPolicyVersion},{Bit(witness.Complete)}\t{rows}");
    }

    static int Offset(string fault) => fault.EndsWith("below", StringComparison.Ordinal) ? -1 :
        fault.EndsWith("above", StringComparison.Ordinal) ? 1 : 0;

    static string Join(params long[] fields) => string.Join(',', fields.Select(value => value.ToString(CultureInfo.InvariantCulture)));
    static int Bit(bool value) => value ? 1 : 0;
    static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    static void Fixture(string name, List<string> rows)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
