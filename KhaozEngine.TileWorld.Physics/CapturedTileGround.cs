using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>Immutable drawn triangles captured once for analytic support and water.</summary>
internal sealed class CapturedTileGround
{
    const int Side = TileRegion.Size;
    const int MaxTriangleLineBytes = 8 * 12;

    readonly Dictionary<(int X, int Z), DrawnGroundTriangle[]> _cells;
    readonly TileGroundSampler _sampler;
    internal TileQueryView HeightView { get; }
    internal float TileSize { get; }
    internal string Fingerprint { get; }

    internal CapturedTileGround(TileWorldDocument document, RegionCoord[] regions, NativeTileGroundSnapshot snapshot)
    {
        TileSize = document.TileSize;
        _cells = snapshot.Cells;
        HeightView = TileNativeWorld.Of(document).AcquireQueries();
        _sampler = new(document, regions, this, HeightView);
        Fingerprint = snapshot.Fingerprint;
    }

    internal CapturedTileGround(TileWorldDocument document, RegionCoord[] regions)
    {
        TileSize = document.TileSize;
        List<(int X, int Z, TilePlaneData Plane)>? sources = null;
        int capacity = 0;
        foreach (RegionCoord region in regions)
        {
            int x = region.OriginX, z = region.OriginZ;
            // The exclusive tile bounds can wrap at the positive edge of the signed tile domain.
            if (x + Side <= x || z + Side <= z) continue;
            document.RequirePlane(0);
            if (document.RegionAt(x, z)?.Plane(0) is not { Underlay: { } underlay } plane) continue;
            using var ground = underlay.Read();
            using var settings = Read(plane.Settings);
            int drawable = 0;
            for (int i = 0; i < ground.Values.Length; i++)
                if (IsDrawable(ground.Values[i], settings.Values, i)) drawable++;
            if (drawable == 0) continue;
            (sources ??= new(regions.Length)).Add((x, z, plane));
            capacity += drawable;
        }
        _cells = new(capacity);
        if (sources is not null)
            foreach (var (x, z, plane) in sources)
                CaptureRegion(document, x, z, plane);
        HeightView = TileNativeWorld.Of(document).AcquireQueries();
        _sampler = new(document, regions, this, HeightView);
        Fingerprint = ComputeFingerprint(regions);
    }

