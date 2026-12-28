using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Terrain;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Where a pose first leaves the range that it can hold.</summary>
internal enum MapPlantFreeze { None, Grid, Halo, Shared }

internal enum MapPlantGroundTheme { Plain, Legacy, Paint, Layered, Limits, Spaces, Budget }

/// <summary>One chunk with its floors, as the native driver makes it from the same seed.</summary>
internal sealed class MapPlantGroundCase
{
    private static readonly string[] FloorNames = ["floor", "a-floor", "z-floor"];
    private static readonly string[] PaintNames = ["paint-b", "paint-a"];
    private static readonly (int Top, int Bottom)[] CellUnits = [(1, 1), (1, 2), (3, 2), (2, 1), (1, 1)];
    private static readonly (int Top, int Bottom)[] HeightUnits = [(1, 100), (1, 8), (1, 50)];
    private static readonly string[] SpaceFaults =
    [
        "", "floor-hole", "equal-floor", "missing-space", "alias-chain", "competing", "seam-tie", "independent-tie",
        "parent-cycle", "broken-parent", "child-cave", "nested-room", "concave-room", "room-hole", "self-cross-room",
        "wrong-parent", "present-opening", "portal-over-face-miss", "chain-mid", "chain-height", "chain-top-height",
        "chain-edge-unsourced", "chain-authored-sourced", "short-band", "prism-precision", "null-instance",
        "missing-storey", "pair-capacity",
    ];
    private static readonly string[] SpaceBindings = ["floor", "a-cave", "b-alias", "c-outside", "d-room", "floor"];

    private readonly MapSurfaceSet _set = new();
    private readonly List<MapPatchKey> _missing = [];
    private readonly Dictionary<string, List<MapPaintRegion>> _regions = [];
    private MapGroundRandom _dice;
    private readonly MapPlantGroundTheme _theme;
    private long _slotX, _slotZ;
    private int _column, _row, _across, _acrossSide;

    private float _originX, _originZ, _cellSize, _spacing, _boundary, _edgeFade;
    private int _width, _depth, _seed;
    private bool _excludeIndoors, _effective;
    private string _bound = "";
    private readonly List<MapFoliageChunk> _chunks = [];
    private readonly List<MapFoliageMaterial> _materials = [];
    private readonly List<ushort> _allowed = [];

    internal MapFoliageLimits Limits { get; private set; } = new();
    internal MapFoliageLayer Layer { get; private set; } = null!;
    internal MapScopedSurfaces View { get; private set; } = null!;
    internal IReadOnlyList<MapSurfaceRef> Declared => _theme >= MapPlantGroundTheme.Spaces ? View.Surfaces : _set.Refs;
    internal Dictionary<string, MapPaintRegionSet> Paint { get; } = new(StringComparer.Ordinal);

    private MapPlantGroundCase(MapPlantGroundTheme theme, int index)
    {
        _theme = theme;
        _dice = new(0x67726f756e64UL + (ulong)theme * 0x100000001b3UL, index);
    }

    internal static MapPlantGroundCase Make(MapPlantGroundTheme theme, int index, bool posed = false, MapPlantFreeze freeze = MapPlantFreeze.None)
    {
        var made = new MapPlantGroundCase(theme, index);
        if (theme >= MapPlantGroundTheme.Spaces)
        {
            made.OverSpaces(index, posed, freeze);
            return made;
        }
        made.Choose();
        made.Publish(index, posed, freeze);
        return made;
    }

