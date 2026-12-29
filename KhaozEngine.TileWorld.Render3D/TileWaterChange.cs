using System.Collections.Generic;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>One change on its way to the screen: new ground of a region-plane with its water and every dependent
/// field, or its water alone over the drawn ground.</summary>
internal sealed class TileWaterChange(RegionCoord region, int plane, long age, TileGroundCpuBuild? ground,
    TileWaterPreparation water)
{
    internal sealed class Member((RegionCoord Region, int Plane) key, TileWaterPreparation preparation)
    {
        internal (RegionCoord Region, int Plane) Key { get; } = key;
        internal TileWaterPreparation Preparation { get; set; } = preparation;
        internal TileWaterTrianglePreparation.Request Captured { get; set; } = TileWaterTrianglePreparation.Request.Empty;
        internal TileWaterTriangleOutcome Outcome { get; set; } = TileWaterTriangleOutcome.Empty;
        internal TileWaterGeneration? Staged { get; set; }
    }

    internal RegionCoord Region { get; } = region;
    internal int Plane { get; } = plane;
    internal (RegionCoord Region, int Plane) Key => (Region, Plane);
    internal long Age { get; } = age;
    internal TileGroundCpuBuild? Ground { get; } = ground;
    internal TileWaterPreparation Water { get; set; } = water;

    /// <summary>Its ground was built for a mark, so it lands before the next mark is taken.</summary>
    internal bool Marked { get; init; }

    // Set by a capture. The own member comes first.
    internal bool Captured { get; set; }
    internal List<Member> Members { get; } = new();
    internal float Padding { get; set; }

    /// <summary>It was refused for waves that nobody asks for any more, and was sent back once for the present ones.</summary>
    internal bool AskedAgain { get; set; }

    /// <summary>The worker job that proves it, zero while none does.</summary>
    internal long Job { get; set; }
    internal MeshHandle? Mesh { get; set; }

    internal bool NeedsProof
    {
        get
        {
            foreach (Member member in Members)
                if (member.Captured.NeedsProof) return true;
            return false;
        }
    }

    /// <summary>Whether its beds were read from the drawn ground of this region-plane.</summary>
    internal bool Observes(RegionCoord region, int plane)
    {
        if (plane != Plane) return false;
        foreach (Member member in Members)
            foreach (var source in member.Captured.Observed)
                if (source.Region == region) return true;
        return false;
    }

    /// <summary>Whether publishing one of the two takes away ground the other was captured over.</summary>
    internal bool Overlaps(TileWaterChange other) => Replaces(other) || other.Replaces(this);

    bool Replaces(TileWaterChange other) => Ground is not null && other.Observes(Region, Plane);
}
