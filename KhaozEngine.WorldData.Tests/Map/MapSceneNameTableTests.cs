using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneNameTableTests
{
    const string Fixture = "scene-names.tsv";
    const int SmallStack = 512 * 1024;

    /// <summary>Whatever a map names, a window answers or refuses with a reason, in a stack that does not grow with the file.</summary>
    [Fact]
    public void Every_name_in_a_map_ends()
    {
        string map = MapScenesNames.MapText();
        string[] rows = [Answer("none", 0, map), .. MapScenesNames.Places.SelectMany(place => place.Cases.Prepend('P').Select(what => (place, what)))
            .AsParallel().AsOrdered().WithDegreeOfParallelism(6).Select(row => row.what == 'P' ? row.place.Row
                : Answer(row.place.Name, row.what - '0', MapScenesNames.Text(map, row.place, (NameCase)(row.what - '0'))))];
        string text = string.Join('\n', rows) + "\n";
        if (Environment.GetEnvironmentVariable("KE_MAP_SCENE_OUTPUT") is { } output) File.WriteAllText(Path.Combine(output, Fixture), text);
        else Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(Fixture)).ReplaceLineEndings("\n"), text);
    }

    static string Answer(string place, int of, string text)
    {
        string answer = "";
        var thread = new Thread(() => answer = Windows(text), SmallStack);
        thread.Start();
        thread.Join();
        return string.Join('\t', "A", place, of.ToString(CultureInfo.InvariantCulture), answer);
    }

    static string Windows(string text)
    {
        MapDocument document;
        try { document = MapDocumentFile.LoadText(text); }
        catch (MapDocumentException refused) { return $"{(int?)refused.Reason}"; }
        MapSceneScope[] scopes = [MapScenesNames.Beside, MapScenesNames.Over, MapScenesNames.Whole];
        using var stored = MapDocumentSource.FromDocument(document);
        MapSceneSourceResult captured = MapSceneSource.Capture(stored, MapScenesStorage.ReadAssets(Path.Combine(MapScenesStorage.Fixtures, MapScenesNames.Map), document));
        IMapSurfaceSource ground = MapDocumentSurfaceSource.Capture(document);
        return string.Join('\t', scopes.Select(scope => Ground(ground, scope)).Concat(captured.Source is { } scene
            ? scopes.Select(scope => Scene(scene.Acquire(scope))) : [$"{captured.Status};{Limit(captured.Capacity)}"]));
    }

    static string Ground(IMapSurfaceSource source, MapSceneScope scope)
    {
        MapScopedSurfaces view;
        try { view = MapScopedSurfaces.Acquire(source, scope.Surfaces, []); }
        catch (MapDocumentException refused) { return $"{(int?)refused.Reason}"; }
        return string.Join(';', view.Status, Limit(view.Capacity), Held(view),
            string.Join(',', view.Witness.Unavailable.Select(row => $"{row.What}@{row.Key.SurfaceId}/{row.Key.SlotX}/{row.Key.SlotZ}")));
    }

    static string Scene(MapScopedSceneResult result) => string.Join(';', result.Status, Limit(result.Capacity), result.Scene is { } scene ? Held(scene.SurfaceView) : "-",
        string.Join(',', result.Witness.Unavailable.Select(row => $"{row.Kind}@{row.Id}")));

    static string Held(MapScopedSurfaces view)
    {
        string names = string.Join('\n', view.Witness.Records.Select(record => record.Id).Order(StringComparer.Ordinal));
        return $"{view.Witness.Records.Count}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(names)))[..16]}:{view.Surfaces.Count}";
    }

    static string Limit(MapSceneCapacity? capacity) => capacity is null ? "-" : FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");
}
