using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterWorkTraceTests
{
    const string Trace = "water-work.tsv";
    static readonly MapWaterDomainDoc Domain = new(new(new(1, 1), new(1, 1), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0),
        new[] { new MapWaterRect(0, 0, 2, 3) }, new[] { new MapWaterRing(new[]
        {
            MapLatticeAddress.Corner(2, 0), MapLatticeAddress.Corner(3, 0), MapLatticeAddress.Corner(2, 1)
        }) });

    [Fact]
    public void Water_work_trace_records_the_first_refusal_and_retained_counts()
    {
        var rows = new StringBuilder();
        Add(rows, "complete", new(), work =>
        {
            work.ChargeDomain(Domain);
            work.ChargeFootprintCells(18);
            work.CountFootprintRects(2);
            work.ChargeBoundTraversal(2, 18);
            work.ChargeRead(9);
            work.CountFaces(true, 4);
            work.CountFaces(false, 5);
            work.Pairs.Charge(13);
            work.ChargeTriangles(7);
        });
        Add(rows, "pieces-first", new(MaxPieces: 1, MaxPieceVertices: 1), work => work.ChargeDomain(Domain));
        Add(rows, "vertices-after-pieces", new(MaxPieces: 2, MaxPieceVertices: 6), work => work.ChargeDomain(Domain));
        Add(rows, "footprint-prefix", new(MaxFootprintCells: 4), work =>
        {
            work.ChargeFootprintCells(4);
            work.ChargeFootprintCells(1);
        });
        Add(rows, "read-prefix", new(MaxBoundFaces: 4), work =>
        {
            work.ChargeRead(4);
            work.CountFaces(true, 4);
            work.ChargeRead(1);
        });
        Add(rows, "traversal-prefix", new(MaxBoundCells: 4), work =>
        {
            work.ChargeBoundTraversal(1, 3);
            work.ChargeBoundTraversal(1, 1);
        });
        Add(rows, "pair-attempt", new(MaxPairChecks: 4), work =>
        {
            work.Pairs.Charge(4);
            work.Pairs.Charge(1);
        });
        Add(rows, "triangle-prefix", new(MaxTriangles: 4), work =>
        {
            work.ChargeTriangles(4);
            work.ChargeTriangles(1);
        });
        Add(rows, "traversal-int64", new(), work => work.ChargeBoundTraversal(1, long.MaxValue - 1));
        Add(rows, "traversal-wider-than-int64", new(), work => work.ChargeBoundTraversal(1, long.MaxValue));
        Add(rows, "traversal-decimal", new(), work => work.ChargeBoundTraversal(1, (BigInteger.One << 96) - 2));
        Add(rows, "traversal-wider-than-decimal", new(), work => work.ChargeBoundTraversal(1, (BigInteger.One << 96) - 1));
        Add(rows, "traversal-wider-than-128-bits", new(),
            work => work.ChargeBoundTraversal((BigInteger.One << 128) - 1, 6));
        AddPair(rows, "parent-first", new(3, compile: true), 4, compile: true);
        AddPair(rows, "validation-child", new(9, compile: true), 4, compile: false);
        AddLimits(rows, "negative-body-first", new(MaxPieces: -1, Reads: new(MaxSourceFacesPerBound: -1)));
        AddLimits(rows, "negative-nested-first", new(Reads: new MapRefinementLimits(MaxPairChecks: -1, MaxContextPatches: -1)));

        string actual = rows.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_WORK_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, Trace), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", Trace)), actual);
    }

    static void Add(StringBuilder rows, string name, MapWaterCompileLimits limits, Action<MapWaterWorkMeter> run)
    {
        var meter = new MapWaterWorkMeter(limits);
        object[] refusal = Observe(() => run(meter));
        var work = meter.Work;
        Append(rows, name, refusal, new object[]
        {
            work.Pieces, work.PieceVertices, work.FootprintRects, work.FootprintCells, work.BoundReads, work.UpperFaces,
            work.LowerFaces, work.PairChecks, work.Triangles, work.BoundSlots, work.BoundCells
        });
    }

    static void AddPair(StringBuilder rows, string name, MapWaterWorkBudget parent, long limit, bool compile)
    {
        var child = new MapWaterWorkBudget(limit, compile, parent);
        object[] refusal = Observe(() => child.Charge(5));
        Append(rows, name, refusal, new object[] { parent.Charged, child.Charged });
    }

    static void AddLimits(StringBuilder rows, string name, MapWaterCompileLimits limits)
    {
        string invalid = "-";
        try { limits.Validate(); }
        catch (ArgumentOutOfRangeException error) { invalid = error.ParamName ?? "-"; }
        Append(rows, name, new object[] { invalid }, Array.Empty<object>());
    }

    static object[] Observe(Action run)
    {
        try { run(); }
        catch (MapWaterCapacityException error) { return Refusal(error.Finding, error.Capacity?.Requested); }
        catch (MapDocumentException error) { return Refusal(MapDocumentFinding.FromException(error)!, null); }
        return new object[] { "-" };
    }

    static object[] Refusal(MapDocumentFinding finding, decimal? requested) => new object[]
    {
        (int)finding.Reason, finding.Budget ?? "-", Format(finding.ActualCount), Format(finding.Limit), Format(requested)
    };

    static void Append(StringBuilder rows, string name, object[] refusal, object[] work)
    {
        rows.Append(name);
        foreach (object value in refusal) rows.Append('\t').Append(Format(value));
        foreach (object value in work) rows.Append('\t').Append(Format(value));
        rows.Append('\n');
    }

    static string Format(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } text
        ? text : "-";
}
