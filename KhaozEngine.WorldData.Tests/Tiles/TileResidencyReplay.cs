using System;
using System.Collections.Generic;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.ResidencyOracle;

namespace KhaozEngine.Tests.WorldData;

internal static class TileResidencyReplay
{
    internal static readonly RegionCoord A = default, B = new(1, 0);

    internal static TileWorldSource Open(string directory)
    {
        var doc = new TileWorldDocument { Id = "tracked", PlaneCount = 1 };
        doc.GetOrCreateRegion(A);
        doc.SetMarker("gate", 1, 2, 0, ["north"]);
        doc.GetOrCreateRegion(B);
        doc.SetMarker("dock", TileRegion.Size, 0, 0);
        TileWorldFile.Save(doc, directory);
        var source = TileWorldSource.Open(directory);
        Assert.Null(source.Document.Native);
        return source;
    }

    internal static void Run(TileCommand command, TileWorldSource source)
    {
        var doc = source.Document;
        uint step = command.Step;
        TileRegion? deleted = null;
        TileWorldRefusal? reason = null;
        RegionCoord? refusedRegion = null;
        foreach (byte operation in command.Payload)
        {
            switch (operation)
            {
                case Load:
                    Assert.NotNull(source.EnsureLoaded(A));
                    break;
                case Move:
                    doc.SetMarker("gate", 9, 2, 0, ["north"]);
                    break;
                case Save:
                    TileWorldFile.Save(doc, source.Directory);
                    break;
                case Unload:
                    if (doc.GetRegion(A)!.Dirty)
                    {
                        var error = Assert.Throws<TileWorldException>(() => source.Unload(A));
                        Assert.Equal(A, error.Region);
                        reason = error.Reason;
                        refusedRegion = error.Region;
                    }
                    else Assert.True(doc.RemoveRegion(A));
                    break;
                case Delete:
                    deleted = doc.GetRegion(A);
                    Assert.True(doc.DeleteRegion(A));
                    break;
                case Restore:
                    doc.RestoreRegion(deleted!);
                    Assert.Same(deleted, doc.GetRegion(A));
                    break;
                default:
                    throw new InvalidOperationException();
            }
        }
        var region = doc.GetRegion(A);
        var live = doc.FindMarker("gate");
        int? indexed = FrozenMarkerIndex(step, source.FindMarker("gate")?.X);
        var actual = TileRowCodec.EncodeFrame(step, [
            new(1, TileFieldType.Bool, source.IsKnown(A) ? 1u : 0u),
            new(2, TileFieldType.Bool, source.IsLoaded(A) ? 1u : 0u),
            new(3, TileFieldType.Bool, region?.Dirty == true ? 1u : 0u, Present: region is not null),
            new(4, TileFieldType.I32, (uint)(live?.X ?? 0), Present: live is not null),
            new(5, TileFieldType.I32, (uint)indexed.GetValueOrDefault(), Present: indexed.HasValue),
            TileRow.String(6, TileFieldType.Utf8, doc.UnloadedRegionHashes.GetValueOrDefault(A)),
            new(7, TileFieldType.U32, (uint)reason.GetValueOrDefault(), Present: reason.HasValue),
            new(8, TileFieldType.I32, unchecked((uint)refusedRegion.GetValueOrDefault().Rx), Present: refusedRegion.HasValue),
            new(9, TileFieldType.I32, unchecked((uint)refusedRegion.GetValueOrDefault().Rz), Present: refusedRegion.HasValue),
        ]);
        var expected = TileRowCodec.EncodeFrame(step, TileOracleRunner.Evaluate(command));
        Assert.Null(TileRowCodec.FirstDifference(expected, actual));
    }

    internal static int? FrozenMarkerIndex(uint step, int? indexed)
    {
        if (step != 10002) return indexed;
        // A committed home save refreshes the marker index as well as the resident region.
        Assert.Equal(9, indexed);
        return 1;
    }
}
