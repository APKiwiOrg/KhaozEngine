using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabRemapTraceTests
{
    const string Placement = "owner/北";
    const string Resource = "stone";
    static readonly MapRecordRef Parent = new("outside", new("world-floor", -46, 107));

    [Fact]
    public void Prefab_world_remap_and_support_split_match_the_native_trace()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var cases = MapPrefabWalkCases.Directed(fixture).Where(c => c.Mode == "child" && c.Name != "unknown-record-type").ToArray();
        var output = new StringBuilder();
        foreach (var (name, _, input) in cases)
            Remap(output, "directed", name, input);
        string parent = cases.Single(c => c.Name == "rich-surface").Input;
        foreach (string mode in new[] { "missing-slot", "missing-parent", "missing-binding", "blank-binding" })
            Remap(output, "directed", mode, parent, mode);
        foreach (string mode in new[] { "slots-match", "slots-missing-patch", "slots-pose", "slots-deferred", "slots-anchor" })
            ValidateSlots(output, mode);
        RemapAsset(output);
        foreach (int seed in new[] { 3, 17, 68 })
            Split(output, seed);
        foreach (var (name, _, input) in MapPrefabWalkCases.Seeded(cases))
            Remap(output, "seeds", name, input);
        if (Environment.GetEnvironmentVariable("KE_MAP_REMAP_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, "prefab-remap.tsv"), output.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(fixture, "prefab-remap.tsv")).ReplaceLineEndings("\n"), output.ToString());
    }

    static void Remap(StringBuilder output, string group, string name, string input, string mode = "remap")
    {
        MapPrefabChild child;
        try { child = MapPrefabJson.ReadChild(input); }
        catch (MapDocumentException error) when (error.Reason == MapDocumentRefusal.OperationKindUnsupported) { return; }
        var (_, occurrences) = MapPrefabReferenceWalker.Child(child, MapPrefabReferenceMap.Identity);
        var slots = MapPrefabReferences.Slots(occurrences, MapPrefabReferenceScope.Local)
            .Select(slot => slot.Target.Id == "other" ? slot with { Target = slot.Target with { Scope = MapPrefabReferenceScope.World } } : slot)
            .ToList();
        if (mode == "missing-slot")
            slots.Remove(slots.Single(s => s.Path == "/surface/paintTargetSurfaceId"));
        child = child with { References = slots };
        var keys = slots.Where(s => s.Target.Scope == MapPrefabReferenceScope.Local && s.Target.Id != "$parent")
            .Select(s => new MapPrefabChildKey(s.Target.Kind, s.Target.Id))
            .Concat(MapPrefabReferences.Annotations(child).Where(a => a.Scope == MapPrefabReferenceScope.Local)
                .Select(a => new MapPrefabChildKey(a.Kind, a.Id)))
            .Append(child.Key).Distinct().OrderBy(k => k.Kind).ThenByDescending(k => k.Key, StringComparer.Ordinal).ToArray();
        var bindings = keys.Select((key, i) => (key, id: FormattableString.Invariant($"world/{i:D2}/{key.Kind}/{key.Key}")))
            .ToDictionary(e => e.key, e => e.id);
        var target = new MapPrefabChildKey(MapPrefabChildKind.Surface, "z-target");
        if (mode == "missing-binding")
            bindings.Remove(target);
        if (mode == "blank-binding")
            bindings[target] = "   ";
        string rows = string.Join('|', bindings.Select(b => $"{b.Key.Kind}~{b.Key.Key}~{b.Value}"));
        Append(output, group, name, mode, Encoding.UTF8.GetString(MapPrefabJson.Bytes(child)), rows,
            () => [MapPrefabReferences.RemapChild(child, bindings, mode == "missing-parent" ? null : Parent)]);
    }

    static void RemapAsset(StringBuilder output)
    {
        var bytes = MapPayloadTraceTests.Prefab(73, "asset");
        var asset = MapPrefabFile.Read(bytes, "asset");
        var references = asset.Children.SelectMany(child => child.References.Select(slot => slot.Target)
            .Concat(MapPrefabReferences.Annotations(child)))
            .Concat(asset.Roofs)
            .Concat(asset.MaterializedAttachments.SelectMany(a => a.Children.Select(c => c.Child).Prepend(a.Placement)));
        var bindings = references.Where(r => r.Scope == MapPrefabReferenceScope.Local && r.Id != "$parent")
            .Select(r => new MapPrefabChildKey(r.Kind, r.Id)).Concat(asset.Children.Select(c => c.Key)).Distinct()
            .ToDictionary(key => key, key => $"world/{key.Kind}/{key.Key}");
        string rows = string.Join('|', bindings.Select(b => $"{b.Key.Kind}~{b.Key.Key}~{b.Value}"));
        AppendRows(output, "directed", "asset", "asset", Encoding.UTF8.GetString(bytes), rows, () =>
        {
            var mapped = MapPrefabReferences.Remap(asset, bindings, Parent);
            return mapped.Children.Select(c => Convert.ToHexStringLower(MapPrefabJson.Bytes(c)))
                .Concat(mapped.Roofs.Select(r => $"roof~{Annotation(r)}"))
                .Concat(mapped.MaterializedAttachments.SelectMany(a =>
                    a.Children.Select(c => $"capture~{Annotation(c.Child)}~{c.SourceDigest}")
                    .Prepend($"attachment~{Annotation(a.Placement)}~{a.ResourceId}~{a.ResourceSha256}")));
        });
    }

    static string Annotation(MapPrefabReference value) => $"{value.Scope}~{value.Kind}~{value.Id}";

    static readonly MapPatchKey Floor = new("floor", 1, -1);
    static readonly MapPatchKey Alias = new("floor", -5, 9);
    static readonly MapTransform Pose = new(new(1, -2, 3), 0.5f, 2);

    static void ValidateSlots(StringBuilder output, string mode)
    {
        var record = new MapSpaceDoc("room", MapSpaceKind.Room, new("$parent", new("$parent", 0, 0)),
            new("target", Alias), [], [], [], []);
        MapPrefabChild child = new MapPrefabRecordChild(new(MapPrefabChildKind.Record, "room"), record, Floor);
        var (_, occurrences) = MapPrefabReferenceWalker.Child(child, MapPrefabReferenceMap.Identity);
        child = child with { References = MapPrefabReferences.Slots(occurrences, MapPrefabReferenceScope.Local) };
        AppendRows(output, "directed", mode, mode, Encoding.UTF8.GetString(MapPrefabJson.Bytes(child)), "-", () =>
        {
            MapPrefabReferences.RequireSlots(child.References, occurrences, new Targets(mode), Pose,
                "child", child.Key, "resource");
            return ["ok"];
        });
    }

    sealed class Targets(string mode) : IMapPrefabTargets
    {
        public bool Has(MapPrefabChildKind kind, string id) =>
            kind == MapPrefabChildKind.Record && id == "target" || kind == MapPrefabChildKind.Surface && id == "floor";

        public bool HasPatch(MapPatchKey key) => key == Floor || key == Alias && mode != "slots-missing-patch";
        public bool Deferred(MapPrefabChildKind kind, string id) => mode == "slots-deferred";
        public MapPatchKey? Anchor(string recordId) => mode is "slots-anchor" or "slots-deferred" ? Floor : Alias;
        public MapTransform? Pose(MapPrefabChildKind kind, string id) =>
            kind == MapPrefabChildKind.Record && mode == "slots-pose" ? MapPrefabRemapTraceTests.Pose with { Position = Vector3.Zero } : MapPrefabRemapTraceTests.Pose;
    }

    static void Split(StringBuilder output, int seed)
    {
        var resource = MapSupportResourceFile.Read(MapPayloadTraceTests.Support(seed), Resource);
        var floor = resource.Surfaces.Patches.Values.First();
        floor.Records.Add(new MapSpaceDoc("target", MapSpaceKind.Room, null, null, [], [], [], []));
        var containing = resource.Surfaces.Patches.Values.Single(p => p.Records.Any(r => r.Id == "room"));
        containing.CornerDependencies.Add(new(0, 0,
            new(new($"{Placement}/{Resource}/outside", 0, 0), MapLatticeAddress.Corner(0, 0))));
        var original = (MapSpaceDoc)containing.Records.Single(r => r.Id == "room");
        var goal = new MapRecordRef("target", floor.Key);
        var sameText = new MapRecordRef($"{Placement}/{Resource}/target", floor.Key with
        {
            SurfaceId = $"{Placement}/{Resource}/{floor.Key.SurfaceId}",
        });
        containing.Records.Clear();
        containing.Records.Add(original with
        {
            Parent = new("$parent", new("$parent", 0, 0)),
            Links = [goal, sameText],
        });
        var (_, occurrences) = MapPrefabReferenceWalker.Resource(resource, MapPrefabReferenceMap.Identity);
        resource = resource with
        {
            References = MapPrefabReferences.Slots(occurrences.Select(o => o with
            {
                Scope = o.Id.StartsWith(Placement, StringComparison.Ordinal) ? MapPrefabReferenceScope.World : MapPrefabReferenceScope.Local,
            })),
        };
        var bytes = MapSupportResourceFile.Write(resource);
        Append(output, "directed", FormattableString.Invariant($"split-{seed}"), "split", Encoding.UTF8.GetString(bytes), "-",
            () => MapEffectiveSupport.Children(Placement, Resource, resource));
    }

    static string Key(MapPatchKey? key) => key is { } value
        ? FormattableString.Invariant($"{value.SurfaceId},{value.SlotX},{value.SlotZ}") : "-";

    static void Append(StringBuilder output, string group, string name, string mode, string input, string bindings,
        Func<IEnumerable<MapPrefabChild>> work) =>
        AppendRows(output, group, name, mode, input, bindings, () =>
            work().Select(c => Convert.ToHexStringLower(MapPrefabJson.Bytes(c))));

    static void AppendRows(StringBuilder output, string group, string name, string mode, string input, string bindings,
        Func<IEnumerable<string>> work)
    {
        string answer;
        try { answer = string.Join('|', work()); }
        catch (MapDocumentException error)
        {
            answer = string.Join('~', "refused", ((int)error.Reason!.Value).ToString(CultureInfo.InvariantCulture),
                error.FieldPath ?? "-", error.Child?.Kind.ToString() ?? "-", error.Child?.Key ?? "-", error.ChildKind?.ToString() ?? "-",
                error.EntityId ?? "-", error.ReferencePath ?? "-", error.RecordId ?? "-", error.WorldId ?? "-", error.SubjectKind ?? "-",
                Key(error.Patch), error.ExpectedChildKind?.ToString() ?? "-", error.ReferenceScope?.ToString() ?? "-",
                Key(error.ActualAnchor), error.ResourceId ?? "-");
        }
        output.AppendJoin('\t', group, name, mode, input, bindings, answer).Append('\n');
    }
}
