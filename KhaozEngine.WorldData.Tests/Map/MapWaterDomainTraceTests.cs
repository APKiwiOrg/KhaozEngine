using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterDomainTraceTests
{
    const string FileName = "water-domains.tsv";
    static readonly MapLatticeFrame Frame = new(new(1, 1), new(1, 1), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
    static readonly MapWaterRect Square = new(0, 0, 4, 4);
    static readonly MapWaterRing Elbow = Ring((0, 4), (2, 4), (2, 2), (4, 2), (4, 0), (0, 0));
    static readonly MapWaterRing BowTie = Ring((0, 0), (4, 4), (4, 0), (0, 4));
    static readonly MapWaterRing Short = Ring((1, 2), (3, 4));
    static readonly MapWaterRing Flat = Ring((0, 0), (2, 3), (4, 6));
    static readonly MapWaterRing Fold = Ring((0, 0), (2, 0), (1, 0), (2, 2), (0, 2));

    [Fact]
    public void Ordered_water_domains_and_pair_charges_match_the_reference()
    {
        var rows = new StringBuilder();
        Add("rect-negative-z", new(Frame with { RowDirection = MapRowDirection.NegativeZ }, new[] { Square }, []));
        Add("domain-empty", Domain([], []));
        Add("ordered-findings", Domain(new[] { new MapWaterRect(2, 0, 2, 1), Square }, new[] { Short, Flat, Fold }));
        Add("bow-tie", Domain([], new[] { BowTie }));
        Add("bow-tie-first-charge", Domain([], new[] { BowTie }), limit: 0);
        Add("clockwise-elbow", Domain([], new[] { Elbow }));
        Add("elbow-ear-allowance", Domain([], new[] { Elbow }), limit: 20);
        Add("placed-domain", Domain(new[] { Square }, new[] { Elbow }),
            new MapResourceTransform(new(5.25, 1.5, -6, 0.75, 1.25)));
        Add("placed-collapse", Domain(new[] { Square }, []), new MapResourceTransform(new(5, 0, 5, 0, Math.ScaleB(1, -30))));
        Add("placed-overflow", Domain(new[] { Square }, []), new MapResourceTransform(new(2_000_000, 0, 0, 0, 1)));
        Add("invalid-placement", Domain(new[] { Square }, []), new MapResourceTransform(new(0, 0, 0, 0, 0)));

        AddOverlap("extents-touch", Domain(new[] { Square }, []),
            Domain(new[] { new MapWaterRect(4, 1, 6, 2) }, []), 0);
        AddOverlap("partly-overlapping", Domain(new[] { Square }, []),
            Domain(new[] { new MapWaterRect(2, 1, 6, 2) }, []), 100);
        AddOverlap("pair-refusal", Domain(new[] { Square }, []),
            Domain(new[] { new MapWaterRect(2, 1, 6, 2) }, []), 3);
        AddOverlap("inside-notch", Domain([], new[] { Elbow }),
            Domain(new[] { new MapWaterRect(2, 2, 3, 3) }, []), 1000);
        AddOverlap("same-side-before-cross", Domain(new[] { Square, Square, Square }, []),
            Domain(new[] { new MapWaterRect(2, 1, 6, 2) }, []), 4);

        uint seed = 0x6d617077;
        for (int i = 0; i < 32; i++)
        {
            int x = Next(9) - 4, z = Next(11) - 5, width = Next(5) + 2, height = Next(7) + 2;
            var rectangle = new MapWaterRect(x, z, x + width, z + height);
            var ring = Ring((x, z), (x + width + 1, z), (x + width, z + 1), (x + 1, z + height), (x, z + height));
            if (Next(2) == 0)
                ring = ring with { Vertices = ring.Vertices.Reverse().ToArray() };
            Add("seed-domain-" + i, Domain(i % 3 == 0 ? [] : new[] { rectangle }, i % 5 == 0 && i % 3 != 0 ? [] : new[] { ring }));
        }

        string actual = rows.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_DOMAIN_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        int Next(int maximum)
        {
            seed = unchecked(seed * 1664525u + 1013904223u);
            return (int)((seed >> 16) % (uint)maximum);
        }

        void Add(string name, MapWaterDomainDoc doc, MapResourceTransform? pose = null, long limit = 16_777_216)
        {
            var budget = new MapWaterWorkBudget(limit);
            var findings = new List<MapDocumentFinding>();
            rows.Append(name).Append('\t');
            var shape = MapWaterDomain.TryCompileEffective(doc, pose, [], budget, out _, findings: findings);
            if (shape is not null)
            {
                rows.Append(Geometry(shape.Pieces.Select(piece => piece.Ring))).Append('\t');
                var probes = new[] { P(0, 0), P(2, 2), P(3, 3), P(1, -1), P(5, -6) };
                rows.Append(string.Concat(probes.Select(p => shape.Contains(p) ? "1" : "0"))).Append('\t');
                try
                {
                    string parts = string.Join("!", Enumerable.Range(0, shape.Pieces.Count).Select(i =>
                        string.Join(":", shape.ConvexParts(i, budget).Select(part => string.Join("|", part.Select(Exact))))));
                    rows.Append(parts);
                }
                catch (MapDocumentException error) { rows.Append(Finding(MapDocumentFinding.FromException(error)!)); }
            }
            else rows.Append(string.Join("|", findings.Select(Finding)));
            rows.Append('\t').Append(budget.Charged).Append('\n');
        }

        void AddOverlap(string name, MapWaterDomainDoc a, MapWaterDomainDoc b, long limit)
        {
            var budget = new MapWaterWorkBudget(limit);
            rows.Append(name).Append('\t');
            try { rows.Append(MapWaterDomain.OverlapsPositively(MapWaterDomain.Compile(a), MapWaterDomain.Compile(b), budget) ? "1" : "0"); }
            catch (MapDocumentException error) { rows.Append(Finding(MapDocumentFinding.FromException(error)!)); }
            rows.Append('\t').Append(budget.Charged).Append('\n');
        }
    }

    static MapWaterDomainDoc Domain(MapWaterRect[] rects, MapWaterRing[] rings) => new(Frame, rects, rings);
    static MapWaterRing Ring(params (long X, long Z)[] points) =>
        new(points.Select(p => MapLatticeAddress.Corner(p.X, p.Z)).ToArray());
    static MapExactXz P(long x, long z) => Frame.WorldXz(MapLatticeAddress.Corner(x, z));
    static string Geometry(IEnumerable<IReadOnlyList<MapExactXz>> rings) =>
        string.Join(":", rings.Select(ring => string.Join("|", ring.Select(p => $"{p.X},{p.Z}"))));

    static string Exact(MapWideXz point)
    {
        Assert.True(point.TryNarrow(out var bounded));
        return $"{bounded.X},{bounded.Z}";
    }

    static string Finding(MapDocumentFinding row) => string.Join(",", new object?[]
    {
        (int)row.Reason, row.FieldPath, row.Budget, row.Index, row.SubjectKind, row.ActualCount, row.Limit, row.Operation
    }.Select(value => value is null ? "-" : Convert.ToString(value, CultureInfo.InvariantCulture)));
}
