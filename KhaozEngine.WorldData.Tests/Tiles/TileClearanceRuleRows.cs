using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the clearance rule and report steps through the native calls. The shipping check and the adapter have to agree with the frozen rows on all that an issue exposes.</summary>
internal static class TileClearanceRuleRows
{
    /// <summary>One issue without its message.</summary>
    internal readonly record struct Finding(string Code, RegionCoord? Region = null, TileCoord? Tile = null, TileClearanceOverlap? Overlap = null);

    /// <summary>Gives each reference what the payload says about it, and lists the references in the order of the calls.</summary>
    internal sealed class Meshes(ClearanceRulesOracle.Source[] sources) : ITileMeshGeometry
    {
        internal List<string> Asked { get; } = [];

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh, [NotNullWhen(false)] out string? error)
        {
            Asked.Add(meshRef);
            var source = sources.Single(source => source.Reference == meshRef);
            (mesh, error) = (null, "none");
            switch (source.Outcome)
            {
                case ClearanceRulesOracle.Loaded:
                    mesh = new(source.Points, source.Indices);
                    return true;
                case ClearanceRulesOracle.Missing:
                    return false;
                case ClearanceRulesOracle.NullSuccess:
                    mesh = null!;
                    return true;
                case ClearanceRulesOracle.ArgumentFailure:
                    throw new ArgumentException(null, nameof(meshRef));
                default:
                    throw new InvalidOperationException($"Unknown source outcome {source.Outcome}.");
            }
        }
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (command.Word(0) == ClearanceRulesOracle.SortOperation)
            return TileOracleTests.AssertRows(command, [.. ClearanceRulesOracle.Lists(command).SelectMany(SortedRows)]);

        var document = new TileWorldDocument();
        var catalogs = new TileWorldCatalogs();
        var results = new List<(TileStoreHandle Held, bool Report)>();
        try
        {
            using (TileVersionReads.Open(document))
                foreach (var scene in ClearanceRulesOracle.Scenes(command))
                {
                    catalogs = Apply(document, scene, catalogs);
                    var result = (Held: TileClearanceParityTests.Check(document, catalogs, scene.Sources, TileClearanceParityTests.Arithmetic.OfRuntime), scene.Report);
                    results.Add(result);
                    // A world that the frozen check fails on has the engine's own answer to compare the shipping code with.
                    var frozen = ClearanceRulesOracle.Check(scene);
                    var expected = TileUnbuildableSteps.Skips(command.Step, results.Count - 1, frozen) ? Answered(result.Held, result.Report) : frozen;
                    AssertBothChecks(expected, document, catalogs, scene.Sources);
                }

            // Every result is read after the later publications and without its plan or document.
            var answers = results.Select(result => Answered(result.Held, result.Report));
            // A failed check names its place behind the failure.
            return TileOracleTests.AssertRows(command, TileUnbuildableSteps.Rows(command, answers, row => row.Id is >= 19 and <= 23));
        }
        finally
        {
            foreach (var (held, _) in results) held.Dispose();
        }
    }

    private static TileRow[] Answered(TileStoreHandle held, bool report) =>
        [.. TileClearanceParityTests.Rows(TileClearanceAdapter.Copy(held), report)];

    private static IEnumerable<TileRow> SortedRows(long[] ids)
    {
        List<(long Id, int Place)> items = [.. ids.Select((id, place) => (id, place))];
        items.Sort((a, b) => a.Id.CompareTo(b.Id));
        return [new(1, TileFieldType.U32, (uint)items.Count), .. items.Select(item => new TileRow(2, TileFieldType.U32, (uint)item.Place))];
    }

    /// <summary>Writes a scene over a live document and returns the catalogs that hold its archetypes, the given ones if they list them.</summary>
    private static TileWorldCatalogs Apply(TileWorldDocument document, ClearanceRulesOracle.Scene scene, TileWorldCatalogs catalogs)
    {
        catalogs = TilePlacementParityTests.Apply(document, scene.World, catalogs);
        foreach (var kind in scene.Plan.Kinds)
        {
            var archetype = catalogs.Archetypes[Id(kind.Key)!];
            (archetype.Id, archetype.MeshRef, archetype.Tags) = (kind.Id!, kind.MeshRef!, kind.Tags?.ToList()!);
        }
        foreach (var (coord, slots) in scene.Plan.Regions)
            foreach (var (placed, slot) in document.GetRegion(new(coord.Rx, coord.Rz))!.Objects.Zip(slots))
                placed.Tags = slot.Tags?.ToList()!;
        document.SetClearance(new("meshes", scene.CellSize, scene.Plan.Waiver,
            [.. scene.Plan.Rules!.Select((rule, i) => new TileClearanceRule(scene.Names[i], rule.Subjects, rule.Obstacles, scene.Tolerances[i]))]));
        return catalogs;
    }

    /// <summary>Runs the shipping check and the adapter on fresh meshes, and compares what each exposes with the rows of one world.</summary>
    internal static void AssertBothChecks(TileRow[] frozen, TileWorldDocument document, TileWorldCatalogs catalogs, ClearanceRulesOracle.Source[] sources)
    {
        Meshes live = new(sources), native = new(sources);
        AssertExposed(frozen, () => TileWorldClearance.Check(document, catalogs, live));
        AssertExposed(frozen, () =>
        {
            using var read = TileProductFixture.Read(document, catalogs);
            return TileClearanceAdapter.Check(read, native);
        });
        Assert.Equal(live.Asked, native.Asked);
    }

    private static void AssertExposed(TileRow[] frozen, Func<IReadOnlyList<TileWorldIssue>> check)
    {
        IReadOnlyList<TileWorldIssue> issues;
        try
        {
            issues = check();
        }
        catch (Exception error)
        {
            Assert.Equal(TileOutcomeRows.Failure(error), frozen.Take(2));
            return;
        }
        Assert.Equal(Exposed(issues), Findings(frozen));
    }

    internal static Finding[] Exposed(IReadOnlyList<TileWorldIssue> issues) =>
        [.. issues.Select(issue => new Finding(issue.Code, issue.Region, issue.Tile, issue.Overlap))];

    private static Finding[] Findings(TileRow[] frozen)
    {
        Assert.Equal(1u, frozen[0].Id);
        int[] starts = [.. Enumerable.Range(0, frozen.Length).Where(i => frozen[i].Id == 2), frozen.Length];
        Assert.Equal(frozen[0].Bits, (ulong)starts.Length - 1);
        return [.. starts.Zip(starts.Skip(1), (from, to) => Read(frozen[from..to]))];
    }

    private static Finding Read(TileRow[] fields)
    {
        return (int)Field(2).Bits switch
        {
            ClearanceRulesOracle.RuleKind => new(TileWorldClearance.RuleCode),
            ClearanceRulesOracle.MeshKind => new(TileWorldClearance.MeshCode),
            ClearanceRulesOracle.OverlapKind => new(TileWorldClearance.OverlapCode, new(Whole(11), Whole(12)), new(Whole(13), Whole(14), Whole(15)),
                new(Field(3).Text!, (long)Field(16).Bits, (long)Field(17).Bits, BitConverter.UInt32BitsToSingle((uint)Field(18).Bits))),
            _ => throw new InvalidOperationException($"Unknown issue kind {Field(2).Bits}."),
        };

        TileRow Field(uint id) => fields.Single(row => row.Id == id);

        int Whole(uint id) => (int)(uint)Field(id).Bits;
    }
}
