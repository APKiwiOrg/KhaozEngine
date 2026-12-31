using System;
using System.Runtime.CompilerServices;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldDocument
{
    /// <summary><see cref="PlaneHeight"/> in the lattice's centimetre unit.</summary>
    public int PlaneHeightCm => LiftCentimeters(PlaneHeight);

    internal static int LiftCentimeters(float height) => (int)MathF.Round(height * 100f);

    /// <summary>Height in centimetres of the SW corner of tile (x, z) on the plane, following the spec's
    /// one-global-lattice rule: read the owning region, else edge-extend from the region to the west, south, or
    /// south-west, else 0. A plane with no authored heights derives from plane 0 plus its lift.</summary>
    public short CornerHeightCm(int x, int z, int plane)
    {
        RequirePlane(plane);
        return TileLiveHeightQueries.CornerHeightCm(this, x, z, plane);
    }

    internal short LegacyCornerHeightCm(int x, int z, int plane)
    {
        RequirePlane(plane);
        if (TryResolveCorner(x, z, out TileRegion? region, out int index))
            return ReadCorner(region!, plane, index);
        return LiftedCm(0, plane);
    }

    /// <summary>The same corner height in metres.</summary>
    public float CornerHeight(int x, int z, int plane) => CornerHeightCm(x, z, plane) * 0.01f;

    // What CornerHeightCm answers for a corner that neither its own region nor a region west, south or south-west of it
    // can supply: the base, 0 lifted to the plane. A search over many such corners reads this once instead of each.
    internal short UnsuppliedCornerHeightCm(int plane)
    {
        RequirePlane(plane);
        return LiftedCm(0, plane);
    }

    /// <summary>Writes a corner. Throws when the corner's own region does not exist (edge-extended reads are
    /// not writable). The first write on a higher plane materialises that plane's derived lattice first.</summary>
    public void SetCornerHeightCm(int x, int z, int plane, short cm)
    {
        if (!TrySetCornerHeightCm(x, z, plane, cm))
        {
            // The write above fails only when the corner's region is absent, so this always throws. Routing the
            // throw through RequireRegion keeps the refusal that tells a never-created region apart from one
            // that is merely unloaded, which matters because GetOrCreateRegion refuses the unloaded case.
            RequireRegion(x, z);
        }
    }

    /// <summary>Writes a corner, returning false instead of throwing when its region does not exist.</summary>
    public bool TrySetCornerHeightCm(int x, int z, int plane, short cm)
    {
        RequirePlane(plane);
        TileRegion? region = RegionAt(x, z);
        if (region is null) return false;
        TilePlaneData p = region.Plane(plane);
        if (p.Heights is null && plane > 0) FillDerivedHeights(region, plane);
        p.HeightsOrAlloc()[LocalIndex(x, z)] = cm;
        region.Dirty = true;
        return true;
    }

    /// <summary>Allocates plane <paramref name="plane"/>'s heights from plane 0 plus the plane lift.</summary>
    public void FillDerivedHeights(TileRegion region, int plane)
    {
        ArgumentNullException.ThrowIfNull(region);
        RequirePlane(plane);
        TilePlaneData target = region.Plane(plane);
        TileLayer<short>? ground = region.Plane(0).Heights;
        var values = new short[target.Heights?.Length ?? TileRegion.TileCount];
        for (int i = 0; i < values.Length; i++) values[i] = LiftedCm(ground?[i] ?? 0, plane);
        if (target.Heights is { } heights)
            for (int i = 0; i < values.Length; i++) heights[i] = values[i];
        else
            target.Heights = new TileLayer<short>(values);
        region.Dirty = true;
    }

    /// <summary>Bilinear height in metres at a world position. World units are tiles times
    /// <see cref="TileSize"/>, with z running the other way from tile z, so the conversion goes through
    /// <see cref="TileWorldSpace"/> rather than a bare divide.</summary>
    public float HeightAt(float worldX, float worldZ, int plane)
    {
        RequirePlane(plane);
        return TileLiveHeightQueries.HeightAt(this, worldX, worldZ, plane);
    }

    internal float LegacyHeightAt(float worldX, float worldZ, int plane)
    {
        float tx = TileWorldSpace.TileX(worldX, TileSize), tz = TileWorldSpace.TileZ(worldZ, TileSize);
        int x0 = (int)MathF.Floor(tx), z0 = (int)MathF.Floor(tz);
        float fx = tx - x0, fz = tz - z0;
        var (sw, se, nw, ne) = ReadHeightTileCorners(x0, z0, plane);
        float h00 = sw * 0.01f, h10 = se * 0.01f;
        float h01 = nw * 0.01f, h11 = ne * 0.01f;
        float south = h00 + (h10 - h00) * fx;
        float north = h01 + (h11 - h01) * fx;
        return south + (north - south) * fz;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    (short Sw, short Se, short Nw, short Ne) ReadHeightTileCorners(int x, int z, int plane)
    {
        RequirePlane(plane);
        RegionCoord key = RegionCoord.Of(x, z);
        int lx = x - key.OriginX, lz = z - key.OriginZ;
        if (GetRegion(key) is not { } region) return ReadUnownedTileCorners(x, z, plane, lx, lz);

        int index = TilePlaneData.Index(lx, lz);
        TilePlaneData rows = region.Plane(plane);
        const int far = TileRegion.Size - 1;
        if (lx < far && lz < far) return ReadOwnedTileCorners(region, rows, plane, index);
        return ReadSeamTileCorners(region, plane, x, z, lx, lz, index);
    }

    (short Sw, short Se, short Nw, short Ne) ReadUnownedTileCorners(int x, int z, int plane, int lx, int lz)
    {
        const int far = TileRegion.Size - 1;
        if (lx > 0 && lx < far && lz > 0 && lz < far)
        {
            short flat = LiftedCm(0, plane);
            return (flat, flat, flat, flat);
        }

        return (LegacyCornerHeightCm(x, z, plane), LegacyCornerHeightCm(x + 1, z, plane),
            LegacyCornerHeightCm(x, z + 1, plane), LegacyCornerHeightCm(x + 1, z + 1, plane));
    }

    (short Sw, short Se, short Nw, short Ne) ReadSeamTileCorners(
        TileRegion region, int plane, int x, int z, int lx, int lz, int index)
    {
        const int far = TileRegion.Size - 1;
        short sw = ReadCorner(region, plane, index);
        if (lx == far && lz == far)
        {
            // The shared NE corner falls back to the north, east and home regions in that order.
            TileRegion? east = RegionAt(x + 1, z);
            short se = east is null ? sw : ReadCorner(east, plane, TilePlaneData.Index(0, far));
            TileRegion? north = RegionAt(x, z + 1);
            short nw = north is null ? sw : ReadCorner(north, plane, TilePlaneData.Index(far, 0));
            short ne = RegionAt(x + 1, z + 1) is { } diagonal ? ReadCorner(diagonal, plane, 0)
                : north is not null ? nw : east is not null ? se : sw;
            return (sw, se, nw, ne);
        }

        return (sw,
            lx < far ? ReadCorner(region, plane, index + 1) : LegacyCornerHeightCm(x + 1, z, plane),
            lz < far ? ReadCorner(region, plane, index + TileRegion.Size) : LegacyCornerHeightCm(x, z + 1, plane),
            LegacyCornerHeightCm(x + 1, z + 1, plane));
    }

    short ReadCorner(TileRegion region, int plane, int index)
    {
        TileLayer<short>? h = region.Plane(plane).Heights;
        if (h is not null) return h[index];
        return LiftedCm(region.Plane(0).Heights?[index] ?? 0, plane);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal (short Sw, short Se, short Nw, short Ne) ReadOwnedTileCorners(
        TileRegion region, TilePlaneData rows, int plane, int index)
    {
        if (rows.Heights is { } heights)
            return ReadFourCorners(heights, index);
        return ReadDerivedTileCorners(region, plane, index);
    }

    (short Sw, short Se, short Nw, short Ne) ReadDerivedTileCorners(TileRegion region, int plane, int index)
    {
        int lift = plane * PlaneHeightCm;
        if (region.Plane(0).Heights is not { } ground)
        {
            short flat = LiftByCm(0, lift);
            return (flat, flat, flat, flat);
        }

        (short sw, short se, short nw, short ne) = ReadFourCorners(ground, index);
        return (LiftByCm(sw, lift), LiftByCm(se, lift), LiftByCm(nw, lift), LiftByCm(ne, lift));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static (short Sw, short Se, short Nw, short Ne) ReadFourCorners(TileLayer<short> heights, int index)
    {
        using var read = heights.Read();
        ReadOnlySpan<short> values = read.Values;
        int north = index + TileRegion.Size;
        return (values[index], values[index + 1], values[north], values[north + 1]);
    }

    // The backing region decides authorship. A higher plane may resolve to the same number as its derived lift
    // after an explicit write, and that authored lattice must stay distinct from a null, derived one.
    internal bool IsCornerHeightAuthored(int x, int z, int plane)
    {
        RequirePlane(plane);
        return TileLiveHeightQueries.Corner(this, x, z, plane, strict: false).legacy.authored != 0;
    }

    // A plane-0 height carried up to the given plane, saturating rather than wrapping at the short bounds.
    short LiftedCm(int baseCm, int plane) =>
        LiftByCm(baseCm, plane * PlaneHeightCm);

    internal static short LiftByCm(int baseCm, int lift) =>
        (short)Math.Clamp(baseCm + lift, short.MinValue, short.MaxValue);

    bool TryResolveCorner(int x, int z, out TileRegion? region, out int index) =>
        TryResolveCorner(x, z, strict: false, Span<RegionCoord>.Empty, out _, out region, out index, out _);

    bool TryResolveCorner(int x, int z, bool strict, Span<RegionCoord> inspectedRegions,
        out int inspectedCount, out TileRegion? region, out int index, out RegionCoord missingRegion)
    {
        int lx = RegionCoord.FloorMod(x, TileRegion.Size), lz = RegionCoord.FloorMod(z, TileRegion.Size);
        inspectedCount = 0;
        region = null;
        index = 0;
        missingRegion = RegionCoord.Of(x, z);
        for (int candidate = 0; candidate < 4; candidate++)
        {
            bool west = (candidate & 1) != 0, south = (candidate & 2) != 0;
            // Strict reads cannot turn an unavailable edge into data from the opposite signed boundary.
            // Legacy callers retain their original unchecked coordinate arithmetic.
            if (strict && ((west && x == int.MinValue) || (south && z == int.MinValue))) continue;
            RegionCoord coord = RegionCoord.Of(west ? x - 1 : x, south ? z - 1 : z);
            if (strict)
            {
                if (inspectedRegions[..inspectedCount].Contains(coord)) continue;
                inspectedRegions[inspectedCount++] = coord;
            }
            region = GetRegion(coord);
            if (region is not null)
            {
                index = TilePlaneData.Index(west ? TileRegion.Size - 1 : lx, south ? TileRegion.Size - 1 : lz);
                return true;
            }
            if (strict && UnloadedRegionHashes.ContainsKey(coord))
            {
                missingRegion = coord;
                return false;
            }
        }
        return false;
    }
}
