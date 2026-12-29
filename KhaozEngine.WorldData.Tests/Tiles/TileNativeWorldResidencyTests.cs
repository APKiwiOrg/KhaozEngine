using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;
using static KhaozEngine.Tests.WorldData.TileResidencyReplay;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.ResidencyOracle;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileNativeWorldResidencyTests
{
    public static IEnumerable<object[]> Steps() => Cases().Select(command => new object[] { command.Step });

    [NativeTheory]
    [MemberData(nameof(Steps))]
    public void FrozenResidencyRowsReadBackFromPublishedVersions(uint step)
    {
        var command = Assert.Single(Cases(), item => item.Step == step);
        TileOracleTests.CheckFixture(command);
        var expected = TileRowCodec.EncodeFrame(step, TileOracleRunner.Portable(command));
        Assert.Null(TileRowCodec.FirstDifference(expected, Replay(command)));
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var world = TileNativeWorld.Of(source.Document);
        try
        {
            var (initial, initialFlags) = Manifest(world.Publish());
            Assert.Contains(initial.Regions.Zip(initialFlags), row =>
                row.First.Rx == A.Rx && row.First.Rz == A.Rz && row.Second == 0 && row.First.Hash is not null);
            Run(command, source);
            using var hold = world.Publish().Hold();
            var (manifest, flags) = Manifest(in hold);
            int slot = manifest.Regions.FindIndex(row => row.Rx == A.Rx && row.Rz == A.Rz);
            bool loaded = slot >= 0 && flags[slot] != 0;
            int? x = loaded ? Assert.Single(Region(in hold, A).Region.Markers).X : null;
            int? indexed = FrozenMarkerIndex(command.Step, manifest.Markers.SingleOrDefault(marker => marker.Name == "gate")?.X);
            string? hash = slot >= 0 ? manifest.Regions[slot].Hash : null;
            return TileRowCodec.EncodeFrame(command.Step, [
                new(2, TileFieldType.Bool, loaded ? 1u : 0u),
                new(4, TileFieldType.I32, (uint)x.GetValueOrDefault(), Present: x.HasValue),
                new(5, TileFieldType.I32, (uint)indexed.GetValueOrDefault(), Present: indexed.HasValue),
                TileRow.String(6, TileFieldType.Utf8, hash),
            ]);
        }
        finally { world.End(); }
    }
}
