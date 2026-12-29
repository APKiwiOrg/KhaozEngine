using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterBoundSourceTraceTests
{
    const string FileName = "water-bound-source.tsv";

    [Fact]
    public void Bound_plans_preserve_physical_and_opening_faces_and_source_limits()
    {
        var text = new StringBuilder();
        Add("floor-faces", false, false, new());
        Add("floor-context-patches", false, false, new(MaxContextPatches: 0));
        Add("floor-context-faces", false, false, new(MaxContextFaces: 3));
        Add("floor-cell-inventory", false, false, new(MaxSourceFacesPerBound: 3));
        Add("floor-source-faces", false, false, new(MaxSourceFacesPerBound: 5));
        Add("opening-plane", true, false, new());
        Add("opening-context-faces", true, false, new(MaxContextFaces: 1));
        Add("opening-turned", true, true, new());
        Add("floor-turned", false, true, new());

        AddRead("bound-chunked", false, 2);
        AddRead("bound-single-cell-refusal", false, 1);
        AddRead("opening-bound-chunks", true, 2);
        AddRead("bound-cell-preflight", false, 2, cells: 4);
        AddRead("bound-face-preflight", false, 2, faces: 3);

        string actual = text.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_BOUND_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void AddRead(string name, bool opening, int perRead, int cells = 4_194_304, int faces = 1_048_576)
        {
            var fixture = Make(opening, false);
            var reads = new MapRefinementLimits(MaxSourceFacesPerBound: perRead);
            var meter = new MapWaterWorkMeter(new(MaxBoundFaces: faces, MaxBoundCells: cells, Reads: reads));
            var min = new MapExactXz(default, default);
            var max = new MapExactXz(new(2, 1), new(2, 1));
            text.Append(name).Append('\t');
            try
            {
                var result = MapWaterBoundReads.Read(fixture.View, fixture.Footprint, fixture.Footprint.Lower, min, max,
                    reads, meter, upper: false);
                text.Append(result.Status).Append(',').Append(result.Faces.Count).Append(',').Append(result.PatchesRead.Count)
                    .Append(',').Append(result.Finding?.Budget ?? "-").Append(',').Append(result.Finding?.ActualCount?.ToString() ?? "-");
            }
            catch (MapWaterCapacityException error)
            {
                text.Append("CapacityExceeded,0,0,").Append(error.Finding.Budget).Append(',').Append(error.Finding.ActualCount);
            }
            var work = meter.Work;
            text.Append('\t').Append(work.BoundSlots).Append(',').Append(work.BoundCells).Append(',').Append(work.BoundReads)
                .Append(',').Append(work.LowerFaces).Append('\n');
        }

        void Add(string name, bool opening, bool turned, MapRefinementLimits limits)
        {
            var fixture = Make(opening, turned);
            var max = turned ? new MapExactXz(new(4, 1), new(4, 1)) : new(new(2, 1), new(2, 1));
            var result = MapCommonRefinement.BoundFaces(fixture.View, fixture.Footprint, fixture.Footprint.Lower,
                new(default, default), max, limits);
            text.Append(name).Append('\t').Append(result.Status).Append('\t');
            if (result.Finding is { } finding)
                text.Append((int)finding.Reason).Append(',').Append(finding.Budget ?? "-").Append(',')
                    .Append(finding.ActualCount?.ToString() ?? "-").Append(',').Append(finding.Limit?.ToString() ?? "-");
            else
                text.Append(result.Faces.Count).Append(',').Append(result.Compatibility.Count);
            foreach (var face in result.Faces)
                text.Append('|').Append(face.Key.OwnerId).Append(',').Append(face.Key.Primitive).Append(',')
                    .Append(face.Key.ParentTriangle).Append(',').Append(face.Key.Child).Append(':')
                    .Append(Point(face.Triangle.A)).Append(';').Append(Point(face.Triangle.B)).Append(';').Append(Point(face.Triangle.C));
            text.Append('\n');
        }
    }

    static (MapScopedSurfaces View, MapSpaceFootprint Footprint) Make(bool opening, bool turned)
    {
        var key = new MapPatchKey("floor", 0, 0);
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('c', 64)));
        var patch = new MapSurfacePatch
        {
            Key = key, Width = 2, Depth = 2, Heights = Enumerable.Range(0, 9).Select(i => i * 7 - 100).ToArray(),
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), 4).ToArray(), Presence = [13],
        };
        var bound = opening ? new MapBoundRef(MapBoundKind.HorizontalOpening, null, new("opening", key))
            : new(MapBoundKind.SupportFloor, "floor", null);
        var footprint = new MapSpaceFootprint("footprint", new("space", key), key, [0, 1, 64, 65],
            bound, new(MapBoundKind.OpenTop, null, null));
        patch.Records.Add(footprint);
        patch.Records.Add(new MapSpaceDoc("space", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapHorizontalOpening("opening", key, [1]));
        set.Patches.Add(key, patch);
        if (!turned)
            return (MapScopedSurfaces.CompleteView(set), footprint);
        var poses = new System.Collections.Generic.Dictionary<string, KhaozEngine.MapDoc.Prefabs.MapEffectiveTransform>
        { ["Surface:floor"] = new(1, 2, 1, 0.25, 1.5) };
        var context = new KhaozEngine.MapDoc.Prefabs.MapEffectiveContext(set, poses, new string('d', 64));
        return (MapScopedSurfaces.CompleteEffective(context), footprint);
    }

    static string Point(MapExactPoint p) => $"{p.X},{p.Y},{p.Z}";
}