    private void Choose()
    {
        bool legacy = _theme == MapPlantGroundTheme.Legacy;
        _cellSize = _dice.Chance(2) ? 0.25f : 0.5f;
        float side = 32f * _cellSize;
        int floors = _theme == MapPlantGroundTheme.Layered ? 1 + _dice.Below(3) : 1;
        var frames = new MapLatticeFrame[3];
        var units = new (int Top, int Bottom)[3];
        for (int i = 0; i < frames.Length; i++)
        {
            var cell = CellUnits[_dice.Below(5)];
            var height = HeightUnits[_dice.Below(3)];
            var rows = _dice.Chance(2) ? MapRowDirection.NegativeZ : MapRowDirection.PositiveZ;
            frames[i] = legacy ? MapLatticeFrame.ImportedMetreCentimetre
                : new(new(cell.Top, cell.Bottom), new(height.Top, height.Bottom), rows, MapHeightDatum.WorldY0);
            units[i] = legacy ? (1, 1) : cell;
        }
        var unit = units[0];
        _slotX = _dice.Below(5) - 2;
        _slotZ = _dice.Below(5) - 2;
        // The limits cases stand near a slot corner, where the order of several patches shows.
        int reach = _theme == MapPlantGroundTheme.Limits ? 8 : 48;
        _column = _dice.Below(reach) - 4;
        _row = _dice.Below(reach) - 4;
        _across = (int)side * unit.Bottom / unit.Top + 1;
        float Metres(long cell) => (float)((double)(cell * unit.Top) / unit.Bottom);
        bool flipped = frames[0].RowDirection == MapRowDirection.NegativeZ;
        float west = Metres(_slotX * 64 + _column), south = Metres(_slotZ * 64 + _row);
        _originX = west + _dice.Below(8) * 0.125f;
        _originZ = (flipped ? -(south + side) : south) + _dice.Below(8) * 0.125f;
        ChooseLayer(side, 4 + _dice.Below(8));

        int bound = _dice.Below(floors);
        bool absent = _theme == MapPlantGroundTheme.Layered && _dice.Chance(8);
        _bound = absent ? "missing-floor" : FloorNames[bound];
        for (int i = 0; i < floors; i++)
        {
            _set.Refs.Add(new(FloorNames[i], frames[i], MapSurfaceRole.SupportFloor,
                legacy ? MapPresencePolicy.LegacyTileWorld : MapPresencePolicy.Native, null, null, ""));
            Floor(FloorNames[i], legacy);
        }
        if (_theme == MapPlantGroundTheme.Paint || (_theme == MapPlantGroundTheme.Limits && _dice.Chance(2)))
        {
            string target = FloorNames[bound];
            int paints = _dice.Chance(4) ? 0 : 1 + _dice.Below(2);
            for (int i = 0; i < paints; i++) PaintSurface(PaintNames[i], target, frames[bound]);
            int regions = _dice.Below(40);
            for (int i = 0; i < regions; i++) Region(target, frames[bound]);
        }
        if (_theme == MapPlantGroundTheme.Limits)
        {
            Limits = Limits with { MaxFaces = _dice.Below(3000) };
            if (_dice.Chance(12)) Limits = Limits with { MaxPrepareScopes = 0 };
        }
        _effective = _dice.Chance(2);
    }

