using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Source record and lattice identity for shared footprint polygons.</summary>
internal sealed class MapMembershipFootprintIdentity(MapMembershipFootprintIdentity.Inputs inputs, IReadOnlyList<int> slots)
{
    internal readonly record struct Inputs(string Generation, string Closure, string Record, string? RecordVersion,
        MapPatchKey Lattice, MapLatticeFrame Frame, MapEffectiveTransform? Pose);

    readonly Inputs _inputs = inputs;
    readonly int[] _slots = slots.ToArray();

    bool Matches(Inputs other, IReadOnlyList<int> slots)
    {
        if (_inputs != other || _slots.Length != slots.Count) return false;
        for (int i = 0; i < _slots.Length; i++) if (_slots[i] != slots[i]) return false;
        return true;
    }
    public override bool Equals(object? obj) => obj is MapMembershipFootprintIdentity other &&
        Matches(other._inputs, other._slots);
    public override int GetHashCode() => _inputs.GetHashCode();
    internal bool Matches(MapScopedScene scene, MapSpaceFootprint footprint) =>
        Matches(ReadInputs(scene, footprint), footprint.SlotCells);
    internal static MapMembershipFootprintIdentity Capture(MapScopedScene scene, MapSpaceFootprint footprint) =>
        new(ReadInputs(scene, footprint), footprint.SlotCells);

    static Inputs ReadInputs(MapScopedScene scene, MapSpaceFootprint footprint)
    {
        var view = scene.SurfaceView;
        string surface = footprint.Lattice.SurfaceId;
        return new(scene.Source.SourceGeneration, scene.Source.ClosureHash, footprint.Id,
            RecordVersion(view, footprint.Id), footprint.Lattice, MapMembershipPreparation.Surface(view, surface).Frame,
            Pose(view, surface));
    }
    static string? RecordVersion(MapScopedSurfaces view, string id)
    {
        foreach (var record in view.Witness.Records)
        {
            if (record.Id != id) continue;
            foreach (var patch in view.Witness.Present)
                if (patch.Key == record.Anchor) return patch.Value;
            break;
        }
        return null;
    }
    static MapEffectiveTransform? Pose(MapScopedSurfaces view, string id) => view.EffectiveContext is { } c &&
        c.TryGeometryTransform(MapPrefabChildKind.Surface, id, out var p) ? p : null;
}
