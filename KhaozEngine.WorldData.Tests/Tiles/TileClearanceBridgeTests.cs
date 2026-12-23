using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TileClearanceRuleRows;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Runs the native check on a mesh source that edits its world, writes into its meshes or fails.</summary>
[Collection("AllocSensitive")]
public sealed class TileClearanceBridgeTests
{
    private const string Dot = "dot", Slab = "slab", Tower = "tower";

    /// <summary>Answers with the given function on the thread that made it, and lists the references in the order of the calls.</summary>
    private sealed class Source(Func<string, (bool Loaded, ClearanceMesh? Mesh, string? Error)> answer) : ITileMeshGeometry
    {
        private readonly int _caller = Environment.CurrentManagedThreadId;

        internal List<string> Asked { get; } = [];

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh, [NotNullWhen(false)] out string? error)
        {
            Assert.Equal(_caller, Environment.CurrentManagedThreadId);
            Asked.Add(meshRef);
            (bool loaded, mesh, error) = answer(meshRef);
            return loaded;
        }
    }

    /// <summary>A dot in object 1 half a metre inside the slab of object 2, and the slab of object 3 eight tiles to the east.</summary>
    private sealed class World
    {
        internal World()
        {
            Document.GetOrCreateRegion(default).Objects.AddRange([
                new() { Id = 1, ArchetypeId = "s" }, new() { Id = 2, ArchetypeId = "o" }, new() { Id = 3, ArchetypeId = "o", X = 8 }]);
            Give("s", Dot, "s");
            Give("o", Slab, "o");
            Declare("near");
        }

        internal TileWorldDocument Document { get; } = new() { PlaneCount = 1 };

        internal TileWorldCatalogs Catalogs { get; set; } = Load(['s', 'o']);

        internal List<TileObject> Objects => Document.GetRegion(default)!.Objects;

        internal void Give(string key, string? mesh, string tag) => (Catalogs.Archetypes[key].MeshRef, Catalogs.Archetypes[key].Tags) = (mesh!, [tag]);

        /// <summary>Moves the dot into the other slab, gives both slabs a deeper mesh and renames the rule.</summary>
        internal void Edit()
        {
            Objects[0].X = 8;
            Catalogs.Archetypes["o"].MeshRef = Tower;
            Declare("next");
        }

        private void Declare(string rule) => Document.SetClearance(new("meshes", 0.25f, rules: [new(rule, ["s"], ["o"])]));

        internal IReadOnlyList<TileWorldIssue> Check(ITileMeshGeometry meshes)
        {
            using var read = Read(Document, Catalogs);
            return TileClearanceAdapter.Check(read, meshes);
        }

        internal IReadOnlyList<TileWorldIssue> CheckLive(ITileMeshGeometry meshes) => TileWorldClearance.Check(Document, Catalogs, meshes);
    }

    private static readonly Finding[] Before = [Overlap("near", 0, 2, 0.5f)], After = [Overlap("next", 8, 3, 0.75f)];

    private static Finding Overlap(string rule, int x, long obstacle, float depth) =>
        new(TileWorldClearance.OverlapCode, default(RegionCoord), new(x, 0, 0), new(rule, 1, obstacle, depth));

    private static ClearanceMesh Mesh(string reference) => reference switch
    {
        Dot => new([new(0f, 0.5f, 0f)], [0, 0, 0]),
        Slab => Box(0f, 2f),
        Tower => Box(-0.25f, 4f),
        _ => throw new InvalidOperationException($"Unknown mesh {reference}."),
    };

    private static ClearanceMesh Box(float lowest, float top) =>
        new([new(-1f, top, -1f), new(1f, top, -1f), new(-1f, top, 1f), new(1f, top, 1f), new(0f, lowest, 0f)], [0, 1, 2, 1, 3, 2]);

    private static Source Steady() => new(reference => (true, Mesh(reference), null));

    [NativeFact]
    public void AcquisitionUsesThePreCallbackWorldAndOwnsEachReturn()
    {
        World world = new(), other = new();
        using var mirror = world.Document.StartNativeMirror();
        Assert.Equal(Before, Exposed(world.CheckLive(Steady())));
        Assert.Equal(Before, Exposed(world.Check(Steady())));

        IReadOnlyList<TileWorldIssue> nested = [];
        List<ClearanceMesh> given = [];
        var source = Unsteady(world, given, () =>
        {
            // Another thread can publish the edit only while this one holds no writer lock.
            Assert.Equal(After, Exposed(OnAThreadOfItsOwn(() => world.Check(Steady()))));
            nested = world.Check(Steady());
        });
        var first = world.Check(source);
        Assert.Equal(Before, Exposed(first));
        Assert.Equal([Slab, Dot], source.Asked);
        Assert.Equal(After, Exposed(nested));
        TileWorldIssue[] returned = [.. first];

        // The shipping check places its objects after the last call, so there the same edit moves the dot.
        Assert.Equal([Overlap("near", 8, 3, 0.5f)], Exposed(other.CheckLive(Unsteady(other, [], () => { }))));

        var second = world.Check(Steady());
        Assert.Equal(After, Exposed(second));
        Assert.Equal(After, Exposed(world.CheckLive(Steady())));
        foreach (var mesh in given) Spoil(mesh);
        world.Objects.Clear();
        Assert.Empty(world.Check(Steady()));
        mirror.Dispose();
        Assert.Equal(returned, first);
        Assert.Equal(After, Exposed(second));
        Assert.Equal(After, Exposed(nested));
    }

    /// <summary>Edits the world in its first call. Every later call spoils the mesh of the one before.</summary>
    private static Source Unsteady(World world, List<ClearanceMesh> given, Action edited) => new(reference =>
    {
        if (given.Count == 0)
        {
            world.Edit();
            edited();
        }
        else Spoil(given[^1]);
        given.Add(Mesh(reference));
        return (true, given[^1], null);
    });

    /// <summary>A pool task could run on the thread that waits for it.</summary>
    internal static T OnAThreadOfItsOwn<T>(Func<T> read) =>
        Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();

    /// <summary>Raises the lowest point of a mesh by a quarter of a metre. Only a cast reaches the arrays of a ClearanceMesh.</summary>
    private static void Spoil(ClearanceMesh mesh) => ((Vector3[])mesh.Positions)[^1].Y += 0.25f;

    [NativeFact]
    public void ArgumentFailuresBecomeFindingsAndOthersLeaveAsTheSameObject()
    {
        const string gone = "nothing under this name", refused = "not a mesh";
        var world = new World();
        using var mirror = world.Document.StartNativeMirror();

        // No ClearanceMesh holds an index past its positions unless its source wrote it there. The managed check never looks again.
        Source broken = new(reference =>
        {
            var mesh = Mesh(reference);
            if (reference == Dot) ((int[])mesh.Indices)[1] = 1;
            return (true, mesh, null);
        });
        Assert.Equal([new Finding(TileWorldClearance.MeshCode)], Exposed(world.Check(broken)));
        Assert.Throws<IndexOutOfRangeException>(() => world.CheckLive(broken));

        // A blank reference and a shared one keep the places of the findings and those of the calls apart.
        (string Key, string? Mesh, string Tag, string Reason)[] pieces =
        [
            ("a", null, "s", ""), ("b", "missing", "s", gone), ("c", "silent", "s", ""), ("d", "hollow", "s", ""),
            ("e", "refused", "s", refused), ("f", "missing", "s", gone), ("g", "wide", "o", ""),
        ];
        world.Catalogs = Load([.. pieces.Select(piece => piece.Key[0]), 's', 'o']);
        world.Give("s", Dot, "s");
        world.Give("o", Slab, "o");
        foreach (var (key, mesh, tag, _) in pieces) world.Give(key, mesh, tag);
        world.Objects.AddRange(pieces.Select((piece, i) => new TileObject { Id = 10 + i, ArchetypeId = piece.Key }));

        Source live = Failing(), native = Failing();
        var issues = world.Check(native);
        Assert.Equal([.. Enumerable.Repeat(new Finding(TileWorldClearance.MeshCode), pieces.Length), .. Before], Exposed(issues));
        Assert.Equal(Exposed(world.CheckLive(live)), Exposed(issues));
        Assert.Equal(["missing", "silent", "hollow", "refused", "wide", Slab, Dot], native.Asked);
        Assert.Equal(live.Asked, native.Asked);
        foreach (var (piece, issue) in pieces.Zip(issues))
        {
            Assert.Contains($"'{piece.Key}'", issue.Message);
            Assert.Contains(piece.Reason, issue.Message);
        }

        var sentinel = new NotSupportedException();
        foreach (var check in (Func<ITileMeshGeometry, IReadOnlyList<TileWorldIssue>>[])[world.Check, world.CheckLive])
        {
            var failing = new Source(reference => reference == "hollow" ? throw sentinel : (false, null, null));
            Assert.Same(sentinel, Assert.Throws<NotSupportedException>(() => check(failing)));
            Assert.Equal(["missing", "silent", "hollow"], failing.Asked);
        }

        static Source Failing() => new(reference => reference switch
        {
            "missing" => (false, null, gone),
            "silent" => (false, null, null),
            "hollow" => (true, null, null),
            "refused" => throw new ArgumentOutOfRangeException(nameof(reference), refused),
            "wide" => (true, new([default, new(3000f, 0f, 3000f)], [0, 1, 1]), null),
            _ => (true, Mesh(reference), null),
        });
    }

    [NativeFact]
    public void WorldsThatOnlyTheManagedCheckTakesThrowATypeOfTheirOwn()
    {
        var world = new World();
        using var mirror = world.Document.StartNativeMirror();
        Assert.Equal(Dot, Assert.Throws<TileClearanceUnsupportedException>(() => world.Check(Endless())).MeshRef);

        world.Catalogs.Archetypes["o"].Id = null!;
        var source = Steady();
        Assert.Null(Assert.Throws<TileClearanceUnsupportedException>(() => world.Check(source)).MeshRef);
        Assert.Equal("key", Assert.Throws<ArgumentNullException>(() => world.CheckLive(source)).ParamName);
        Assert.Empty(source.Asked);
    }

    /// <summary>A dot so tall that its samples need more room than an array has. The managed check has no such limit.</summary>
    private static Source Endless() => new(reference => (true, reference == Dot ? new([default, new(0f, 18446744073709551616f, 0f)], [0, 1, 0]) : Mesh(reference), null));

    [NativeFact]
    public void AWorldWithoutRulesNeedsASourceButAsksItNothing()
    {
        var world = new World();
        using var mirror = world.Document.StartNativeMirror();
        world.Document.SetClearance(null);
        var source = Steady();
        foreach (var check in (Func<ITileMeshGeometry, IReadOnlyList<TileWorldIssue>>[])[world.Check, world.CheckLive])
        {
            Assert.Equal("meshes", Assert.Throws<ArgumentNullException>(() => check(null!)).ParamName);
            Assert.Empty(check(source));
        }
        Assert.Empty(source.Asked);
    }

    /// <summary>Nothing else checks clearance while this collection runs, so each token from the first to the last is one of these.</summary>
    [NativeFact]
    public void EveryExitReleasesItsPlanAndItsResult()
    {
        var world = new World();
        using var mirror = world.Document.StartNativeMirror();
        var (firstPlan, firstResult) = Adopted();
        Assert.Equal(Before, Exposed(world.Check(Steady())));
        Assert.Throws<IOException>(() => world.Check(new Source(_ => throw new IOException())));
        Assert.Throws<TileClearanceUnsupportedException>(() => world.Check(Endless()));
        world.Objects[0].Plane = 1;
        Assert.Equal("plane", Assert.Throws<ArgumentOutOfRangeException>(() => world.Check(Steady())).ParamName);

        // Neither of these gets as far as a plan or a mesh.
        var source = Steady();
        using (var bare = Read(world.Document, catalogs: null)) Refused<TileAdmissionException>(bare, read => TileClearanceAdapter.Check(read, source));
        world.Objects.Add(null!);
        Assert.Throws<NullReferenceException>(() => world.Check(source));
        Assert.Empty(source.Asked);
        world.Objects.RemoveAt(3);
        var (lastPlan, lastResult) = Adopted();
        Assert.Equal((firstPlan + 5, firstResult + 4), (lastPlan, lastResult));
        for (ulong token = firstPlan; token <= lastPlan; token++)
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_release_clearance_plan(token));
        for (ulong token = firstResult; token <= lastResult; token++)
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_tiles_release_clearance_result(token));

        (ulong Plan, ulong Result) Adopted()
        {
            using var read = Read(world.Document, world.Catalogs);
            using var plan = TileClearanceAdapter.Prepare(read);
            var missing = Array.ConvertAll(TileClearanceAdapter.Schedule(plan), _ => new TileAcquiredMesh(khaoz_tiles_acquisition.KHAOZ_TILES_ACQUISITION_MISSING, [], []));
            using var result = TileClearanceAdapter.Run(plan, missing, fusedSteps: false, sseInverse: false);
            return (plan.Borrow(token => token), result.Borrow(token => token));
        }
    }

    [Fact]
    public void EarlyEndsThrowAndNeverGiveAnEmptyAnswer()
    {
        var solid = ClearanceSolid.Build(Mesh(Slab), 0.25f);
        var live = Assert.Throws<ArgumentException>(() => ClearanceProbe.Deepest(ClearanceSamples.Build(Mesh(Dot), 0.25f), Matrix4x4.Identity, solid, default, 0f));
        var native = Assert.IsType<ArgumentException>(Ended(khaoz_tiles_clearance_fatal.KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE));
        Assert.Equal(live.ParamName, native.ParamName);
        // A placement has to carry its outcome, and no kind follows the last one.
        Assert.Throws<InvalidDataException>(() => Ended(khaoz_tiles_clearance_fatal.KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT));
        Assert.Throws<InvalidDataException>(() => Ended(khaoz_tiles_clearance_fatal.KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES + 1));

        static Exception? Ended(khaoz_tiles_clearance_fatal kind) => TileClearanceAdapter.ToException(new() { kind = (byte)kind }, []);
    }
}
