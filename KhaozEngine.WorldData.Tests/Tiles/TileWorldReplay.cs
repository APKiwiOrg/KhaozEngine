using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays a step whose payload lists worlds and then the queries that each of them answers.</summary>
internal static class TileWorldReplay
{
    /// <summary>The rows of each answer on one borrow, compared with the live document unless it is null.</summary>
    internal delegate List<TileRow[]> Answers(in TileVersionHold read, TileWorldDocument? live);

    internal static void PrepareRegions(TileWorldDocument document, int planeCount, IEnumerable<RegionCoord> keys)
    {
        var wanted = keys.ToHashSet();
        int planesInWorld = wanted.Count == 0 ? planeCount : Math.Max(1, planeCount);
        foreach (var (key, region) in document.Regions.ToArray())
            if (region.Planes.Length != planesInWorld || !wanted.Contains(key)) Assert.True(document.DetachRegion(key));
        document.PlaneCount = planesInWorld;
    }

    /// <summary>Answers every query against the live document at once, then again on each held version after preparing the later ones.</summary>
    internal static TileRowFrame Run<TWorld>(TileCommand command, TWorld[] worlds, Action<TileWorldDocument, TWorld> apply, Answers answer,
        Func<TileWorldCatalogs>? catalogs = null)
    {
        var rows = new List<TileRow[]>[worlds.Length];
        var document = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(document);
        Visit(0);
        return TileOracleTests.AssertRows(command, TileUnbuildableSteps.Rows(command, rows.SelectMany(world => world)));

        void Visit(int world)
        {
            if (world == worlds.Length) return;
            apply(document, worlds[world]);
            using var read = Read(document, catalogs?.Invoke());
            Assert.NotEmpty(answer(read, document));
            Visit(world + 1);
            rows[world] = answer(read, live: null);
        }
    }
}