    // A plant layer over one of the scenes of the prepared spaces.
    private void OverSpaces(int index, bool posed, MapPlantFreeze freeze)
    {
        bool budget = _theme == MapPlantGroundTheme.Budget;
        var fixture = MapPreparedSpaceFixture.Make(index, freeze == MapPlantFreeze.Shared ? "pose-ceiling-range"
            : budget ? "" : SpaceFaults[index % SpaceFaults.Length], posed: posed);
        View = fixture.View;
        _cellSize = 0.03125f;
        var corner = fixture.PortalPoints[0];
        bool flipped = View.Surfaces.Single(s => s.Id == "floor").Frame.RowDirection == MapRowDirection.NegativeZ;
        _originX = corner.X.ToSingle() + 0.5f + _dice.Below(16) * 0.0625f;
        _originZ = corner.Z.ToSingle() + (flipped ? -1.5f : 0.5f) + _dice.Below(4) * 0.0625f;
        // The chunk and its read reach have to fit the scope, which often ends at the small patch of the scene.
        ChooseLayer(32f * _cellSize, 10 + _dice.Below(8));
        // The scope of these scenes ends close to their patches, so a fade mostly refuses the whole chunk.
        _edgeFade = _dice.Chance(8) ? 1.5f : 0f;
        int bound = (index + index / SpaceFaults.Length) % SpaceBindings.Length;
        // Only every third scene has a room, and a few cases still ask for one that is not there.
        if (SpaceBindings[bound] == "d-room" && index % 3 != 0 && !_dice.Chance(4)) bound = 3;
        float reference = _dice.Below(5) * 0.25f;
        float below = _dice.Chance(2) ? 0.25f : 2f;
        float above = _dice.Chance(2) ? 0.125f : 1f;
        if (_dice.Chance(8)) Limits = Limits with { MaxFaces = _dice.Below(40) };
        if (budget)
        {
            // Right of the first column, so only the portal band still needs that column's cells.
            var unit = View.Surfaces.Single(s => s.Id == "floor").Frame.CellUnitMetres;
            float size = (float)unit.Numerator / unit.Denominator;
            _originX = corner.X.ToSingle() + 2.5f * size + _dice.Below(4) * 0.0625f;
            bound = 0;
            _edgeFade = 0f;
            Limits = Limits with { MaxFaces = _dice.Below(40) };
        }
        if (posed && index % 4 == 0)
        {
            var centre = fixture.Centres[0];
            _originX = centre.X.ToSingle() - .25f;
            _originZ = centre.Z.ToSingle() - .25f;
            bound = 1;
            reference = .75f;
            below = 2f;
            above = 1f;
            _edgeFade = 0f;
        }
        Layer = Build(SpaceBindings[bound] == "floor"
            ? new(MapSupportBindingKind.Surface, SpaceBindings[bound], null, null, null, null)
            : new(MapSupportBindingKind.Space, null, SpaceBindings[bound], reference, below, above));
    }

    private MapFoliageLayer Build(MapSupportBinding binding) => new(1, "grass", binding, _originX, _originZ,
        _cellSize, _width, _depth, MapRowDirection.PositiveZ, _seed, _spacing, 1f, 1f, 0f, [new("tuft", 1f)], _allowed,
        _materials, new("legacy-tile", 1, _boundary), _excludeIndoors, false, 0f, _edgeFade, [], [], [], [], _chunks);

    // The same layer with its clearing added, for the scenes of the clearance proof.
    internal void Clearing(bool indoors, bool solid, float door, float fade, IReadOnlyList<MapFoliageCompatibilityOrdinal> ordinals,
        IReadOnlyList<MapFoliageClearanceRule> rules, IReadOnlyList<MapFoliageMask> masks) => Layer = new(1, "grass", Layer.Support,
        _originX, _originZ, _cellSize, _width, _depth, MapRowDirection.PositiveZ, _seed, _spacing, 1f, 1f, 0f, [new("tuft", 1f)],
        _allowed, _materials, new("legacy-tile", 1, _boundary), indoors, solid, door, fade, ordinals, rules, masks, [], _chunks);

    private void ChooseLayer(float side, int acrossSide)
    {
        _acrossSide = acrossSide;
        _width = _dice.Chance(3) ? 1 + _dice.Below(40) : 33;
        _depth = _dice.Chance(3) ? 1 + _dice.Below(40) : 33;
        _spacing = side / acrossSide;
        _seed = unchecked((int)(uint)_dice.Next());
        var density = new byte[MapFoliageChunk.ByteLength];
        for (int z = 0; z < 2; z++)
            for (int x = 0; x < 2; x++)
            {
                if (_dice.Chance(8)) continue;
                for (int i = 0; i < density.Length; i++)
                {
                    int kind = _dice.Below(4);
                    density[i] = (byte)(kind == 0 ? 0 : kind == 1 ? 255 : _dice.Below(256));
                }
                _chunks.Add(new(new(x, z), density));
            }
        _boundary = (_dice.Below(21) - 10) * 0.25f;
        for (ushort id = 1; id <= 3; id++)
            _materials.Add(new(id, "ground", _dice.Chance(6) ? MapFoliageMaterialKind.Water : MapFoliageMaterialKind.Ordinary));
        if (_dice.Chance(8)) _materials.Add(new(2, "ground", MapFoliageMaterialKind.Water));
        if (_dice.Chance(3))
            for (ushort id = 1; id <= 3; id++)
                if (!_dice.Chance(3)) _allowed.Add(id);
        _excludeIndoors = _dice.Chance(2);
        _edgeFade = _dice.Chance(2) ? 1.5f : 0f;
    }

