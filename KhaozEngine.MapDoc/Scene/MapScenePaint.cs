using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

internal sealed class MapScenePaint
{
    const long FloorBytes = 96;
    sealed record Floor(MapSurfaceRef Ref, MapEffectiveTransform? Pose, string? Owner, bool HasPatches)
    {
        internal bool Retained { get; set; }
    }
    readonly record struct Patch(MapScenePaintBounds Bounds, object Original)
    {
        internal MapCellRect Cells => Original is MapSurfaceIndexEntry native ? native.Cells : MapSurfaceRanges.Rectangle((MapSurfacePatch)Original);
        internal MapPatchKey Key(string surface) => Original is MapSurfaceIndexEntry native ? native.Key : ((MapSurfacePatch)Original).Key with { SurfaceId = surface };
    }
    readonly record struct Row(Floor Painter, Floor Target, Patch[] Patches)
    {
        internal MapBox3 Envelope()
        {
            var envelope = Patches[0].Bounds.Box;
            foreach (var patch in Patches.AsSpan(1)) envelope = envelope.Union(patch.Bounds.Box);
            return envelope;
        }
    }
    readonly Dictionary<string, (Floor Floor, IReadOnlyList<MapSurfacePatch> Patches)> _generated = new(StringComparer.Ordinal);
    readonly Dictionary<MapSceneResourceKey, Row> _rows = new();
    bool _turned;

    internal void Add(string owner, MapPrefabSurfaceChild child, MapEffectiveTransform pose,
        IReadOnlyList<MapSurfacePatch>? original, MapSceneScan scan)
    {
        scan.ReserveWorkingBytes(FloorBytes);
        _generated.Add(child.Surface.Id, (new(child.Surface, pose, owner, child.Patches.Count != 0), original ?? []));
    }

    internal void Finish(IReadOnlyDictionary<string, MapSurfaceRef> native, IReadOnlyList<MapSurfaceIndexEntry> entries,
        ILookup<(MapPrefabChildKind Kind, string Id), MapStandaloneResourceTransform> poses, MapSceneScan scan)
    {
        var nativeFloors = new Dictionary<string, Floor>(StringComparer.Ordinal);
        long retainedFloors = 0;
        Floor Native(MapSurfaceRef surface)
        {
            if (!nativeFloors.TryGetValue(surface.Id, out var floor))
                nativeFloors.Add(surface.Id, floor = new(surface,
                    poses[(MapPrefabChildKind.Surface, surface.Id)].FirstOrDefault()?.Transform, null, true));
            return floor;
        }
        Floor? Target(Floor painter) => MapPaintSearch.TargetId(painter.Ref) is { } id
            ? native.TryGetValue(id, out var target) ? Native(target) : _generated.GetValueOrDefault(id).Floor
            : null;

        foreach (var entry in entries)
        {
            var surface = native[entry.Key.SurfaceId];
            if (surface.Role != MapSurfaceRole.PaintOverride) continue;
            var paint = Native(surface);
            if (Target(paint) is { } target)
            {
                scan.RetainBytes(56);
                Keep(target);
                AddRow(MapSceneAcquisition.PatchKey(entry.Key), paint, target, [Cover(entry.Cells, entry, paint, target)]);
            }
        }
        foreach (var (surface, data) in _generated)
        {
            if (data.Patches.Count == 0 || Target(data.Floor) is not { } target) continue;
            scan.RetainBytes(checked(56L * data.Patches.Count));
            Keep(data.Floor);
            Keep(target);
            AddRow(new("Surface", surface), data.Floor, target,
                data.Patches.Select(patch => Cover(MapSurfaceRanges.Rectangle(patch), patch, data.Floor, target)).ToArray());
        }
        long workingFloors = checked(FloorBytes * _generated.Count);
        _generated.Clear();
        _generated.TrimExcess();
        scan.ReleaseWorkingBytes(workingFloors);
        if (retainedFloors != 0) scan.RetainBytes(retainedFloors);

        void Keep(Floor floor)
        {
            if (floor.Owner is null || floor.Retained) return;
            floor.Retained = true;
            retainedFloors = checked(retainedFloors + FloorBytes);
        }

        static Patch Cover(MapCellRect cells, object payload, Floor painter, Floor target) => new(
            MapScenePaintBounds.Around(cells, painter.Ref, target.Ref, painter.Pose, target.Pose), payload);
    }

    void AddRow(MapSceneResourceKey key, Floor paint, Floor target, Patch[] patches)
    {
        _rows.Add(key, new(paint, target, patches));
        _turned |= MapScenePaintBounds.Turned(paint.Pose, target.Pose);
    }

    internal MapBox3? Envelope(MapSceneResourceKey key) => _rows.TryGetValue(key, out var row) ? row.Envelope() : null;

    internal MapEffectiveResolutionInput Bring(MapSceneData data, MapEffectiveResolutionInput input, MapSceneWindows windows,
        MapSurfaceScope scope, IReadOnlySet<string> owners, IReadOnlySet<string> native, MapSceneAdmission admission)
    {
        if (_rows.Count == 0) return input;

        HashSet<string>? heldFloors = null;
        SortedDictionary<MapPatchKey, (Row Row, MapSurfacePatch? Original)>? wanted = null;
        foreach (var window in windows.PaintRectangles)
        {
            var search = MapScenePaintBounds.Query(window, _turned);
            foreach (var key in data.Index.Query(search, out _, candidateBounds: Envelope))
            {
                var row = _rows[key];
                if (row.Painter.Owner is { } owner && owners.Contains(owner)) continue;
                if (row.Target.Owner is { } targetOwner
                    ? !row.Target.HasPatches || !owners.Contains(targetOwner)
                    : !(heldFloors ??= input.Surfaces.Patches.Keys.Select(k => k.SurfaceId).ToHashSet(StringComparer.Ordinal)).Contains(row.Target.Ref.Id))
                    continue;
                var cells = MapPaintSearch.Cells(window, row.Painter.Ref, row.Target.Ref, row.Painter.Pose, row.Target.Pose);
                foreach (var patch in row.Patches)
                {
                    if (!MapSceneSpatialIndex.Touches(search, patch.Bounds.Box) || !cells.Overlaps(patch.Cells)) continue;
                    var patchKey = patch.Key(row.Painter.Ref.Id);
                    if (input.Surfaces.Patches.ContainsKey(patchKey) || wanted?.ContainsKey(patchKey) == true) continue;
                    admission.BeforeResource(MapSceneAcquisition.PatchKey(patchKey));
                    admission.ReserveBytes(192);
                    (wanted ??= new()).Add(patchKey, (row, patch.Original as MapSurfacePatch));
                }
            }
        }
        if (wanted is null) return input;

        var extra = new MapSurfaceSet();
        var transforms = new Dictionary<string, MapStandaloneResourceTransform>(StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        IMapSurfaceAcquisitionSession? session = null;
        try
        {
            foreach (var (key, request) in wanted)
            {
                var row = request.Row;
                admission.BeforePaintTarget(row.Target.Ref.Id);
                Describe(row.Painter);
                var patch = request.Original;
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
                    patch.Key = key;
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

        void Describe(Floor floor)
        {
            string id = floor.Ref.Id;
            if (native.Contains(id) || !declared.Add(id)) return;
            admission.ReserveBytes(256);
            extra.Refs.Add(floor.Ref with { IndoorSpan = null });
            if (floor.Pose is { } pose)
                transforms.Add(id, new(MapPrefabChildKind.Surface, id, pose, floor.Ref.SemanticSha256!));
        }
    }
}
