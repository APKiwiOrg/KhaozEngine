using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapEffectiveAcquisitionTraceTests
{
    sealed record Scene(string Map, MapDocument Document, MapEffectiveContext Context);
    sealed record Window(string Context, bool Tiled, bool Composed, int[] Coordinates, int[] Limits, string Damage = "-");

    [Fact]
    public void Effective_windows_match_the_managed_acquisition()
    {
        var scenes = new Dictionary<string, Scene>(StringComparer.Ordinal);
        var directory = Directory.CreateTempSubdirectory("effective-acquisition-");
        try
        {
            foreach (string name in new[] { "cave", "river", "rooms", "shore", "stacked" })
            {
                string folder = Path.Combine(MapScenesStorage.Fixtures, name);
                var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
                var assets = MapScenesStorage.ReadAssets(folder, doc);
                var expanded = MapPrefabResolver.Expand(doc, assets);
                var context = ((IMapEffectiveSurfaceContext)expanded.SurfaceSource).EffectiveContext;
                scenes.Add(name, new(name, doc, context));
                var native = MapSurfaceSessionFolder.Snapshot(Path.Combine(folder, "tiled"));
                MapSurfaceSessionFolder.Restore(Path.Combine(directory.FullName, name), native);
            }
            for (int seed = 0; seed < 4; seed++)
                MakeTurnedScene(scenes, seed);
            MakeCollapsedScene(scenes);
            MakeIncidentScene(scenes);
            MakeGroundScenes(scenes);
            MakeCaveOfTwoPasses(scenes);
            MakeLineScenes(scenes);
            Contexts(scenes);
            Write("effective-windows.tsv", Directed(), scenes, directory.FullName);
            Write("effective-window-seeds.tsv", Seeded(), scenes, directory.FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    static void MakeTurnedScene(Dictionary<string, Scene> scenes, int seed)
    {
        var source = scenes["stacked"];
        var transforms = new Dictionary<string, MapEffectiveTransform>(source.Context.Transforms, StringComparer.Ordinal);
        var refs = source.Document.Surfaces.Refs;
        for (int index = 0; index < refs.Count; index++)
        {
            int group = index % (2 + seed % 2);
            transforms[MapEffectiveContext.Key(MapPrefabChildKind.Surface, refs[index].Id)] =
                new(4 + group, 0.25 * group, -(group + seed), 0.25 * group + 0.03125 * seed, 0.5 + group * 0.25);
        }
        string context = "turned-" + seed.ToString(CultureInfo.InvariantCulture);
        string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(context)));
        scenes.Add(context, new(source.Map, source.Document, new MapEffectiveContext(source.Context.Surfaces, transforms, digest, source.Context.Storeys)));
    }

    static IEnumerable<Window> Directed()
    {
        foreach (string map in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            yield return new(map, false, false, [-8, -8, 17, 16], [256, 32, 128, 8]);
            yield return new(map, false, true, [0, -3, 12, 8], [256, 32, 128, 8]);
            yield return new(map, true, true, [0, -3, 12, 8], [256, 32, 128, 8]);
            yield return new(map, true, true, [2, 2, 2, 2], [256, 32, 128, 8]);
        }
        for (int seed = 0; seed < 4; seed++)
        {
            string id = "turned-" + seed.ToString(CultureInfo.InvariantCulture);
            foreach (int pages in new[] { 0, 1, 2, 32 })
                yield return new(id, true, true, [0, -4, 12, 8], [256, pages, 128, 8]);
            yield return new(id, true, true, [0, -4, 12, 8], [3, 32, 0, 0]);
            yield return new(id, false, true, [0, -4, 12, 8], [256, 32, 0, 0]);
        }
        yield return new("collapsed", false, false, [-4, -4, 4, 4], [256, 32, 128, 8]);
        yield return new("ground", false, false, [0, 0, 1, 1], [256, 32, 128, 8]);
        yield return new("ground", false, false, [0, 0, 1, 3], [256, 32, 128, 8]);
        yield return new("ground", false, false, [400, 0, 401, 1], [256, 32, 128, 8]);
        yield return new("ground", false, false, [0, 0, 1, 1], [256, 32, 128, 0]);
        yield return new("ground", false, false, [0, 0, 1, 1], [4, 32, 128, 8]);
        yield return new("ground-torn", false, false, [0, 0, 1, 1], [256, 32, 128, 8]);
        yield return new("ground-torn", false, false, [1281, 0, 1282, 1], [256, 32, 128, 8]);
        yield return new("ground-turned", false, false, [11, 20, 13, 22], [256, 32, 128, 8]);
        yield return new("ground-turned", false, false, [11, 20, 13, 26], [256, 32, 128, 8]);
        foreach (int pages in new[] { 3, 4, 7, 8 }) yield return new("cave-of-two-passes", false, false, [0, 0, 1, 1], [256, pages, 128, 8]);
        yield return new("incidence", true, true, [64, 0, 65, 1], [256, 32, 128, 8]);
        for (int patches = 1; patches <= 10; patches++)
            yield return new("incidence", true, true, [64, 0, 65, 1], [patches, 32, 128, 8]);
        foreach (LineWay way in Enum.GetValues<LineWay>())
            yield return new(Way + way, false, true, [512, -1, 513, 0], [256, 32, 128, 8]);
        foreach (string damage in new[] { "md0", "bi0~18", "mp0" })
            yield return new("turned-2", true, true, [0, -4, 12, 8], [256, 32, 128, 8], damage);
    }

    static IEnumerable<Window> Seeded()
    {
        for (int seed = 0; seed < 60; seed++)
        {
            var random = new MapGroundRandom(0x656666656374UL, seed);
            int x = random.Below(23) - 10, z = random.Below(17) - 9;
            yield return new("turned-" + (seed % 4).ToString(CultureInfo.InvariantCulture), seed % 5 != 0, seed % 7 != 0,
                [x, z, x + random.Below(15), z + random.Below(15)],
                [seed % 3 == 0 ? random.Below(17) : 256, seed % 4 == 0 ? random.Below(5) : 32,
                 seed % 4 == 0 ? random.Below(8) : 128, seed % 6 == 0 ? random.Below(3) : 8],
                seed % 8 == 3 ? "md0 bi0~18 mp0" : seed % 8 == 6 ? "bi0~18 mp0" : "-");
        }
    }

    static void Contexts(Dictionary<string, Scene> scenes)
    {
        var text = new StringBuilder();
        var options = MapDocumentFile.CreateCompactOptions(MapDocRegistry.CreateDefault());
        foreach (var (id, scene) in scenes)
        {
            var context = scene.Context;
            var carrier = new MapDocument { Id = "effective-trace", Surfaces = context.Surfaces };
            string poses = string.Join(';', context.Transforms.OrderBy(key => key.Key, StringComparer.Ordinal)
                .Where(row => row.Key.StartsWith("Surface:", StringComparison.Ordinal) || row.Key.StartsWith("Record:", StringComparison.Ordinal))
                .Select(row => Text(row.Key) + "," + Pose(row.Value)));
            string storeys = string.Join(';', context.Storeys.Select(row =>
                FormattableString.Invariant($"{Text(row.Id)},{Text(row.InstanceId)},{row.PayloadVersion}")).DefaultIfEmpty("-"));
            Row(text, id, scene.Map, context.Digest, JsonSerializer.Serialize(carrier, options),
                poses.Length == 0 ? "-" : poses, storeys);
        }
        Compare("effective-contexts.tsv", text);
    }

    static void Write(string file, IEnumerable<Window> windows, Dictionary<string, Scene> scenes, string work)
    {
        var text = new StringBuilder();
        foreach (var window in windows)
        {
            var scene = scenes[window.Context];
            var scope = Scope(window);
            string folder = Path.Combine(work, scene.Map);
            var original = window.Damage != "-" ? MapSurfaceSessionFolder.Snapshot(folder) : null;
            try
            {
                if (original is not null)
                    MapSurfaceSessionFolder.Damage(folder, window.Damage);
                string answer;
                try
                {
                    IMapSurfaceSource source = window.Composed
                        ? new MapComposedSurfaceSource(scene.Context, window.Tiled ? MapStoredSurfaceSource.Open(folder)
                            : MapDocumentSurfaceSource.Capture(scene.Document))
                        : new MapEffectiveSurfaceSource(scene.Context);
                    answer = Answer(source, scope, scene.Context);
                }
                catch (MapDocumentException error) { answer = MapRootReference.Refused(error); }
                Row(text, window.Context, window.Tiled ? "1" : "0", window.Composed ? "1" : "0", window.Damage,
                    string.Join(',', window.Coordinates), string.Join(',', window.Limits), answer);
            }
            finally
            {
                if (original is not null)
                    MapSurfaceSessionFolder.Restore(folder, original);
            }
        }
        Compare(file, text);
    }

    static MapSurfaceScope Scope(Window window) =>
        new(WorldFrame.Origin, new(window.Coordinates[0], window.Coordinates[1]),
            new(window.Coordinates[2], window.Coordinates[3]), -12, 24,
            window.Context is "incidence" or "cave-of-two-passes" || window.Context.StartsWith(Way, StringComparison.Ordinal) ? [MapSurfaceRole.SupportFloor] : Enum.GetValues<MapSurfaceRole>(), null,
            new(MaxCandidatePatches: window.Limits[0], MaxPageReads: window.Limits[1],
                MaxRecordReads: window.Limits[2], MaxRecordDepth: window.Limits[3]));

    static string Answer(IMapSurfaceSource source, MapSurfaceScope scope, MapEffectiveContext context)
    {
        try
        {
            var view = MapScopedSurfaces.Acquire(source, scope, [context.Digest]);
            var witness = view.ReadWitness;
            return string.Join('|', (int)view.Status, view.PagesRead, view.RecordReads,
                view.Capacity is { } c ? FormattableString.Invariant($"{c.LimitName},{c.Requested},{c.Allowance}") : "-",
                witness.SnapshotId, view.Scope.Digest, witness.ScopedDigest, witness.QueryPolicyVersion,
                string.Join(' ', view.Surfaces.Select(s => Surface(s, context))),
                string.Join(' ', view.FactsForTests.Reads.Select(r => $"{Key(r.Key)}={(int)r.Status}/{r.SemanticSha256}")),
                string.Join(' ', view.Witness.Records.Select(r => Text(r.Id) + "@" + Key(r.Anchor) + "/" +
                    PoseFor(context, MapPrefabChildKind.Record, r.Id))),
                string.Join(' ', view.Witness.KnownEmpty.Select(r => FormattableString.Invariant(
                    $"{Text(r.SurfaceId)}:{r.Slots.MinX},{r.Slots.MinZ},{r.Slots.MaxXExclusive},{r.Slots.MaxZExclusive}"))),
                string.Join(' ', view.Witness.Unavailable.Select(r => $"{Text(r.What)}@{Key(r.Key)}={(int)r.Status}")),
                view.Status == MapAcquireStatus.Complete ? Grid(view, scope) : "-");
        }
        catch (MapDocumentException error) { return MapRootReference.Refused(error); }
    }

    static string Surface(MapSurfaceRef row, MapEffectiveContext context)
    {
        var frame = row.Frame;
        string indoor = row.IndoorSpan is { } span
            ? FormattableString.Invariant($"{Text(span.Id)},{Text(span.ParentSpace.Id)},{Key(span.ParentSpace.Anchor)},{span.LowerOffsetUnits},{span.UpperOffsetUnits},{string.Join(',', span.DomainTags.Select(Text))}") : "-";
        return FormattableString.Invariant($"{Text(row.Id)}:{frame.CellUnitMetres.Numerator},{frame.CellUnitMetres.Denominator},{frame.HeightUnitMetres.Numerator},{frame.HeightUnitMetres.Denominator},{(int)frame.RowDirection},{(int)frame.Datum},{(int)row.Role},{(int)row.PresencePolicy},{row.PaintPriority}:{Text(row.PaintTargetSurfaceId)}:{row.SemanticSha256}:{indoor}:{PoseFor(context, MapPrefabChildKind.Surface, row.Id)}");
    }

    static string Grid(MapScopedSurfaces view, MapSurfaceScope scope)
    {
        var membership = new MapSpaceMembership(view);
        Vector2 mid = (scope.LocalMin + scope.LocalMax) * 0.5f;
        var points = new[] { scope.LocalMin, mid, scope.LocalMax };
        return string.Join(' ', points.Select(p =>
        {
            var result = membership.Query(new MapFramePoint(scope.Frame, new(p.X, 1.5f, p.Y)));
            return FormattableString.Invariant($"{(int)result.Status}/{Text(result.SpaceId)}");
        }));
    }

    static string Key(MapPatchKey key) => FormattableString.Invariant($"{Text(key.SurfaceId)},{key.SlotX},{key.SlotZ}");
    static string Text(string? value) => value is null ? "-" : Convert.ToHexStringLower(Encoding.UTF8.GetBytes(value));
    static string PoseFor(MapEffectiveContext context, MapPrefabChildKind kind, string id) =>
        context.Transforms.TryGetValue(MapEffectiveContext.Key(kind, id), out var pose) ? Pose(pose) : "-";
    static string Pose(MapEffectiveTransform pose) =>
        string.Join(',', new[] { pose.X, pose.Y, pose.Z, pose.YawRadians, pose.Scale }.Select(value =>
            BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture)));
    static void Row(StringBuilder text, params string[] fields) => text.AppendJoin('\t', fields).Append('\n');
    static void Compare(string file, StringBuilder text)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_EFFECTIVE_ACQUISITION_OUTPUT") is { } destination)
            File.WriteAllText(Path.Combine(destination, file), text.ToString());
        else
            Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(file)).ReplaceLineEndings("\n"), text.ToString());
    }
}