    private (int First, int Count) Cells(int beside, int start)
    {
        if (beside < 0)
        {
            int count = 1 + _dice.Below(12);
            return (64 - count, count);
        }
        if (beside > 0) return (0, 1 + _dice.Below(20));
        int pad = _dice.Below(8) - 2;
        int first = Math.Clamp(start - pad, 0, 63);
        int last = Math.Clamp(start + _across + pad, first + 1, 64);
        return (first, last - first);
    }

    private MapSurfacePatch Ground(MapPatchKey key, (int First, int Count) x, (int First, int Count) z,
        (int Base, int X, int Z) slope, bool legacy, bool painted)
    {
        var heights = new int[(x.Count + 1) * (z.Count + 1)];
        var cells = new MapSurfaceCell[x.Count * z.Count];
        int noise = _dice.Chance(3) ? 1 : 1 + _dice.Below(40);
        int next = 0;
        for (int j = 0; j <= z.Count; j++)
            for (int i = 0; i <= x.Count; i++)
            {
                long column = (key.SlotX - _slotX) * 64 + x.First + i;
                long row = (key.SlotZ - _slotZ) * 64 + z.First + j;
                heights[next++] = (int)(slope.Base + slope.X * column + slope.Z * row) + _dice.Below(noise);
            }
        bool uniform = painted && _dice.Chance(2);
        ushort one = (ushort)(uniform ? 1 + _dice.Below(3) : 0);
        for (int i = 0; i < cells.Length; i++)
        {
            ushort underlay = (ushort)(_dice.Chance(10) ? 0 : 1 + _dice.Below(3));
            ushort overlay = (ushort)(_dice.Chance(painted ? 12 : 3) ? 1 + _dice.Below(3) : 0);
            var cut = (MapOverlayCut)_dice.Below(4);
            byte rotation = (byte)_dice.Below(4);
            var topology = MapCellTopology.Auto;
            if (_dice.Chance(12))
                topology = (MapCellTopology)(cut == MapOverlayCut.DiagonalHalf ? (rotation % 2 == 0 ? 1 : 2) : 1 + _dice.Below(2));
            bool indoor = _dice.Chance(6);
            bool noDraw = legacy && _dice.Chance(6);
            bool feathered = _dice.Chance(10);
            var flags = (MapCellFlags)((indoor ? 2 : 0) | (noDraw ? 8 : 0) | (feathered ? 16 : 0));
            cells[i] = new(uniform ? one : underlay, uniform ? (ushort)0 : overlay, cut, rotation,
                uniform ? default : flags, topology);
        }
        var presence = new ulong[(cells.Length + 63) / 64];
        for (int i = 0; i < cells.Length; i++)
            if (!_dice.Chance(12)) presence[i / 64] |= 1UL << (i % 64);
        return new()
        {
            Key = key, CellMinX = x.First, CellMinZ = z.First, Width = x.Count, Depth = z.Count,
            Heights = heights, Cells = cells, Presence = presence,
        };
    }

