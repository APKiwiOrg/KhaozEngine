using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Storage;
using Xunit;
using ScopeText = KhaozEngine.Tests.WorldData.MapReading.MapSurfaceSessionTraceTests.ScopeText;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapScopedAcquisitionTraceTests
{
    static readonly string[] Names = ["dense", "cave", "river", "rooms", "shore", "stacked"];
    static readonly Dictionary<string, Func<string>> Written = new()
    {
        ["ground"] = () => MapSurfaceIncidenceCase.Text(WindowGroundFixtures.Document()),
        ["parted"] = () => MapSurfaceIncidenceCase.Text(WindowGroundFixtures.Document(WindowGroundFixtures.Parted())),
        ["smallest"] = () => MapSurfaceIncidenceCase.Text(WindowGroundFixtures.Document(WindowGroundFixtures.SmallestCells())),
    };
    static readonly string[] Assets = [new('a', 64), new('0', 64), new('a', 64)];

    [Fact]
    public void Acquired_windows_match_native_facts_and_membership()
    {
        string work = Directory.CreateTempSubdirectory("map-acquisition-").FullName;
        try
        {
            string dense = Path.Combine(work, "dense");
            MapSurfaceSessionFolder.Restore(dense, File.ReadAllText(MapPageTrace.Fixture("session-folder.tsv")));
            var folders = new Dictionary<string, Dictionary<string, byte[]>>(StringComparer.Ordinal)
            {
                ["dense"] = MapSurfaceSessionFolder.Snapshot(dense)
            };
            foreach (var name in Names.Skip(1))
            {
                var files = MapSurfaceSessionFolder.Snapshot(MapPageTrace.Fixture($"maps/{name}/tiled"));
                folders.Add(name, files);
                MapSurfaceSessionFolder.Restore(Path.Combine(work, name), files);
            }
            foreach (var (name, text) in Written)
                if (Environment.GetEnvironmentVariable("KE_MAP_ACQUISITION_UPDATE") is { } output) File.WriteAllText(Path.Combine(output, $"window-{name}.json"), text());
                else Assert.Equal(File.ReadAllText(MapPageTrace.Fixture($"window-{name}.json")), text());
            Compare("acquisition-directed.tsv", Directed(), folders, work);
            Compare("acquisition-seeds.tsv", Seeded(), folders, work);
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    sealed record Request(string Name, string Map, ScopeText Scope, string Damage = "-", bool Grid = false);

    static IEnumerable<Request> Directed()
    {
        foreach (var name in Names)
        {
            var scene = new ScopeText([0, 0], [-1, -1, 17, 17], null, null, [0, 1, 2], null, [256, 4096, 64, 32, 64, 8], null);
            yield return new(name + "-window", name, scene, Grid: true);
            yield return new(name + "-whole-window", name + "-file", scene, Grid: true);
            foreach (var (budget, slot, amount) in new[] { ("reads", 4, 0), ("depth", 5, 0), ("candidates", 0, 2) })
            {
                int[] limits = [.. scene.Limits];
                limits[slot] = amount;
                yield return new(name + "-" + budget, name, scene with { Limits = limits, Roles = [0] });
            }
        }
        var overlap = new ScopeText([0, 0], [-1, -1, 17, 17], null, null, [0], null, [3, 4096, 64, 32, 64, 8], null);
        yield return new("stacked-bound-overlap", "stacked-file", overlap);
        yield return new("stacked-bound-capacity", "stacked-file", overlap with { Limits = [2, 4096, 64, 32, 64, 8] });
        foreach (var (name, x, reads, depth) in new[] { ("west", -0.25f, 64, 8), ("middle", 400.75f, 64, 8), ("far", 1280.75f, 64, 8), ("few-reads", -0.25f, 1, 8), ("no-depth", -0.25f, 64, 0) })
            yield return new("ground-" + name, "ground-file", new([0, 0], [x, -0.25f, x + 0.5f, 0.75f], null, null, [0], null, [256, 4096, 64, 32, reads, depth], null));
        yield return new("ground-filtered", "ground-file", new([0, 0], [2560.25f, 0.25f, 2562.75f, 0.75f], null, null, [0], null, [256, 4096, 64, 32, 64, 8], null));
        foreach (var (name, x) in new[] { ("neither", 0.25f), ("room", 258.25f), ("ring", 513.25f) })
            yield return new("parted-" + name, "parted-file", new([0, 0], [x, 0.25f, x + 0.5f, 0.75f], null, null, [0], null, [256, 4096, 64, 32, 64, 8], null));
        yield return new("smallest-cells", "smallest-file", new([0, 0], [5.25f, 0.25f, 5.75f, 0.75f], null, null, [1], null, [256, 4096, 64, 32, 64, 8], null));
        int index = 0;
        foreach (string row in File.ReadLines(MapPageTrace.Fixture("session-questions.tsv")).Take(10))
        {
            string[] fields = row.Split('\t');
            yield return new("damage/" + index++, fields[0], Scope(fields), fields[10]);
        }
        var border = new ScopeText([0, 0], [64, 0, 64, 0], null, null, [0], [], [32, 1, 0, 1, 1, 1], null);
        yield return new("slot-edge", "stacked", border);
        yield return new("whole-empty", "stacked-file", border);
    }

    static IEnumerable<Request> Seeded()
    {
        int index = 0;
        foreach (string line in File.ReadLines(MapPageTrace.Fixture("session-questions.tsv")))
        {
            string[] fields = line.Split('\t');
            if (index >= 10 && (index % 3 != 0 || fields[0] != "dense"))
            {
                var scope = Scope(fields);
                var dice = new MapGroundRandom(0x73636F706564UL, index);
                int[] limits = [.. scope.Limits];
                if (dice.Chance(3)) limits[4] = dice.Below(3);
                if (dice.Chance(3)) limits[5] = dice.Below(3);
                yield return new("seed/" + index, fields[0], scope with { Limits = limits }, fields[10]);
            }
            index++;
        }
    }

    static ScopeText Scope(string[] fields) => new(Numbers(fields[1]), Numbers(fields[2]).Select(BitConverter.Int32BitsToSingle).ToArray(),
        fields[3] == "-" ? null : BitConverter.Int32BitsToSingle(Number(fields[3])),
        fields[4] == "-" ? null : BitConverter.Int32BitsToSingle(Number(fields[4])),
        Numbers(fields[5]), fields[6] == "-" ? null : fields[6].Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(text => Encoding.UTF8.GetString(Convert.FromHexString(text[1..]))).ToArray(),
        Numbers(fields[7]), fields[8] == "-" ? null : Numbers(fields[8]));

    static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);
    static int[] Numbers(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();

    static void Compare(string file, IEnumerable<Request> requests, Dictionary<string, Dictionary<string, byte[]>> folders, string work)
    {
        var trace = new StringBuilder();
        foreach (var request in requests)
        {
            string folder = Path.Combine(work, request.Map);
            if (request.Damage != "-") MapSurfaceSessionFolder.Damage(folder, request.Damage);
            try
            {
                var scope = request.Scope.Make();
                var source = Open(request.Map, folder);
                trace.Append(request.Name).Append('\t').Append(request.Map).Append('\t').Append(request.Scope)
                    .Append('\t').Append(request.Damage).Append('\t').Append(request.Grid ? '1' : '0').Append('\t')
                    .Append(Answer(source, scope, request.Grid)).Append('\n');
            }
            finally
            {
                if (request.Damage != "-") MapSurfaceSessionFolder.Restore(folder, folders[request.Map]);
            }
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_ACQUISITION_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(file)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static IMapSurfaceSource Open(string map, string folder)
    {
        if (!map.EndsWith("-file", StringComparison.Ordinal)) return MapStoredSurfaceSource.Open(folder);
        string name = map[..^5];
        return MapDocumentSurfaceSource.Capture(Written.TryGetValue(name, out var written) ? MapDocumentFile.LoadText(written()) : name == "dense"
            ? MapDocumentFile.LoadText(MapSurfaceIncidenceCase.Text(MapSurfaceSessionFolder.Dense()))
            : MapDocumentFile.Load(MapPageTrace.Fixture($"maps/{name}/whole.json")));
    }

    static string Answer(IMapSurfaceSource source, MapSurfaceScope scope, bool grid)
    {
        try
        {
            var view = MapScopedSurfaces.Acquire(source, scope, Assets);
            var witness = view.ReadWitness;
            return string.Join('|', (int)view.Status, view.PagesRead, view.RecordReads,
                view.Capacity is { } c ? FormattableString.Invariant($"{c.LimitName},{c.Requested},{c.Allowance}") : "-",
                witness.SnapshotId, view.Scope.Digest, witness.ScopedDigest,
                string.Join(' ', view.Surfaces.Select(s => s.Id)),
                string.Join(' ', view.FactsForTests.Reads.Select(r => $"{Key(r.Key)}={(int)r.Status}/{r.SemanticSha256}")),
                string.Join(' ', view.Witness.Records.Select(r => r.Id + "@" + Key(r.Anchor))),
                string.Join(' ', view.Witness.KnownEmpty.Select(r => FormattableString.Invariant(
                    $"{r.SurfaceId}:{r.Slots.MinX},{r.Slots.MinZ},{r.Slots.MaxXExclusive},{r.Slots.MaxZExclusive}"))),
                string.Join(' ', view.Witness.Unavailable.Select(r => $"{r.What}@{Key(r.Key)}={(int)r.Status}")),
                grid ? Grid(view) : "-");
        }
        catch (MapDocumentException error) { return MapRootReference.Refused(error); }
    }

    static string Grid(MapScopedSurfaces view)
    {
        var membership = new MapSpaceMembership(view);
        var points = from z in new[] { 0, 4, 8 } from x in new[] { 0, 4, 8 } select new MapFramePoint(default, new(x, 1.5f, z));
        return string.Join(' ', points.Select(point =>
        {
            var answer = membership.Query(point);
            return FormattableString.Invariant($"{(int)answer.Status}/{answer.SpaceId}");
        }));
    }

    static string Key(MapPatchKey key) => FormattableString.Invariant($"{key.SurfaceId},{key.SlotX},{key.SlotZ}");
}
