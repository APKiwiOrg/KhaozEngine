using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterRefinementTraceTests
{
    const string FileName = "water-refinement.tsv";

    [Fact]
    public void Occupied_cell_refinement_preserves_face_order_coverage_and_first_limit()
    {
        var trace = new StringBuilder();
        var a = Point(0, -2, 0); var b = Point(2, -2, 0); var c = Point(2, -2, 2); var d = Point(0, -2, 2);
        var p = Point(0, -1, 0); var q = Point(2, 1, 0); var r = Point(2, 0, 2); var s = Point(0, 2, 2);
        var bottom = new[] { Face("floor", 1, a, c, d), Face("floor", 0, a, b, c) };
        var top = new[] { Face("roof", 1, q, r, s), Face("roof", 0, p, q, s) };
        var boundary = new[] { Xz(a), Xz(d), Xz(c), Xz(b) };
        Add("diagonal-cross", bottom, top, new());
        Add("open-top", bottom, null, new());
        Add("partial-top", bottom, new[] { top[1] }, new());
        Add("source-faces", bottom, top, new(MaxSourceFacesPerBound: 1));
        Add("pair-preflight", bottom, top, new(MaxPairChecks: 3));
        Add("faces", bottom, top, new(MaxRefinementFaces: 2));
        Add("vertices", bottom, top, new(MaxRefinementVertices: 3));
        Add("validation-pairs", bottom, top, new(), 3);
        Add("degenerate", new[] { Face("floor", 0, a, b, a) }, top, new());

        string actual = trace.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_REFINEMENT_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void Add(string name, MapBoundFace[] lower, MapBoundFace[]? upper, MapRefinementLimits limits, long pairs = 65_536)
        {
            var work = new MapWaterWorkBudget(pairs);
            var answer = MapEffectiveGeometry.RefinePolygonWide(lower, upper, boundary, limits, budget: work);
            trace.Append(name).Append('\t').Append(answer.Status).Append('\t').Append(work.Charged).Append('\t');
            if (answer.Finding is { } error)
            {
                trace.Append((int)error.Reason).Append(',').Append(error.Budget ?? "-").Append(',')
                    .Append(error.ActualCount?.ToString() ?? "-").Append(',').Append(error.Limit?.ToString() ?? "-")
                    .Append(',').Append(error.FieldPath ?? "-");
            }
            else
            {
                trace.Append(answer.CellArea).Append(',').Append(answer.LowerArea).Append(',')
                    .Append(answer.UpperArea?.ToString() ?? "-").Append(',').Append(answer.MinSeparation?.ToString() ?? "-");
                foreach (var face in answer.Faces)
                    trace.Append('|').Append(face.Lower.Primitive).Append(',').Append(face.Upper?.Primitive.ToString() ?? "-")
                        .Append(':').Append(string.Join(";", face.Polygon.Select(v => $"{v.X},{v.Z}")));
            }
            trace.Append('\n');
        }
    }

    static MapExactPoint Point(long x, long y, long z) => new(new(x, 1), new(y, 1), new(z, 1));
    static MapBoundFace Face(string id, int cell, MapExactPoint a, MapExactPoint b, MapExactPoint c) =>
        new(new(id, new(id, 0, 0), cell, 0, 0, MapSide.Front), new(a, b, c));
    static MapWideXz Xz(MapExactPoint point) => MapWideXz.From(new(point.X, point.Z));
}
