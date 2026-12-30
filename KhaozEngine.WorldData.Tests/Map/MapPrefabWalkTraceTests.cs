using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabWalkTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Typed_reference_paths_and_scoped_annotations_match_the_managed_walker()
    {
        var scenes = MapPrefabWalkCases.Directed(Fixture).ToArray();
        Compare("prefab-walk.tsv", scenes);
        Compare("prefab-walk-seeds.tsv", MapPrefabWalkCases.Seeded(scenes));
    }

    static void Compare(string file, IEnumerable<(string Name, string Mode, string Input)> scenes)
    {
        var trace = new StringBuilder();
        foreach (var (name, mode, input) in scenes)
        {
            string answer = Answer(input, mode);
            trace.Append(name).Append('\t').Append(mode).Append('\t').Append(input).Append('\t').Append(answer.Length == 0 ? "-" : answer).Append('\n');
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_WALK_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, file), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, file)).ReplaceLineEndings("\n"), trace.ToString());
    }

    static string Key(MapPatchKey? key) => key is { } k
        ? FormattableString.Invariant($"{k.SurfaceId}~{k.SlotX}~{k.SlotZ}") : "-";

    static string Answer(string input, string mode)
    {
        try
        {
            if (mode != "child") return Support(input, mode == "duplicate");
            MapPrefabChild child = MapPrefabJson.ReadChild(input);
            var (_, occurrences) = MapPrefabReferenceWalker.Child(child, MapPrefabReferenceMap.Identity);
            return string.Join('|', occurrences.Select(Row).Concat(MapPrefabReferences.Annotations(child)
                .Select(reference => $"annotation~{reference.Scope}~{reference.Kind}~{reference.Id}")));
        }
        catch (MapDocumentException ex)
        {
            return MapRootReference.Refused(ex);
        }
    }

    static string Row(MapPrefabOccurrence value) =>
        $"{value.Path}~{value.Kind}~{value.Id}~{(int)value.Role}~{(value.Space ? '1' : '0')}~{value.Scope?.ToString() ?? "-"}~{value.Record?.Id ?? "-"}~{Key(value.Patch)}";

    static string Support(string input, bool duplicate)
    {
        using var json = JsonDocument.Parse(input);
        var surfaces = new MapSurfaceSet();
        string? collisionTarget = null;
        foreach (var item in json.RootElement.EnumerateArray())
        {
            var child = (MapPrefabSurfaceChild)MapPrefabJson.ReadChild(item.GetRawText());
            surfaces.Refs.Add(child.Surface);
            foreach (var patch in child.Patches)
            {
                if (duplicate && surfaces.Patches.ContainsKey(patch.Key))
                {
                    collisionTarget = patch.Key.SurfaceId;
                    patch.Key = patch.Key with { SurfaceId = "duplicate-input-key" };
                }
                surfaces.Patches.Add(patch.Key, patch);
            }
        }
        var space = new MapRecordRef("support-space", new MapPatchKey("support-floor", -2, 3));
        MapPrefabReferenceMap map = collisionTarget is { } target ? new CollidingMap(target) : MapPrefabReferenceMap.Identity;
        return string.Join('|', MapPrefabReferenceWalker.Resource(new MapSupportResource(1, surfaces, space, []), map).Occurrences.Select(Row));
    }

    sealed class CollidingMap(string target) : MapPrefabReferenceMap
    {
        internal override (string Id, MapPrefabReferenceScope? Scope) Text(string path, MapPrefabChildKind kind, string id, bool space) =>
            (id == "duplicate-input-key" ? target : id, null);
    }
}
