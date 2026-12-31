using System.Numerics;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld;

internal sealed class TileGroundReferenceCornerCache
{
    const int Side = TileRegion.Size + 1;

    readonly TileWorldDocument _doc;
    readonly TileGroundMesherOptions _options;
    readonly int _originX;
    readonly int _originZ;
    readonly int _plane;
    readonly float _tileSize;
    readonly bool _memoise;
    readonly TileGroundSurfaceAudit.Builder? _audit;
    // One entry per region-local lattice corner, lz * Side + lx, all allocated together on first use.
    byte[]? _known;
    short[]? _height;
    Vector3[]? _normal;
    float[]? _jitter;
    int[]? _slot;
    internal TileGroundReferenceCornerCache(TileWorldDocument doc, TileGroundMesherOptions options, int originX, int originZ,
                                   int plane, bool memoise, TileGroundSurfaceAudit.Builder? audit = null)
    {
        _doc = doc;
        _options = options;
        _originX = originX;
        _originZ = originZ;
        _plane = plane;
        _tileSize = doc.TileSize;
        _memoise = memoise;
        _audit = audit;
    }
    internal short HeightCm(int cornerX, int cornerZ)
    {
        if (!TryEntry(cornerX, cornerZ, out int at))
            return AuditedHeight(cornerX, cornerZ, _doc.CornerHeightCm(cornerX, cornerZ, _plane));
        if ((_known![at] & KnownHeight) == 0)
        {
            _height![at] = _doc.CornerHeightCm(cornerX, cornerZ, _plane);
            _known[at] |= KnownHeight;
        }
        return AuditedHeight(cornerX, cornerZ, _height![at]);
    }

    short AuditedHeight(int cornerX, int cornerZ, short height)
    {
        _audit?.ReadHeight(cornerX, cornerZ, height);
        return height;
    }
    internal void Point(int cornerX, int cornerZ, out Vector3 position, out Vector3 normal, out float jitter)
    {
        position = TileGroundTriangles.CornerPosition(cornerX, cornerZ, HeightCm(cornerX, cornerZ), _originX, _originZ,
                                                      _tileSize);
        if (!TryEntry(cornerX, cornerZ, out int at))
        {
            normal = ComputeNormal(cornerX, cornerZ);
            jitter = ComputeJitter(cornerX, cornerZ);
            return;
        }
        if ((_known![at] & KnownPoint) == 0)
        {
            _normal![at] = ComputeNormal(cornerX, cornerZ);
            _jitter![at] = ComputeJitter(cornerX, cornerZ);
            _known[at] |= KnownPoint;
        }
        normal = _normal![at];
        jitter = _jitter![at];
    }
    internal int Slot(int cornerX, int cornerZ)
    {
        if (!TryEntry(cornerX, cornerZ, out int at)) return ComputeSlot(cornerX, cornerZ);
        if ((_known![at] & KnownSlot) == 0)
        {
            _slot![at] = ComputeSlot(cornerX, cornerZ);
            _known[at] |= KnownSlot;
        }
        return _slot![at];
    }

    Vector3 ComputeNormal(int cornerX, int cornerZ) =>
        _options.SmoothNormals ? TileGroundMesher.CornerNormal(_doc, cornerX, cornerZ, _plane) : Vector3.UnitY;

    float ComputeJitter(int cornerX, int cornerZ) =>
        TileGroundReferenceCorners.Jitter(_doc, cornerX, cornerZ, _plane, _options.JitterAmplitude);

    int ComputeSlot(int cornerX, int cornerZ) =>
        _options.Slots.SlotOf(TileGroundReferenceCorners.Material(_doc, cornerX, cornerZ, _plane));

    // The entry for a corner of this region-plane's own lattice. A corner outside it, which no current caller
    // asks for, and every corner when memoising is off, answer false and are computed directly.
    bool TryEntry(int cornerX, int cornerZ, out int at)
    {
        int lx = cornerX - _originX;
        int lz = cornerZ - _originZ;
        if (!_memoise || (uint)lx >= Side || (uint)lz >= Side)
        {
            at = -1;
            return false;
        }
        if (_known is null)
        {
            _known = new byte[Side * Side];
            _height = new short[Side * Side];
            _normal = new Vector3[Side * Side];
            _jitter = new float[Side * Side];
            _slot = new int[Side * Side];
        }
        at = lz * Side + lx;
        return true;
    }

    const byte KnownHeight = 1;
    const byte KnownPoint = 2;
    const byte KnownSlot = 4;
}
