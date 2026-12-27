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
    internal delegate List<TileRow[]> Answers(in TileNativeRead read, TileWorldDocument? live);

    /// <summary>Answers every query against the live document at once, then again on each world after the later ones are published.</summary>
    internal static TileRowFrame Run<TWorld>(TileCommand command, TWorld[] worlds, Action<TileWorldDocument, TWorld> apply, Answers answer,
        Func<TileWorldCatalogs>? catalogs = null)
    {
        var rows = new List<TileRow[]>[worlds.Length];
        var document = new TileWorldDocument();
        using var mirror = document.StartNativeMirror();
        Publish(0);
        return TileOracleTests.AssertRows(command, TileUnbuildableSteps.Rows(command, rows.SelectMany(world => world)));

        void Publish(int world)
        {
            if (world == worlds.Length) return;
            apply(document, worlds[world]);
            using var read = Read(document, catalogs?.Invoke());
            Assert.NotEmpty(answer(read, document));
            Publish(world + 1);
            rows[world] = answer(read, live: null);
        }
    }
}
