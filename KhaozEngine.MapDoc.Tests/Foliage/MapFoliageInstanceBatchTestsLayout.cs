using System;
using System.Runtime.CompilerServices;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

[Collection("AllocSensitive")]
public sealed class MapFoliageInstanceBatchTestsLayout
{
    [Fact]
    public void NativeControlsAndBuilderRows_MatchPinned64BitLayouts()
    {
        Assert.Equal(96, Unsafe.SizeOf<MapFoliageInstanceBuilder.Row>());
        (Type Type, long Bytes)[] layouts =
        [
            (typeof(GroundCoverInstanceColumns), 56),
            (typeof(MapFoliageInstanceBatch), 112),
            (typeof(MapFoliageWork), 80),
            (typeof(MapFoliageColumnBudget), 56),
            (typeof(MapFoliageOrdinalTable), 48),
            (typeof(MapFoliageInstanceBuilder), 104),
        ];
        foreach (var layout in layouts)
        {
            object? held = null;
            void Create() => held = RuntimeHelpers.GetUninitializedObject(layout.Type);
            // The region starts with a collection, which can take the type's creation cache from an earlier warm call.
            long[] actual = AllocationMeasurement.Measure("native foliage control " + layout.Type.Name, Create, [Create]);
            GC.KeepAlive(held);
            Assert.Equal([layout.Bytes], actual);
        }
    }
}