    void CaptureRegion(TileWorldDocument document, int originX, int originZ, TilePlaneData plane)
    {
        Span<short> heights = stackalloc short[TileRegion.TileCount];
        TileWorldRowReader.ReadCorners(document, new TileRect(originX, originZ, Side, Side), 0, heights);

        using var ground = plane.Underlay!.Read();
        using var settings = Read(plane.Settings);
        using var overlay = Read(plane.Overlay);
        using var shapes = Read(plane.OverlayShape);
        using var rotations = Read(plane.OverlayRotation);
        Span<TileLatticeTriangle> layout = stackalloc TileLatticeTriangle[TileTriangulation.MaxTriangles];
        Span<Vector3> corners = stackalloc Vector3[4];
        for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                int index = z * Side + x;
                if (!IsDrawable(ground.Values[index], settings.Values, index)) continue;

                int worldX = originX + x, worldZ = originZ + z;
                bool east = x == Side - 1, north = z == Side - 1;
                short h00 = heights[index];
                short h10 = east ? document.CornerHeightCm(worldX + 1, worldZ, 0) : heights[index + 1];
                short h01 = north ? document.CornerHeightCm(worldX, worldZ + 1, 0) : heights[index + Side];
                short h11 = east || north ? document.CornerHeightCm(worldX + 1, worldZ + 1, 0) : heights[index + Side + 1];
                var shape = (TileOverlayShape)At(shapes.Values, index);
                int rotation = At(rotations.Values, index);
                bool split = TileTriangulation.SplitSwNe(h00, h10, h01, h11, shape, rotation);
                TileOverlayShape cut = At(overlay.Values, index) == 0 ? TileOverlayShape.Full : shape;
                int count = TileTriangulation.Triangulate(cut, rotation, split, layout);

                corners[0] = TileGroundTriangles.CornerPosition(0, 0, h00, 0, 0, TileSize);
                corners[1] = TileGroundTriangles.CornerPosition(1, 0, h10, 0, 0, TileSize);
                corners[2] = TileGroundTriangles.CornerPosition(0, 1, h01, 0, 0, TileSize);
                corners[3] = TileGroundTriangles.CornerPosition(1, 1, h11, 0, 0, TileSize);
                var triangles = new DrawnGroundTriangle[count];
                for (int i = 0; i < count; i++)
                {
                    TileLatticeTriangle t = layout[i];
                    triangles[i] = new(t.A, t.B, t.C,
                        TileGroundTriangles.LatticePositionFromCorners(corners, t.A),
                        TileGroundTriangles.LatticePositionFromCorners(corners, t.B),
                        TileGroundTriangles.LatticePositionFromCorners(corners, t.C));
                }
                _cells.Add((worldX, worldZ), triangles);
            }
    }

    static TileLayerSpan<T> Read<T>(TileLayer<T>? layer) where T : unmanaged, IEquatable<T> =>
        layer is null ? default : layer.Read();

    static T At<T>(ReadOnlySpan<T> values, int index) where T : unmanaged =>
        values.IsEmpty ? default : values[index];

    static bool IsDrawable(ushort underlay, ReadOnlySpan<byte> settings, int index) =>
        underlay != 0 && ((TileSettings)At(settings, index) & TileSettings.NoDraw) == 0;

    string ComputeFingerprint(RegionCoord[] regions)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"drawn-ground-v1/{BitConverter.SingleToInt32Bits(TileSize):X8}\n"));
        if (regions.Length != 0)
            foreach (RegionCoord region in regions.OrderBy(r => r.Rz).ThenBy(r => r.Rx))
                hash.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"region/{region.Rx}/{region.Rz}\n")));
        if (_cells.Count != 0) AppendTriangles(hash);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    void AppendTriangles(IncrementalHash hash)
    {
        Span<byte> buffer = stackalloc byte[8192];
        int length = 0;
        foreach (var row in _cells.OrderBy(c => c.Key.Z).ThenBy(c => c.Key.X))
            foreach (DrawnGroundTriangle t in row.Value)
            {
                if (buffer.Length - length < MaxTriangleLineBytes)
                {
                    hash.AppendData(buffer[..length]);
                    length = 0;
                }
                WriteDecimal(buffer, ref length, row.Key.X, (byte)'/');
                WriteDecimal(buffer, ref length, row.Key.Z, (byte)'/');
                WriteDecimal(buffer, ref length, (int)t.PlanA, (byte)'/');
                WriteDecimal(buffer, ref length, (int)t.PlanB, (byte)'/');
                WriteDecimal(buffer, ref length, (int)t.PlanC, (byte)'/');
                WriteDecimal(buffer, ref length, BitConverter.SingleToInt32Bits(t.A.Y), (byte)'/');
                WriteDecimal(buffer, ref length, BitConverter.SingleToInt32Bits(t.B.Y), (byte)'/');
                WriteDecimal(buffer, ref length, BitConverter.SingleToInt32Bits(t.C.Y), (byte)'\n');
            }
        hash.AppendData(buffer[..length]);
    }

    static void WriteDecimal(Span<byte> buffer, ref int length, int value, byte separator)
    {
        if (!Utf8Formatter.TryFormat(value, buffer[length..], out int written))
            throw new InvalidOperationException("A drawn ground fingerprint row exceeded its buffer.");
        length += written;
        buffer[length++] = separator;
    }

    internal ReadOnlySpan<DrawnGroundTriangle> Triangles(int x, int z) =>
        _cells.TryGetValue((x, z), out var triangles) ? triangles : [];
    internal float HeightAt(float x, float z) => _sampler.HeightAt(x, z);
    internal Vector3 NormalAt(float x, float z) => _sampler.NormalAt(x, z);
    internal bool TryDrawnHeight(float x, float z, out float height) => _sampler.TryDrawnHeight(x, z, out height);
    internal bool TryCoordinates(float x, float z, out float tileX, out float tileZ) =>
        _sampler.TryLoadedTile(x, z, out tileX, out tileZ);
}
