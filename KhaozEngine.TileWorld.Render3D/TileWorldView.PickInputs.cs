using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld.Render3D;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    readonly PickInputs _pickInputs = new();

    sealed class PickInputs
    {
        readonly Dictionary<int, PlaneInputs> _planes = new();
        readonly List<khaoz_tiles_pick_text_range> _archetypes = new();
        readonly List<ushort> _units = new();
        bool _archetypesStale = true;
        bool _cutStale = true;
        TileNativePicker.Cut _cut;
        InteriorCutFrame _frame;
        ulong _regionRevision = 1;
        WaterLook? _sceneDepthLook;
        float _waterPadding;

        internal void MarkRegionsStale() => _regionRevision++;

        internal void MarkArchetypesStale() => _archetypesStale = true;
        internal void MarkCutStale() => _cutStale = true;

        internal TileNativePicker.Cut Cut(TileWorldView owner)
        {
            InteriorCutFrame frame = owner._scene.InteriorCutFrame;
            if (_cutStale || frame != _frame)
            {
                _frame = frame;
                _cut = TileNativePicker.Cut.Of(owner.AppliedInteriorCut, frame);
                _cutStale = false;
            }
            return _cut;
        }

        internal PlaneInputs ForPlane(TileWorldView owner, int plane, bool withWater)
        {
            if (owner.GroundSurfaceRequested && !_waterPadding.Equals(owner._look.Padding))
            {
                _waterPadding = owner._look.Padding;
                MarkRegionsStale();
            }
            else if (!owner.GroundSurfaceRequested && !ReferenceEquals(owner._options.WaterLook, _sceneDepthLook))
            {
                _sceneDepthLook = owner._options.WaterLook;
                MarkRegionsStale();
            }
            if (!_planes.TryGetValue(plane, out PlaneInputs? cached))
                _planes.Add(plane, cached = new PlaneInputs());
            if (cached.RegionRevision != _regionRevision || (withWater && !cached.HasWater))
                cached.Refill(owner, plane, withWater, _regionRevision);
            return cached;
        }

        internal ReadOnlySpan<khaoz_tiles_pick_text_range> Archetypes(TileWorldView owner)
        {
            if (_archetypesStale)
            {
                _archetypes.Clear();
                _units.Clear();
                foreach (string id in owner.CutArchetypeIds)
                {
                    _archetypes.Add(new khaoz_tiles_pick_text_range
                    {
                        first_unit = (uint)_units.Count,
                        unit_count = (uint)id.Length,
                    });
                    foreach (char unit in id)
                        _units.Add(unit);
                }
                _archetypesStale = false;
            }
            return CollectionsMarshal.AsSpan(_archetypes);
        }

        internal ReadOnlySpan<ushort> Units => CollectionsMarshal.AsSpan(_units);
    }

    sealed class PlaneInputs
    {
        readonly List<khaoz_tiles_pick_region> _regions = new();
        readonly List<khaoz_tiles_pick_water> _water = new();

        internal ulong RegionRevision { get; private set; }
        internal bool HasWater { get; private set; }
        internal ReadOnlySpan<khaoz_tiles_pick_region> Regions => CollectionsMarshal.AsSpan(_regions);
        internal ReadOnlySpan<khaoz_tiles_pick_water> Water => CollectionsMarshal.AsSpan(_water);

        internal void Refill(TileWorldView owner, int plane, bool withWater, ulong revision)
        {
            _regions.Clear();
            _water.Clear();
            foreach (var (key, handles) in owner._loaded)
            {
                if (handles.Residency != TileRegionResidencyState.Gameplay) continue;
                var prepared = withWater ? owner.PreparedWaterOf(key, plane) : Array.Empty<WaterPlane>();
                _regions.Add(new khaoz_tiles_pick_region
                {
                    key = new() { rx = key.Rx, rz = key.Rz },
                    first_water = (uint)_water.Count,
                    water_count = (uint)prepared.Count,
                    has_ground_mesh = handles.Meshes[plane] is null ? 0u : 1u,
                });
                for (int i = 0; i < prepared.Count; i++)
                {
                    WaterPlane item = prepared[i];
                    _water.Add(new khaoz_tiles_pick_water
                    {
                        center_x = item.CenterX, center_z = item.CenterZ, surface_y = item.SurfaceY,
                        half_extent_x = item.HalfExtentX, half_extent_z = item.HalfExtentZ,
                    });
                }
            }
            _regions.Sort(static (a, b) =>
            {
                int axis = a.key.rx.CompareTo(b.key.rx);
                return axis != 0 ? axis : a.key.rz.CompareTo(b.key.rz);
            });
            HasWater = withWater;
            RegionRevision = revision;
        }
    }

    TileNativePicker.Scene PickScene(int plane, bool withWater)
    {
        PlaneInputs? cached = (uint)plane < (uint)_planes ? _pickInputs.ForPlane(this, plane, withWater) : null;
        ReadOnlySpan<khaoz_tiles_pick_region> regions = cached is null ? default : cached.Regions;
        ReadOnlySpan<khaoz_tiles_pick_water> water = cached is null || !withWater ? default : cached.Water;
        return new(regions, water, _pickInputs.Cut(this),
            _pickInputs.Archetypes(this), _pickInputs.Units, gameplay: true);
    }
}
