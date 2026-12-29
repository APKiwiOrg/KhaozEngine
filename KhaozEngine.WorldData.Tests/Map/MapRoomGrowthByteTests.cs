using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapRoomGrowthByteTests
{
    [Theory]
    [InlineData(1536, true)]
    [InlineData(1537, false)]
    [Trait("Issue", "2436")]
    public void EffectiveDoorWindowAdmitsItsLastRecordWithTheDefaultAllowance(int records, bool admitted)
    {
        using var documents = MapDocumentSource.FromDocument(new MapDocument());
        var captured = MapPreparedRoofFixture.Capture(documents);
        var scene = new MapRoomGrowthScene(captured, "room-window", records).Scene;
        var view = scene.SurfaceView;
        if (!admitted)
        {
            Assert.Equal(MapAcquireStatus.CapacityExceeded, view.Status);
            Assert.Equal(new MapSceneCapacity("MaxWindowRecords", records, 1536), view.Capacity);
            Assert.Empty(view.Witness.Records);
            return;
        }
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.Equal(records, view.Witness.Records.Count);
        var admission = new MapSceneAdmission(new());
        var prepared = MapRoofEvaluationBuffer.Prepare(scene, admission);
        Assert.Equal(MapSceneStatus.CompleteForScope, prepared.Status);
        var buffer = Assert.IsType<MapRoofEvaluationBuffer>(prepared.Buffer);
        using var owned = buffer.PreparationOwnership;
        Assert.Equal(256, view.Witness.Records.Count(r =>
            view.TryRecord(r, out var row, out _, borrow: true) && row is MapPrismDomain));
        buffer.Evaluate(new(view.Scope.Frame, new(.5f, 1.5f, -.5f)), MapRoofMode.Auto);
        Assert.Equal(MapMembershipStatus.Resolved, buffer.Status);
    }

    /// <summary>The smallest allowance of each growing scene, beside the native one that may never be larger.</summary>
    [Fact]
    public void EachGrowingSceneNeedsAtLeastTheNativeBytes()
    {
        const string file = "room-byte-growth.tsv";
        string[] rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file));
        Assert.True(rows.Length > 1);
        var recorded = new List<string> { rows[0] };
        using var documents = MapDocumentSource.FromDocument(new MapDocument());
        var captured = MapPreparedRoofFixture.Capture(documents);
        foreach (string row in rows.Skip(1))
        {
            string[] fields = row.Split('\t');
            var scene = new MapRoomGrowthScene(captured, fields[0], int.Parse(fields[1], CultureInfo.InvariantCulture)).Scene;
            Assert.Equal(MapSceneStatus.CompleteForScope, MapMembershipPreparation.Measure(scene, out var demand, out _));
            var admission = new MapSceneAdmission(new MapSceneLimits());
            var baseline = MapRoofEvaluationBuffer.Prepare(scene, admission);
            Assert.True(baseline.Buffer is not null, $"{row}: {baseline.Status} {baseline.Detail}");
            baseline.Buffer!.PreparationOwnership?.Dispose();
            long minimum = admission.PeakBytes;
            MapRoofEvaluationBufferResult Prepare(long allowance) => MapRoofEvaluationBuffer.Prepare(
                scene, new MapSceneAdmission(new MapSceneLimits(MaxPreparedBytes: allowance)));
            var accepted = Prepare(minimum);
            Assert.Equal(MapSceneStatus.CompleteForScope, accepted.Status);
            accepted.Buffer!.PreparationOwnership?.Dispose();
            Assert.Equal(MapSceneStatus.CapacityExceeded, Prepare(minimum - 1).Status);
            recorded.Add(FormattableString.Invariant($"{fields[0]}\t{fields[1]}\t{demand.Bytes}\t{fields[3]}\t{minimum}"));
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, file), string.Join('\n', recorded) + "\n");
        else
            Assert.Equal(rows, recorded);
        Assert.All(recorded.Skip(1).Select(row => row.Split('\t')), fields =>
            Assert.True(long.Parse(fields[3], CultureInfo.InvariantCulture) <= long.Parse(fields[4], CultureInfo.InvariantCulture)));
    }
}
