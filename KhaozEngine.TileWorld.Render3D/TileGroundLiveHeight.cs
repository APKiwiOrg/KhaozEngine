using System;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileGroundLiveHeight(short GeometryHeight, short SourceHeight, bool Available,
    TileCornerHeightRead Value, RegionCoord Missing, int Count, int Availability, RegionCoord First,
    RegionCoord Second, RegionCoord Third, RegionCoord Fourth)
{
    internal static TileGroundLiveHeight Read(TileWorldDocument document, int x, int z, int plane)
    {
        short geometry = document.CornerHeightCm(x, z, plane);
        Span<RegionCoord> inspected = stackalloc RegionCoord[4];
        inspected.Clear();
        bool available = document.TryReadCornerHeight(x, z, plane, inspected, out int count,
            out TileCornerHeightRead value, out RegionCoord missing);
        short source = !available ? (short)0 : value.SourcePlane == plane ? geometry : document.CornerHeightCm(x, z, value.SourcePlane);
        int availability = 0;
        for (int i = 0; i < count; i++)
            availability |= TileGroundHeightWitness.Availability(document, inspected[i]) << (2 * i);
        return new(geometry, source, available, value, missing, count, availability,
            inspected[0], inspected[1], inspected[2], inspected[3]);
    }

    internal bool Matches(in TileGroundHeightWitness witness)
    {
        if (GeometryHeight != witness.GeometryHeightCm || SourceHeight != witness.SourceHeightCm ||
            Available != witness.Available || Value != witness.Value || Missing != witness.MissingRegion) return false;
        ReadOnlySpan<RegionCoord> expected = witness.InspectedRegions;
        if (Count != expected.Length) return false;
        ReadOnlySpan<RegionCoord> actual = [First, Second, Third, Fourth];
        for (int i = 0; i < Count; i++)
            if (actual[i] != expected[i] || ((Availability >> (2 * i)) & 3) != witness.InspectedAvailability[i]) return false;
        return true;
    }
}
