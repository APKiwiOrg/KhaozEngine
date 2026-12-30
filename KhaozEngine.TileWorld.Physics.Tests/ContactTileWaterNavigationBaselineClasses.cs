using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using System;
using System.Linq;
using KhaozEngine.Locomotion;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.TileWorld.Physics;

// One class per world and drop setting, because xUnit runs the cases of one class one after another.
public sealed class CensusBankNoDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "census-bank", "no-drop");

public sealed class CensusBankDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "census-bank", "drop");

public sealed class CensusBankTerrainDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "census-bank", "terrain-drop");

public sealed class Shore1697NoDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "shore-1697", "no-drop");

public sealed class Shore1697DropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "shore-1697", "drop");

public sealed class Shore1697TerrainDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "shore-1697", "terrain-drop");

public sealed class DrawnBedSlopedNoDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "drawn-bed-sloped", "no-drop");

public sealed class DrawnBedSlopedDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "drawn-bed-sloped", "drop");

public sealed class DrawnBedSlopedTerrainDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "drawn-bed-sloped", "terrain-drop");

public sealed class DrawnBedLevelNoDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "drawn-bed-level", "no-drop");

public sealed class DrawnBedLevelDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "drawn-bed-level", "drop");

public sealed class DrawnBedLevelTerrainDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "drawn-bed-level", "terrain-drop");

public sealed class TerrainPoolNoDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "terrain-pool", "no-drop");

public sealed class TerrainPoolDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "terrain-pool", "drop");

public sealed class TerrainPoolTerrainDropNavigationBaselineTests(ITestOutputHelper output)
    : ContactTileWaterNavigationBaselineTests(output, "terrain-pool", "terrain-drop");

/// <summary>Holds the baseline classes to the cases of the recorded hashes and the pins.</summary>
public class ContactTileWaterNavigationBaselineCoverageTests
{
    [Fact]
    public void BaselineClassesCoverEveryPinnedCaseOnce()
    {
        var covered = typeof(ContactTileWaterNavigationBaselineTests).Assembly.GetTypes()
            .Where(type => type.IsPublic && !type.IsAbstract &&
                type.IsSubclassOf(typeof(ContactTileWaterNavigationBaselineTests)))
            .Select(type => (ContactTileWaterNavigationBaselineTests)Activator.CreateInstance(type, [null])!)
            .SelectMany(_ => ContactTileWaterNavigationBaselineTests.Modes().Select(row => (WaterTraversalMode)row[0]),
                (test, mode) => (World: test.BakeWorld, Mode: mode, Drops: test.DropSetting))
            .Order()
            .ToArray();

        Assert.Equal(ContactTileWaterNavigationBaselineTests.RecordedCases.Order(), covered);
        Assert.Equal(JoltTileWaterBakePins.Cases.Order(), covered);
    }
}
