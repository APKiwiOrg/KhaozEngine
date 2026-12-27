namespace KhaozEngine.Tests.WorldData;

/// <summary>The frozen steps whose world has a layer of another length than a region or an empty object slot.</summary>
// No C# type holds such a world, so only test_tiles_trace and test_tiles_live replay these against the engine.
internal static class TileUnbuildableSteps
{
    internal static bool Contains(uint step) => step is
        7008 or 7009 or
        >= 14108 and <= 14111 or
        >= 15009 and <= 15011 or
        15100 or 15101 or 15204 or 15205 or 15304 or 15305 or
        16202 or 16203 or 16209 or 16301 or 16304 or
        18009 or 19005 or 19102 or 19104 or 19105 or
        20004 or 20105 or 20205 or 21100 or 21105 or
        22300 or 22406 or 24018;
}
