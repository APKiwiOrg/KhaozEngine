using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native clearance schedules with what the live TileWorldClearance loads and reports, and replays the plan steps.</summary>
public sealed unsafe class TilePlanParityTests
{
    private const int Samples = (int)khaoz_tiles_clearance_demand.KHAOZ_TILES_CLEARANCE_SAMPLES, Solid = (int)khaoz_tiles_clearance_demand.KHAOZ_TILES_CLEARANCE_SOLID;
    private const int WitnessKey = '!';
    private const string Witness = "witness";

    private static readonly ClearanceMesh Small = new([new(-0.25f, 0.5f, -0.25f), new(0.25f, 0.5f, -0.25f), new(0f, 0.5f, 0.25f)], [0, 1, 2]);

    /// <summary>Reaches eight metres each way, so it holds every small mesh of a scene.</summary>
    private static readonly ClearanceMesh Large =
        new([new(-8f, 8f, -8f), new(8f, 8f, -8f), new(-8f, 8f, 8f), new(8f, 8f, 8f), new(0f, -8f, 0f)], [0, 1, 2, 1, 3, 2]);

    /// <summary>Few samples along a diagonal whose bounds need more cells than a solid may have.</summary>
    private static readonly ClearanceMesh Sprawling = new([default, new(3000f, 0f, 3000f), new(3000f, 0f, 3000f)], [0, 1, 2]);

    private readonly record struct Demand(string Mesh, int Products);

    /// <summary>One native plan, which needs neither the read nor the document it came from.</summary>
    private sealed class Plan(ulong token) : IDisposable
    {
        internal Demand[] Copy()
        {
            int sized = Fill(token, [], [], out var sizes, out _);
            Assert.Equal((int)(sizes.rows_required == 0 ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY), sized);
            var rows = new khaoz_tiles_clearance_input[sizes.rows_required];
            var text = new byte[sizes.text_required];
            Assert.Equal((int)KHAOZ_OK, Fill(token, rows, text, out var counts, out var refusal));
            Assert.Equal(default, refusal);
            Assert.Equal((sizes.rows_required, sizes.text_required), (counts.rows_written, counts.text_written));
            Assert.Equal(Enumerable.Range(0, rows.Length), rows.Select(row => (int)row.ordinal));
            return [.. rows.Select(row => new Demand(TileWalkRowsParityTests.Text(text, row.mesh_ref)!, row.demand))];
        }

        public void Dispose() => Assert.Equal((int)KHAOZ_OK, khaoz_tiles_release_clearance_plan(token));
    }

