using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSpaceObservationTraceTests
{
    [Fact]
    public void PreparedObserverBatchMatchesManagedScratch()
    {
        const int seeds = 64;
        string? dump = Environment.GetEnvironmentVariable("KE_MAP_SPACES_DUMP");
        var scopeRows = new List<string> { "scenario\tframe-x\tframe-z\tx0\tz0\tx1\tz1\tsnapshot\tdigest\tpolicy\tcomplete" };
        var readable = new List<string> { "scenario\tplace\tstatus\tspace\texact\twitness" };
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        var compared = new List<string>();
        var group = new MapGroundGroup();
        var words = new MapGroundWords();
        for (int index = 0; index < seeds + 21; index++)
        {
            int seed = index < seeds ? index : index switch { 64 => 2, 65 => 6, 66 => 1, 67 => 1, 68 => 1, 69 => 6, 70 => 6, 71 => 2, _ => 1 };
            string fault = index switch {
                64 => "alias-chain", 65 => "equal-floor", 66 or 67 => "floor-hole", 71 => "competing", 72 => "short-band",
                >= 73 and < 78 => "ceiling-named-opening", _ => ""
            };
            MapQueryLimits? limits = index switch {
                67 => new(MaxCandidatePatches: 0), 68 => new(MaxInspectedFaces: 0),
                69 => new(MaxRecordReads: 0), 70 => new(MaxInspectedFaces: 3),
                >= 73 and < 78 => new(MaxInspectedFaces: 4 + 2 * (index - 73)), _ => null,
            };
            if (index >= seeds + 14)
                (seed, fault) = new[] { (2, "wide-border"), (6, "twin-rooms"), (6, "alias-twins"), (6, "prism-cycle"), (6, "concave-room"), (6, "nested-room"), (6, "deep-rooms") }[index - seeds - 14];
            if (fault == "deep-rooms") limits = new(MaxRecordDepth: 0);
            var made = MapPreparedSpaceFixture.Make(seed, fault, limits, overRoomLimit: index == 69);
            var view = made.View;
            var witness = view.ReadWitness;
            var scope = view.Scope;
            scopeRows.Add(FormattableString.Invariant($"{index}\t{scope.Frame.X}\t{scope.Frame.Z}\t{Bits(scope.LocalMin.X)}\t{Bits(scope.LocalMin.Y)}\t{Bits(scope.LocalMax.X)}\t{Bits(scope.LocalMax.Y)}\t{witness.SnapshotId}\t{witness.ScopedDigest}\t{witness.QueryPolicyVersion}\t{Bit(witness.Complete)}"));
            var records = MapSpaceGeometry.Records(view).ToArray();
            int footprints = records.Count(r => r is MapSpaceFootprint), prisms = records.Count(r => r is MapPrismDomain);
            var scratch = new MapSpaceMembershipScratch(view, new(0, 0, 1, records.Length, footprints, prisms, Math.Max(1, footprints * (prisms + 1))));
            var points = Points(made);
            int place = 0;
            foreach (var point in points)
            {
                var observed = scratch.Query(view, point);
                string row = FormattableString.Invariant($"{index}\t{place++}\t{(int)observed.Status}\t{observed.SpaceId ?? "-"}\t{Format(observed.ExactPoint.X)},{Format(observed.ExactPoint.Y)},{Format(observed.ExactPoint.Z)}\t{observed.Witness.SnapshotId},{observed.Witness.ScopedDigest},{observed.Witness.Frame.X},{observed.Witness.Frame.Z},{observed.Witness.QueryPolicyVersion},{Bit(observed.Witness.Complete)}");
                if (index < 2 || index >= seeds) readable.Add(row);
                if (dump is not null) compared.Add(row);
                words.Clear();
                words.Add(row);
                group.Add(words.Digest());
                group.Tally((int)observed.Status);
            }
        }
        groups.Add(group.Row("observer", seeds + 21));
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "observation.managed.tsv"), compared);
        Fixture("space-observation-scopes.tsv", scopeRows);
        Fixture("space-observation-cases.tsv", readable);
        Fixture("space-observation-groups.tsv", groups);
    }

    private static IEnumerable<MapFramePoint> Points(MapPreparedSpaceFixture fixture)
    {
        var from = fixture.PortalPoints[0];
        var to = fixture.PortalPoints[2];
        var floor = fixture.View.Surfaces.Single(s => s.Id == "floor").Frame;
        var row = floor.CellUnitMetres.Exact().Divide(new(2, 1));
        if (floor.RowDirection == MapRowDirection.NegativeZ) row = row.Negate();
        var halfX = to.X.Subtract(from.X).Divide(new(2, 1));
        var firstCentre = new MapExactXz(from.X.Add(halfX), from.Z.Add(row));
        var nextCentre = firstCentre with { X = firstCentre.X.Add(halfX).Add(halfX) };
        var points = fixture.PortalPoints.Concat([firstCentre, nextCentre]);
        foreach (var point in points)
        {
            float x = point.X.ToSingle(), z = point.Z.ToSingle();
            var frame = WorldFrame.Nearest(x, z);
            float localX = x - frame.X * WorldFrame.Grid, localZ = z - frame.Z * WorldFrame.Grid;
            foreach (float y in new[] { -1, 0, .25f, .5f, 1, MathF.BitDecrement(2), 2, 2.125f, 2.25f, 3.25f, 5 })
                yield return new(frame, new(localX, y, localZ));
            yield return new(frame, new(localX, .5f, MathF.BitIncrement(localZ)));
            yield return new(frame, new(MathF.BitDecrement(localX), .5f, localZ));
        }

        var scope = fixture.View.Scope;
        yield return new(scope.Frame, new(scope.LocalMin.X - 2, 0, scope.LocalMin.Y));
        yield return new(WorldFrame.Origin, new(MathF.ScaleB(1, -63), 0, 0));
    }

    private static int Bit(bool value) => value ? 1 : 0;
    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
    private static string Format(MapExactValue value) => FormattableString.Invariant($"{value.Numerator}/{value.Denominator}");

    private static void Fixture(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE");
        if (update is not null)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
