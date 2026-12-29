using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

/// <summary>Compares the plant answer of every boundary case with its line in Fixtures/plants-reference.txt.</summary>
public sealed class MapFoliageReferenceTests
{
    static readonly ReferenceFile Reference = new("plants-reference.txt");

    public static TheoryData<string> Cases => new(MapFoliageReferenceCases.All.Keys);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Answer_EqualsTheLineOnFile(string name)
    {
        PlantCase plants = MapFoliageReferenceCases.All[name]();
        using var observation = new MapFoliageEvaluationWork
        { EveryNeighbourForTests = Environment.GetEnvironmentVariable("KE_MAP_PLANTS_EXACT_CLEARANCE") == "1" }.ObserveForTests();
        var rows = new List<MapFoliageDecision>();
        MapFoliageQueryResult result = MapFoliageDistribution.Query(plants.Capture(), plants.Layer, plants.Area, observe: rows.Add);

        MapFoliageSample[] samples = result.Batches.SelectMany(b => b.Samples).ToArray();
        MapFoliageDecision[] inside = rows.Where(r => r.Distribution.Kind != GroundCoverDecisionKind.OutsideArea).ToArray();
        Reference.Check((name, [
            ("status", result.Status.ToString()),
            ("reasons", Counts(inside.Select(r => r.Reason.ToString()))),
            ("spaces", Counts(inside.Select(r => r.OccupiedSpaceId ?? "-"))),
            ("floors", Counts(inside.Select(r => r.Surface?.Face?.OwnerId ?? "-"))),
            ("batches", string.Join(' ', result.Batches.Select(b => Invariant($"{b.Chunk.X},{b.Chunk.Z}:{b.DependencyDigest[..16]}")))),
            ("decisions", rows.Count + ":" + ReferenceFile.Digest(rows.Select(r => Decision(r, plants.Turned)))),
            ("samples", samples.Length + ":" + ReferenceFile.Digest(samples.Select(Sample))),
        ]));
    }

    [Fact]
    public void File_HoldsEveryCaseOnce() => Assert.Equal(MapFoliageReferenceCases.All.Keys, Reference.Cases);

    // Normals, positions and orientations go through vector normalisation or a sine, so they stay out. A turned support
    // also puts its height and edge distance through a sine.
    static string Decision(MapFoliageDecision row, bool turned)
    {
        MapFoliageSurfacePoint? point = row.Surface;
        return string.Join('|', row.Address.LayerId, row.Address.SupportOwnerId, Invariant($"{row.Address.X}|{row.Address.Z}"),
            row.OccupiedSpaceId, row.Reason, row.Distribution.Kind, Bits(row.Distribution.Candidate.WorldX), Bits(row.Distribution.Candidate.WorldZ),
            Bits(row.Distribution.Scale), Bits(row.Distribution.YawRadians), Face(point?.Face), point?.VisibleMaterial,
            turned || point is null ? "" : Bits(point.Height) + "|" + Bits(point.Density));
    }

    static string Sample(MapFoliageSample sample) => string.Join('|', sample.Key.Address.LayerId, sample.Key.Address.SupportOwnerId,
        Invariant($"{sample.Key.Address.X}|{sample.Key.Address.Z}|{sample.Key.DistributionVersion}|{sample.Key.Policy.Id}|{sample.Key.Policy.Version}"),
        sample.OccupiedSpaceId, Face(sample.Face), sample.AssetId, string.Join(',', sample.MaterialResourceIds), sample.VisibleMaterial,
        Bits(sample.Scale), Bits(sample.ThinningRank));

    static string Face(MapFaceKey? face) => face is not { } f ? "" : Invariant(
        $"{f.OwnerId}:{f.Patch?.SurfaceId}:{f.Patch?.SlotX}:{f.Patch?.SlotZ}:{f.Primitive}:{f.ParentTriangle}:{f.Child}:{f.Side}");

    static string Counts(IEnumerable<string> values) => string.Join(' ', values.GroupBy(v => v, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => Invariant($"{g.Key}:{g.Count()}")));

    static string Bits(float value) => BitConverter.SingleToInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);

    static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