    /// <summary>Gives each reference a mesh or none, and lists the references in the order of their loads.</summary>
    private sealed class Meshes(Func<string, ClearanceMesh?> choose) : ITileMeshGeometry
    {
        internal List<string> Loads { get; } = [];

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh, [NotNullWhen(false)] out string? error)
        {
            Loads.Add(meshRef);
            mesh = choose(meshRef);
            error = mesh is null ? "none" : null;
            return mesh is not null;
        }
    }

    [NativeFact]
    public void PlanRetainsFirstUseAcrossCatalogReplacement()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        document.GetOrCreateRegion(default).Objects.AddRange([
            new() { Id = 1, ArchetypeId = "a" }, new() { Id = 2, ArchetypeId = "b" }, new() { Id = 3, ArchetypeId = "c" }]);
        document.SetClearance(new("meshes", rules: [new("near", ["s"], ["o"])]));
        var catalogs = Load(['a', 'b', 'c']);
        foreach (var (key, mesh, tag) in ((string, string, string)[])[("a", "k", "s"), ("b", "m", "o"), ("c", "k", "o")])
            (catalogs.Archetypes[key].MeshRef, catalogs.Archetypes[key].Tags) = (mesh, [tag]);

        // The first and the last archetype share a mesh.
        Demand[] first = [new("k", Samples | Solid), new("m", Solid)], replaced = [new("z", Samples), new("m", Solid), new("k", Solid)];
        Plan held;
        using (document.StartNativeMirror())
        {
            using (var read = Read(document, catalogs)) held = Prepare(read, out _)!;
            Assert.Equal(first, held.Copy());
            Assert.Equal(first.Select(demand => demand.Mesh), Loads(document, catalogs));

            catalogs.Archetypes["a"].MeshRef = "z";
            using var edited = Read(document, catalogs);
            using var fresh = Prepare(edited, out _)!;
            Assert.Equal(replaced, fresh.Copy());
            Assert.Equal(replaced.Select(demand => demand.Mesh), Loads(document, catalogs));
            Assert.Equal(first, held.Copy());
        }
        Assert.Equal(first, held.Copy());
        held.Dispose();
    }

    [NativeFact]
    public void SchedulesFollowTheLoadsOfTheLiveCheck()
    {
        const int kinds = 24;
        string?[] meshes = ["k", "m", "K", "m ", null, "\u0085\u3000", "\ud800", "\ue000", "\ud800\udc00", ""], waivers = [null, "w", "t3"];
        int[] keys = [.. Enumerable.Range('a', kinds)];
        RegionCoord[] regions = [default, new(-1, 0), new(0, -1)];
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var mirror = document.StartNativeMirror();
        foreach (var key in regions) document.GetOrCreateRegion(key);
        var catalogs = Load(keys);
        var seen = new HashSet<int>();
        for (int round = 0; round < 12; round++)
        {
            for (int i = 0; i < kinds; i++)
            {
                var archetype = catalogs.Archetypes[Id(keys[i])!];
                // Every third archetype takes the id of another one, so its objects join that piece.
                archetype.Id = NameOf(i % 3 == 2 ? (i + round) % kinds : i);
                archetype.MeshRef = meshes[(i * 7 + round) % meshes.Length]!;
                archetype.Tags = i % 5 == 4 ? null : [$"t{(i + round) % 6}", $"t{i * round % 7}"];
            }
            for (int region = 0; region < regions.Length; region++)
            {
                var objects = document.GetRegion(regions[region])!.Objects;
                objects.Clear();
                for (int i = 0; i < 20; i++)
                    objects.Add(new()
                    {
                        Id = region * 100 + i, ArchetypeId = Id('a' + (i * 11 + region * 5 + round) % (kinds + 2))!, X = regions[region].Rx, Z = regions[region].Rz,
                        Tags = (i % 4) switch { 0 => null, 1 => ["w"], 2 => ["W", $"t{i % 5}"], _ => [] },
                    });
            }
            document.SetClearance(new("meshes", 1f, waivers[round % 3], [
                new("first", [$"t{round % 6}"], [$"t{(round + 1) % 7}", "t2"]), new("missing", ["t3"], ["none"]), new("last", ["t5", "t1"], ["t4"])]));

            using var read = Read(document, catalogs);
            using var plan = Prepare(read, out _)!;
            var schedule = plan.Copy();
            Assert.Equal(Loads(document, catalogs), schedule.Select(demand => demand.Mesh));
            int blank = MeshIssues(document, catalogs, _ => Small).Length;
            foreach (var (mesh, products) in schedule)
            {
                // Only a piece that needs the solid can fail on its cells. The frozen rows alone check the samples bit.
                int failed = MeshIssues(document, catalogs, asked => asked == mesh ? Sprawling : Small).Length - blank;
                Assert.Equal(failed != 0, (products & Solid) != 0);
                seen.Add(products);
            }
        }
        Assert.Equal([Samples, Solid, Samples | Solid], seen.Order());

        // A surrogate pair and a unit past the surrogates, which UTF-16 and UTF-8 put in opposite orders.
        string NameOf(int kind) => meshes[^(kind % 2 + 2)] + Id(keys[kind]);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        var scenes = PlanOracle.Scenes(command);
        var plans = new List<(Plan? Held, khaoz_tiles_product_outcome Outcome)>();
        try
        {
            var document = new TileWorldDocument { PlaneCount = 1 };
            var catalogs = new TileWorldCatalogs();
            using (document.StartNativeMirror())
                foreach (var scene in scenes)
                {
                    catalogs = Apply(document, scene, catalogs);
                    using var read = Read(document, catalogs);
                    plans.Add((Prepare(read, out var outcome), outcome));
                    if (plans[^1].Held is { } held) Assert.Equal(Loads(document, catalogs), held.Copy().Select(demand => demand.Mesh));
                    else AssertSameFailure(() => Loads(document, catalogs), outcome);
                }

            // Every plan is read after the later publications and without its document.
            return TileOracleTests.AssertRows(command, TileUnbuildableSteps.Rows(command, scenes.Zip(plans).Select(pair => pair.Second.Held is { } held
                ? [.. Fields(pair.First, held.Copy())] : TileOutcomeRows.Failure(TileProductOutcome.Read(pair.Second.Outcome).ToException()!))));
        }
        finally
        {
            foreach (var (held, _) in plans) held?.Dispose();
        }
    }

    /// <summary>Writes a scene over a live document and returns the catalogs that hold its archetypes, the given ones if they list them.</summary>
    private static TileWorldCatalogs Apply(TileWorldDocument document, PlanOracle.Scene scene, TileWorldCatalogs catalogs, params int[] others)
    {
        RegionCoord[] order = [.. scene.Regions.Select(region => new RegionCoord(region.Coord.Rx, region.Coord.Rz))];
        if (!document.Regions.Keys.SequenceEqual(order))
        {
            // The slot that was freed last is filled first, so this gives a fresh order.
            foreach (var key in document.Regions.Keys.Reverse().ToArray()) document.DetachRegion(key);
            foreach (var key in order) document.GetOrCreateRegion(key);
            Assert.Equal(order, document.Regions.Keys);
        }
        long id = 0;
        foreach (var region in scene.Regions)
        {
            var key = new RegionCoord(region.Coord.Rx, region.Coord.Rz);
            var objects = document.GetRegion(key)!.Objects;
            objects.Clear();
            foreach (var slot in region.Slots)
            {
                id++;
                objects.Add(slot.Words is null ? TileUnbuildableSteps.EmptySlot(id) : new() { Id = id, ArchetypeId = Id(slot.Key)!, X = key.Rx, Z = key.Rz, Tags = slot.Tags?.ToList()! });
            }
        }
        catalogs = KeepOrLoad(catalogs, [.. scene.Kinds.Select(kind => kind.Key), .. others]);
        foreach (var kind in scene.Kinds)
        {
            var archetype = catalogs.Archetypes[Id(kind.Key)!];
            (archetype.Id, archetype.MeshRef, archetype.Tags) = (kind.Id!, kind.MeshRef!, kind.Tags?.ToList()!);
        }
        document.SetClearance(scene.Rules is not { } rules ? null
            : new("meshes", 1f, scene.Waiver, [.. rules.Select((rule, i) => new TileClearanceRule($"{i}", rule.Subjects, rule.Obstacles))]));
        return catalogs;
    }

    /// <summary>The copied schedule, then the issue slots and the sides of each rule as the live check shows them on a disposable scene.</summary>
    private static IEnumerable<TileRow> Fields(PlanOracle.Scene scene, Demand[] schedule)
    {
        List<TileRow> rows = [Count(1, schedule.Length)];
        for (int i = 0; i < schedule.Length; i++)
            rows.AddRange([Count(2, i), TileRow.String(3, TileFieldType.RawUtf16LE, schedule[i].Mesh), new(4, TileFieldType.U8, (uint)schedule[i].Products)]);

        var document = new TileWorldDocument { PlaneCount = 1 };
        var catalogs = Apply(document, scene, new(), WitnessKey);
        // A piece gives equal issues in two runs, so the runs show which mesh it waits for.
        var slots = MeshIssues(document, catalogs, _ => null);
        var blank = MeshIssues(document, catalogs, _ => Small);
        var waiting = Array.ConvertAll(schedule, demand => MeshIssues(document, catalogs, mesh => mesh == demand.Mesh ? null : Small));
        rows.Add(Count(5, slots.Length));
        rows.AddRange(slots.Select(issue => blank.Contains(issue) ? new(6, TileFieldType.U32, Present: false)
            : Count(6, Array.FindIndex(waiting, issues => issues.Contains(issue)))));

        var rules = scene.Rules ?? [];
        rows.Add(Count(7, rules.Length));
        if (rules.Length == 0) return rows;
        foreach (var archetype in catalogs.Archetypes.Values) archetype.MeshRef = "small";
        (catalogs.Archetypes[Id(WitnessKey)!].MeshRef, catalogs.Archetypes[Id(WitnessKey)!].Tags) = (Witness, [Witness]);
        document.Regions.Values.First().Objects.Add(new() { Id = long.MaxValue, ArchetypeId = Id(WitnessKey)! });
        foreach (var rule in rules)
        {
            long[]? subjects = Side(rule.Subjects), obstacles = Side(rule.Obstacles);
            bool kept = subjects is not null && obstacles is not null;
            rows.AddRange([new(8, TileFieldType.Bool, subjects is null ? 1u : 0u), new(9, TileFieldType.Bool, obstacles is null ? 1u : 0u)]);
            rows.AddRange(Listed(10, kept ? subjects! : []));
            rows.AddRange(Listed(12, kept ? obstacles! : []));
        }
        return rows;

        // The witness overlaps every object that the tags select. Without an archetype for the tags the rule is an issue.
        long[]? Side(string[] tags)
        {
            document.SetClearance(new("meshes", 1f, scene.Waiver, [new("side", tags, [Witness])]));
            var issues = TileWorldClearance.Check(document, catalogs, new Meshes(mesh => mesh == Witness ? Large : Small));
            if (issues.Any(issue => issue.Code == TileWorldClearance.RuleCode)) return null;
            var found = issues.Select(issue => issue.Overlap!.Value.SubjectObjectId).ToHashSet();
            return [.. document.AllObjects().Select(placed => placed.Id).Where(found.Contains)];
        }

        static TileRow Count(uint id, int value) => new(id, TileFieldType.U32, (uint)value);
        static IEnumerable<TileRow> Listed(uint id, long[] ids) =>
            [Count(id, ids.Length), .. ids.Select(value => new TileRow(id + 1, TileFieldType.I64, (ulong)value))];
    }

    private static List<string> Loads(TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        var meshes = new Meshes(_ => Small);
        TileWorldClearance.Check(document, catalogs, meshes);
        return meshes.Loads;
    }

    private static TileWorldIssue[] MeshIssues(TileWorldDocument document, TileWorldCatalogs catalogs, Func<string, ClearanceMesh?> choose) =>
        [.. TileWorldClearance.Check(document, catalogs, new Meshes(choose)).Where(issue => issue.Code == TileWorldClearance.MeshCode)];

    /// <summary>The plan of one read, or null with its outcome.</summary>
    private static Plan? Prepare(in TileNativeRead read, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context), token;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_prepare_clearance(lease, &context, &token, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        Assert.Equal(TileProductOutcome.Read(failure) == default, token != 0);
        return token == 0 ? null : new(token);
    }

    private static int Fill(ulong plan, khaoz_tiles_clearance_input[] rows, byte[] text, out khaoz_tiles_clearance_input_counts counts,
        out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_clearance_input* values = rows)
        fixed (byte* units = text)
        fixed (khaoz_tiles_clearance_input_counts* sizes = &counts)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_clearance_input_buffers
            {
                rows = values, row_capacity = (uint)rows.Length, text = units, text_capacity = (uint)text.Length,
            };
            return khaoz_tiles_read_clearance_inputs(plan, &buffers, sizes, denial);
        }
    }
}
