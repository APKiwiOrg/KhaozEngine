using System;
using System.Linq;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Navigation;

public class NavLayerExtractionTests
{
    const float StepHeight = 0.5f;
    const float JumpHeight = 1.2f;

    [Fact]
    public void LoneColumnWithTwoSurfaces_KeepsBothOnTheirOwnLayers()
    {
        var columns = new DelegateColumnProvider((_, _, surfaces) =>
        {
            surfaces[0] = new NavSurfaceSample(true, 0f, 3f);
            surfaces[1] = new NavSurfaceSample(true, 3f, float.PositiveInfinity);
            return 2;
        });

        NavSpace space = Bake(columns, 1);

        Assert.Equal([0f, 3f], space.Layers.Select(layer => layer.SurfaceHeightAt(0, 0)).OfType<float>().Order());
    }

    [Fact]
    [Trait("Issue", "2477")]
    public void SmallRegionsOverLargeGround_EachCostsLessThanACopyOfTheGround()
    {
        const int size = 96;
        const int spacing = 4;
        int most = size / spacing * (size / spacing);
        long few = Allocated(most / 4);
        long perLedge = (Allocated(most) - few) / (most - most / 4);
        Assert.InRange(perLedge, 0, (long)size * size * sizeof(int));

        // Each ledge is within a step of the ground beside it and over the ground, so it stays a region of its own.
        static long Allocated(int ledges)
        {
            var columns = new DelegateColumnProvider((x, z, surfaces) =>
            {
                surfaces[0] = new NavSurfaceSample(true, 0f, float.PositiveInfinity);
                int cx = (int)x, cz = (int)z;
                if (cx % spacing != 1 || cz % spacing != 1 || cz / spacing * (size / spacing) + cx / spacing >= ledges) return 1;
                surfaces[1] = new NavSurfaceSample(true, 0.4f, float.PositiveInfinity);
                return 2;
            });
            long before = GC.GetAllocatedBytesForCurrentThread();
            NavSpace space = Bake(columns, size);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

            int kept = space.Layers.Sum(layer => Enumerable.Range(0, size * size)
                .Count(cell => layer.SurfaceHeightAt(cell % size, cell / size) == 0.4f));
            Assert.Equal(ledges, kept);
            Assert.Equal(2, space.Layers.Count);
            return bytes;
        }
    }

    static NavSpace Bake(INavColumnProvider columns, int size)
        => NavLayerBaker.BakeOverworldLayered(columns, 0f, 0f, size, size, 1f, StepHeight, 0f, JumpHeight);
}
