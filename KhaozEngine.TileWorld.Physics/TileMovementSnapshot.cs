using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Physics;

namespace KhaozEngine.TileWorld.Physics;

// The captured document is private to its sampler and never escapes to an editor or a caller.
internal sealed class TileMovementSnapshot
{
    readonly CapturedTileGround _ground;
    internal CapturedTileGround Ground => _ground;
    readonly TileWorldDocument _captured;
    readonly TileGroundBounds _bounds;
    internal float MinimumY { get; }
    internal float MaximumY { get; }

    internal TileMovementSnapshot(TileWorldDocument document, RegionCoord[] regions) : this(document, regions, null) { }

    internal static TileMovementSnapshot Capture(TileWorldDocument document, RegionCoord[] regions) =>
        new(document, regions, null, nativeCapture: true);

    internal TileMovementSnapshot(TileWorldDocument document, RegionCoord[] regions,
        NativeTileGroundSnapshot? supplied, bool nativeCapture = false)
    {
        _captured = new() { TileSize = document.TileSize, PlaneCount = document.PlaneCount, PlaneHeight = document.PlaneHeight };
        foreach (RegionCoord coord in regions)
        {
            TilePlaneData from = document.GetRegion(coord)!.Plane(0), to = _captured.GetOrCreateRegion(coord).Plane(0);
            to.Heights = from.Heights?.Copy();
            to.Underlay = from.Underlay?.Copy();
            to.Overlay = from.Overlay?.Copy();
            to.OverlayShape = from.OverlayShape?.Copy();
            to.OverlayRotation = from.OverlayRotation?.Copy();
            to.Settings = from.Settings?.Copy();
        }
        _bounds = new(regions);
        try
        {
            if (nativeCapture)
            {
                using var hold = TileNativeWorld.Of(_captured).HoldForSave();
                supplied = TileNativeColliderRows.Capture(hold, regions.Length, contentId: false);
            }
            _ground = supplied is { } snapshot ? new(_captured, regions, snapshot) : new(_captured, regions);
            (MinimumY, MaximumY) = supplied is { } bounds
                ? (bounds.MinimumY, bounds.MaximumY)
                : MeasureBounds(_captured, regions);
        }
        finally
        {
            // The ground's retained view supplies height reads after the private writer closes.
            _captured.Native?.End();
        }
    }

    private static (float Min, float Max) MeasureBounds(TileWorldDocument captured, ReadOnlySpan<RegionCoord> regions)
    {
        float min = 0, max = 0;
        const int corners = TileRegion.Size + 1;
        Span<short> heights = stackalloc short[corners * corners];
        foreach (RegionCoord coord in regions)
        {
            if (coord.OriginX + TileRegion.Size < coord.OriginX || coord.OriginZ + TileRegion.Size < coord.OriginZ)
                continue;
            TileWorldRowReader.ReadCorners(captured, new TileRect(coord.OriginX, coord.OriginZ, corners, corners), 0, heights);
            foreach (short cm in heights)
            {
                float height = cm * 0.01f;
                min = MathF.Min(min, height);
                max = MathF.Max(max, height);
            }
        }
        return (FloatUlp.Down(min), FloatUlp.Up(max));
    }

    internal float Height(float x, float z) => Resident(x, z) ? _ground.HeightAt(x, z) : float.NaN;
    internal Vector3 Normal(float x, float z) => Resident(x, z) ? _ground.NormalAt(x, z) : new(float.NaN);

    internal TriangleMeshShape WeakGroundMesh(RegionCoord region, Vector3[] vertices, int[] indices)
    {
        var document = _captured;
        var heights = _ground.HeightView;
        return new(vertices, indices, () => TileColliderBuilder.BuildGroundMesh(document, region, heights));
    }

    bool Resident(float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z)) return false;
        if (!_bounds.TryMap(x, z, _captured.TileSize, out float tx, out float tz)) return false;
        if (tx < int.MinValue || tx >= int.MaxValue || tz < int.MinValue || tz >= int.MaxValue) return false;
        return _captured.GetRegion(RegionCoord.Of((int)MathF.Floor(tx), (int)MathF.Floor(tz))) is not null;
    }

    internal static string ContentWorldId(TileWorldDocument document, RegionCoord[] regions)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string text) => digest.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
        Append(BitConverter.SingleToInt32Bits(document.TileSize).ToString("X8", CultureInfo.InvariantCulture));
        Span<short> heights = stackalloc short[TileRegion.TileCount];
        foreach (RegionCoord coord in regions.OrderBy(c => c.Rz).ThenBy(c => c.Rx))
        {
            Append(FormattableString.Invariant($"{coord.Rx}/{coord.Rz}"));
            if (coord.OriginX + TileRegion.Size > coord.OriginX && coord.OriginZ + TileRegion.Size > coord.OriginZ)
            {
                TileWorldRowReader.ReadCorners(document, coord.Rect, 0, heights);
                int i = 0;
                for (int z = coord.OriginZ; z < coord.OriginZ + TileRegion.Size; z++)
                    for (int x = coord.OriginX; x < coord.OriginX + TileRegion.Size; x++)
                        Append(FormattableString.Invariant($"{heights[i++]}/{document.GetUnderlay(x, z, 0)}/{document.GetOverlay(x, z, 0)}/{document.GetOverlayShape(x, z, 0)}/{document.GetOverlayRotation(x, z, 0)}/{document.GetSettings(x, z, 0)}"));
            }
            foreach (TileObject o in document.GetRegion(coord)!.Objects.OrderBy(o => o.Id))
                Append(FormattableString.Invariant($"{o.Id}/{o.ArchetypeId.Length}/{o.ArchetypeId}/{o.Plane}/{o.X}/{o.Z}/{o.Rotation}"));
        }
        return "tile-content-v1/" + Convert.ToHexString(digest.GetHashAndReset());
    }
}
