using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Surfaces;

[Collection("AllocSensitive")]
public sealed class MapPatchDigestAllocationTests
{
    /// <summary>A game reads each patch of its window through these digests.</summary>
    [Fact]
    public void AKnownPatch_CostsNoAllocation()
    {
        var digests = new MapPatchDigests();
        MapSurfacePatch patch = SurfacePatchFixtures.Sample();
        digests.Of(patch);
        AllocationMeasurement.NoPerCallAllocation("digest of a known patch", () => digests.Of(patch));
    }
}