    private void Floor(string id, bool legacy)
    {
        var slope = (_dice.Below(200) - 100, _dice.Below(21) - 10, _dice.Below(21) - 10);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                bool wanted = (dx == 0 || (dx < 0 ? _column < 3 : _column + _across > 63)) &&
                    (dz == 0 || (dz < 0 ? _row < 3 : _row + _across > 63));
                if (dx == 0 && dz == 0 ? _dice.Chance(20) : wanted ? _dice.Chance(4) : !_dice.Chance(10)) continue;
                var key = new MapPatchKey(id, _slotX + dx, _slotZ + dz);
                var x = Cells(dx, _column);
                var z = Cells(dz, _row);
                var patch = Ground(key, x, z, slope, legacy, false);
                if ((dx != 0 || dz != 0) && _dice.Chance(8)) _missing.Add(key);
                else _set.Patches.Add(key, patch);
            }
    }

    private void PaintSurface(string id, string target, MapLatticeFrame frame)
    {
        int priority = _dice.Below(2);
        bool finer = _dice.Chance(3);
        if (finer)
        {
            var unit = frame.CellUnitMetres;
            frame = new(unit.Numerator % 2 == 0 ? new(unit.Numerator / 2, unit.Denominator) : new(unit.Numerator, unit.Denominator * 2),
                frame.HeightUnitMetres, frame.RowDirection, frame.Datum);
        }
        _set.Refs.Add(new(id, frame, MapSurfaceRole.PaintOverride, MapPresencePolicy.Native, target, null, "")
        { PaintPriority = priority });
        // A limits case also paints beside its own slot, so that a paint refusal can come before a budget.
        int dx = _theme == MapPlantGroundTheme.Limits ? -_dice.Below(2) : 0;
        int dz = _theme == MapPlantGroundTheme.Limits ? -_dice.Below(2) : 0;
        var x = Cells(dx, _column);
        var z = Cells(dz, _row);
        long slotX = _slotX + dx, slotZ = _slotZ + dz;
        if (finer)
        {
            (slotX, x) = Halve(slotX, x);
            (slotZ, z) = Halve(slotZ, z);
        }
        var key = new MapPatchKey(id, slotX, slotZ);
        _set.Patches.Add(key, Ground(key, x, z, (0, 0, 0), false, true));
    }

    private static (long Slot, (int First, int Count) Run) Halve(long slot, (int First, int Count) run)
    {
        long first = 2 * (slot * 64 + run.First);
        long next = (long)Math.Floor(first / 64.0);
        int local = (int)(first - next * 64);
        return (next, (local, Math.Min(2 * run.Count, 64 - local)));
    }

    // Half of the regions stand in the cell of a candidate and have it as a corner, on the closed border.
    private void Region(string floor, MapLatticeFrame frame)
    {
        long column, row;
        MapExactXz? pinned = null;
        if (_dice.Chance(2))
        {
            int i = (int)(_originX / _spacing) + _dice.Below(_acrossSide + 1);
            int j = (int)(_originZ / _spacing) + _dice.Below(_acrossSide + 1);
            var candidate = GroundCoverDistribution.Prepare(new()
            {
                Seed = _seed, Spacing = _spacing, Models = [new("tuft", 1f)],
            }).Candidate(i, j);
            var unit = frame.CellUnitMetres;
            float size = (float)unit.Numerator / unit.Denominator;
            bool flipped = frame.RowDirection == MapRowDirection.NegativeZ;
            column = (long)MathF.Floor(candidate.WorldX / size) - _slotX * 64;
            row = (long)MathF.Floor((flipped ? -candidate.WorldZ : candidate.WorldZ) / size) - _slotZ * 64;
            pinned = new(MapExactValue.FromSingle(candidate.WorldX), MapExactValue.FromSingle(candidate.WorldZ));
        }
        else
        {
            column = _column + _dice.Below(_across);
            row = _row + _dice.Below(_across);
        }
        column = Math.Clamp(column, 0, 63);
        row = Math.Clamp(row, 0, 63);
        byte parent = (byte)_dice.Below(2);
        var corners = new MapExactPoint[3];
        for (int i = 0; i < corners.Length; i++)
        {
            int x = _dice.Below(5);
            int z = _dice.Below(5);
            MapExactXz at = frame.WorldXz(MapLatticeAddress.Create(4 * (_slotX * 64 + column) + x, 4 * (_slotZ * 64 + row) + z, 4));
            corners[i] = new(at.X, default, at.Z);
        }
        if (pinned is { } point) corners[0] = new(point.X, default, point.Z);
        ushort underlay = (ushort)_dice.Below(4), overlay = (ushort)_dice.Below(4);
        bool covers = _dice.Chance(2);
        var face = new MapFaceKey(floor, new MapPatchKey(floor, _slotX, _slotZ), (int)(row * 64 + column), parent, 0, MapSide.Front);
        if (!_regions.TryGetValue(floor, out var list)) _regions.Add(floor, list = []);
        list.Add(new(face, "paint", 0, new(face, underlay, overlay, covers, false), corners));
    }

    // Six flat cells that span most of the range which a pose may reach. The corner west of them is the first one past it,
    // and only a normal asks for that corner.
    private MapEffectiveTransform PastTheHalo()
    {
        const int row = 10;
        var key = new MapPatchKey(_bound, _slotX, _slotZ);
        _missing.Clear();
        _set.Patches.Clear();
        _set.Patches.Add(key, new()
        {
            Key = key, CellMinX = 0, CellMinZ = row, Width = 2, Depth = 3, Heights = new int[12],
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.Auto), 6).ToArray(),
            Presence = [63],
        });
        var frame = _set.Refs.Single(surface => surface.Id == _bound).Frame;
        double unit = (double)frame.CellUnitMetres.Numerator / frame.CellUnitMetres.Denominator, scale = 600_000 / unit;
        double middle = (_slotZ * 64 + row + 1.5) * unit * (frame.RowDirection == MapRowDirection.NegativeZ ? -1 : 1);
        return new(-500_000 - scale * (_slotX * 64 * unit), 0, -(scale * middle), 0, scale);
    }

    private void Publish(int index, bool posed, MapPlantFreeze freeze)
    {
        foreach (var (target, list) in _regions.OrderBy(r => r.Key, StringComparer.Ordinal))
            Paint.Add(target, new(list, new string('0', 64)));
        var poses = new Dictionary<string, MapEffectiveTransform>();
        if (posed)
        {
            double centreX = (double)_originX + (double)_cellSize * 16, centreZ = (double)_originZ + (double)_cellSize * 16;
            double yaw = _theme == MapPlantGroundTheme.Legacy ? Math.PI / 2 : .125;
            double scale = index % 2 == 0 ? .75 : 1.125;
            var (sine, cosine) = MapYawMath.SinCos(yaw);
            double x = centreX * scale, z = centreZ * scale;
            foreach (var surface in _set.Refs)
                if (surface.Role == MapSurfaceRole.SupportFloor &&
                    (_theme != MapPlantGroundTheme.Layered || _set.Refs.Count == 1 || index % 2 != 0 || surface.Id != _bound))
                    poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, surface.Id),
                        new(centreX - (cosine * x + sine * z), .25, centreZ - (-sine * x + cosine * z), yaw, scale));
        }
        if (freeze != MapPlantFreeze.None)
            poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, _bound),
                freeze == MapPlantFreeze.Halo ? PastTheHalo() : new(0, 1_001_000, 0, 0, 1));
        View = _effective || posed || freeze != MapPlantFreeze.None
            ? MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(_set, poses,
                new string('0', 64), []))
            : MapScopedSurfaces.CompleteView(_set);
        // The view never read the patch west of the cells, so it cannot call that slot empty and has to place its corner.
        if (freeze == MapPlantFreeze.Halo)
            View.EffectiveContext!.Surfaces.Patches.Add(new(_bound, _slotX - 1, _slotZ), new());
        foreach (MapPatchKey key in _missing)
            View.FactsForTests.AddRead(new(key, MapPatchStatus.Missing, null, null, null, 0));
        Layer = Build(new(MapSupportBindingKind.Surface, _bound, null, null, null, null));
    }
}
