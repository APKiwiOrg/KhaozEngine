using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public sealed class MapWaterGeneratedQueryTraceTests
{
    [Fact]
    public void Shaped_water_queries_keep_the_effective_level_and_fragment()
    {
        var rows = new StringBuilder();
        var receipts = new StringBuilder();
        int fragments = 0, wet = 0;
        foreach (var entry in new[]
                 {
                     ("turned-cave", new[] { (11, -39, -6), (12, -39, -6), (12, -35, -6), (12, -31, -6), (12, -30, -6), (13, -35, -6) }),
                     ("horizontal-opening", new[] { (3, -6, -2), (4, -6, -2), (4, -5, -2), (4, -4, -2), (5, -6, -2) }),
                     ("bodies-over-each-other", new[] { (5, -6, -2), (6, -5, -2), (6, -3, -2), (6, 0, -2), (7, -3, -2) }),
                     ("equal-floor-openings", new[] { (8, -6, -2), (8, -4, -2) })
                 })
        {
            using var scenario = entry.Item1 == "equal-floor-openings" ? MapWaterReferenceCases.EqualFloorOpenings()
                                                                         : MapWaterReferenceCases.All[entry.Item1]();
            using var map = MapDocumentSource.FromDocument(scenario.World.Document);
            var source = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(map, scenario.World.Assets).Source);
            bool turned = entry.Item1 == "turned-cave";
            float minX = turned ? -2 : scenario.MinX, minZ = turned ? -18 : scenario.MinZ;
            float maxX = turned ? 18 : scenario.MaxX, maxZ = turned ? 2 : scenario.MaxZ;
            var scope = new MapSceneScope(new(WorldFrame.Origin, new(minX, minZ),
                new(maxX, maxZ), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
                new(minX, -100, minZ, maxX, 100, maxZ), MapSceneChannels.Water);
            var scene = Assert.IsType<MapScopedScene>(source.Acquire(scope).Scene);
            try
            {
                var water = Assert.IsType<MapWaterSet>(scene.Water);
                var admission = Assert.IsType<MapSceneAdmission>(scene.SurfaceView.Scope.SceneAdmission);
                long acquiredBytes = admission.RetainedBytes;
                MapWaterQuery read;
                using (admission.Enter())
                {
                    using var peak = admission.ObservePeak();
                    read = new MapWaterQuery(scene.SurfaceView, water);
                    Append(receipts, "packed-" + entry.Item1, "whole", "original", admission.RetainedBytes,
                        peak.WorkspaceBytes, peak.Bytes);
                }
                Row("query", "packed-" + entry.Item1, "whole", "original", read.WaterDigest, minX, minZ, maxX, maxZ);
                foreach (var (x, y, z) in entry.Item2)
                {
                    var point = new MapFramePoint(WorldFrame.Origin, new(x, y, z));
                    Sample("point", x, y, z, read.Sample(point));
                    Sample("exact", x, y, z, read.SampleExact(new(new(x, 1), new(y, 1), new(z, 1))));
                    var column = read.Column(point);
                    if (entry.Item1 == "equal-floor-openings")
                    {
                        Assert.Collection(column,
                            member => Assert.Equal(("grotto", "grotto-floor", "mouth-a-lower"),
                                (member.SpaceId, member.LowerBoundaryId, member.UpperBoundaryId)),
                            member => Assert.Equal(("sea", "mouth-a-lower", "water:ocean"),
                                (member.SpaceId, member.LowerBoundaryId, member.UpperBoundaryId)));
                    }
                    Row("column", x, y, z, column.Count);
                    foreach (var member in column) Sample("interval", x, y, z, member);
                }
                if (turned)
                {
                    var transform = Assert.IsType<MapResourceTransform>(scene.SurfaceView.EffectiveContext
                        ?.Transform(MapPrefabChildKind.WaterBody, "a/lake"));
                    var a = transform.Point(new(new(2, 1), new(-37, 1), new(-1, 1)));
                    var b = transform.Point(new(new(2, 1), new(-37, 1), new(-2, 1)));
                    var half = new MapExactValue(1, 2);
                    var point = new MapExactPoint(a.X.Add(b.X.Subtract(a.X).Multiply(half)), a.Y,
                        a.Z.Add(b.Z.Subtract(a.Z).Multiply(half)));
                    var tangent = read.SampleExact(point);
                    Assert.Equal(MapWaterStatus.Wet, tangent.Status);
                    Assert.False(tangent.UpperIsFreeSurface);
                    Assert.NotNull(tangent.Fragment);
                    Sample("exact", point.X, point.Y, point.Z, tangent);
                }
            }
            finally { scene.PreparationOwnership?.Dispose(); }
        }

        Assert.True(wet > 0);
        Assert.True(fragments > 0);
        Check("water-query-shaped.tsv", rows.ToString());
        Check("water-query-shaped-receipts.tsv", receipts.ToString());

        void Row(params object[] values) => Append(rows, values);

        void Sample(string kind, object x, object y, object z, MapWaterSample sample)
        {
            if (sample.Status == MapWaterStatus.Wet) ++wet;
            if (sample.Fragment is not null) ++fragments;
            Row(kind, x, y, z, sample.Status, sample.BodyId ?? "-", sample.SpaceId ?? "-", sample.Medium ?? "-",
                Bits(sample.LowerY), Bits(sample.UpperY), Bits(sample.NominalSurfaceY), sample.UpperIsFreeSurface ? 1 : 0,
                sample.LowerBoundaryId ?? "-", sample.UpperBoundaryId ?? "-", sample.Fragment?.Id ?? "-",
                sample.Witness.ScopedDigest, sample.WaterDigest, sample.ExactPoint.HasValue ? 1 : 0, sample.Detail ?? "-");
        }

        static string Bits(float value) => BitConverter.SingleToInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
    }

    static void Append(StringBuilder rows, params object[] values) => rows.AppendJoin('\t',
        values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))).Append('\n');

    static void Check(string name, string text)
    {
        if (Environment.GetEnvironmentVariable("KE_WATER_QUERY_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, name), text);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)).ReplaceLineEndings("\n"), text);
    }
}
