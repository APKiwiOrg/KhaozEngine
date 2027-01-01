using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

internal sealed class MapScenePaint
{
    sealed record Surface(MapSurfaceRef Ref, MapEffectiveTransform? Pose, string? Owner,
        IReadOnlyList<MapSurfacePatch>? Generated, IReadOnlyList<MapSurfaceIndexEntry>? Native, bool HasPatches);
    readonly Dictionary<string, Surface> _surfaces = new(StringComparer.Ordinal);

    internal void Add(string owner, MapPrefabSurfaceChild child, MapEffectiveTransform pose, MapSceneScan scan)
    {
        var patches = MapPaintSearch.TargetId(child.Surface) is null ? null : child.Patches;
        scan.RetainBytes(checked(192L + (patches?.Sum(p => MapSceneAdmission.PatchBytes(p)) ?? 0)));
        _surfaces.Add(child.Surface.Id, new(child.Surface, pose, owner, patches, null, child.Patches.Count != 0));
    }

    internal MapEffectiveResolutionInput Bring(MapSceneData data, MapEffectiveResolutionInput input, MapSceneWindows windows,
        MapSurfaceScope scope, IReadOnlySet<string> owners, IReadOnlySet<string> native, MapSceneAdmission admission)
    {
        if (!scope.Roles.Contains(MapSurfaceRole.PaintOverride)) return input;

        HashSet<string>? heldFloors = null;
        SortedDictionary<MapPatchKey, (Surface Painter, Surface Target, MapSurfacePatch? Payload)>? wanted = null;
        foreach (var paint in data.NativeRefs.Values)
            if (paint.Role == MapSurfaceRole.PaintOverride && data.NativeBySurface.TryGetValue(paint.Id, out var entries))
                Search(Native(paint, entries));
        foreach (var paint in _surfaces.Values)
            if (paint.Generated is { Count: > 0 } && !owners.Contains(paint.Owner!)) Search(paint);
        if (wanted is null) return input;

        Surface Native(MapSurfaceRef surface, IReadOnlyList<MapSurfaceIndexEntry>? rows = null) => new(surface,
            data.NativePoseByKey.GetValueOrDefault((MapPrefabChildKind.Surface, surface.Id))?.Transform, null, null, rows, false);

        void Search(Surface paint)
        {
            if (MapPaintSearch.TargetId(paint.Ref) is not { } targetId) return;
            var target = data.NativeRefs.TryGetValue(targetId, out var targetRef) ? Native(targetRef) : _surfaces.GetValueOrDefault(targetId);
            if (target is null || (target.Owner is { } owner
                ? !target.HasPatches || !owners.Contains(owner)
                : !(heldFloors ??= input.Surfaces.Patches.Keys.Select(key => key.SurfaceId).ToHashSet(StringComparer.Ordinal)).Contains(targetId)))
                return;
            foreach (var window in windows.Rectangles)
            {
                var cells = MapPaintSearch.Cells(window, paint.Ref, target.Ref, paint.Pose, target.Pose);
                if (paint.Generated is { } generated)
                    foreach (var patch in generated)
                        if (cells.Overlaps(MapSurfaceRanges.Rectangle(patch))) Want(patch.Key, paint, target, patch);
                if (paint.Native is { } entries)
                    foreach (var entry in entries)
                        if (cells.Overlaps(entry.Cells)) Want(entry.Key, paint, target, null);
            }
        }
        var extra = new MapSurfaceSet();
        var transforms = new Dictionary<string, MapStandaloneResourceTransform>(StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        IMapSurfaceAcquisitionSession? session = null;
        try
        {
            foreach (var (key, row) in wanted)
            {
                admission.BeforePaintTarget(row.Target.Ref.Id);
                Describe(row.Painter);
                var patch = row.Payload;
                if (patch is null)
                {
                    if (session is null)
                    {
                        admission.BeforeScope(data.Surfaces);
                        session = ((IMapSurfaceAcquisitionSource)data.Surfaces).OpenAcquisition(scope with
                        {
                            SceneAdmission = admission,
                            DiscoverySurfaces = new HashSet<string>(StringComparer.Ordinal),
                            GroundAlone = true,
                        });
                        _ = session.FindPatches();
                    }
                    var read = session.ReadPatch(key);
                    patch = read.Patch ?? throw new MapSceneSourceException(read.Status switch
                    {
                        MapPatchStatus.Corrupt => MapSceneStatus.Corrupt,
                        MapPatchStatus.Missing => MapSceneStatus.Missing,
                        _ => MapSceneStatus.Incomplete,
                    }, $"Required paint patch is unavailable: {key}.");
                }
                else
                {
                    admission.ReserveBytes(MapSceneAdmission.PatchBytes(patch, forClone: true));
                    patch = patch.Clone();
                }
                patch.Records.Clear();
                patch.CornerDependencies.Clear();
                extra.Patches.Add(key, patch);
            }
        }
        finally { session?.Dispose(); }
        return input with
        {
            ScenePaint = extra,
            NativeResourceTransforms = (input.NativeResourceTransforms ?? []).Concat(transforms.Values)
                .DistinctBy(t => (t.Kind, t.OwnerId)).ToArray(),
        };

        void Want(MapPatchKey key, Surface paint, Surface target, MapSurfacePatch? payload)
        {
            if (input.Surfaces.Patches.ContainsKey(key) || wanted?.ContainsKey(key) == true) return;
            admission.BeforeResource(MapSceneAcquisition.PatchKey(key));
            admission.ReserveBytes(192);
            (wanted ??= new()).Add(key, (paint, target, payload));
        }

        void Describe(Surface row)
        {
            string id = row.Ref.Id;
            if (native.Contains(id) || row.Owner is { } owner && owners.Contains(owner) || !declared.Add(id)) return;
            admission.ReserveBytes(256);
            extra.Refs.Add(row.Ref with { IndoorSpan = null });
            if (row.Pose is { } pose)
                transforms.Add(id, new(MapPrefabChildKind.Surface, id, pose, row.Ref.SemanticSha256!));
        }
    }
}
