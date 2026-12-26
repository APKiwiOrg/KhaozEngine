using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Every file of every save against the frozen engine. Fixtures/SavedWorlds/README.md says where the answers come from
/// and what to do with a difference.</summary>
public sealed class SavedWorldJudgeTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SavedWorlds");

    public static TheoryData<string> Groups => [.. SaveScripts.Groups];

    [Theory]
    [MemberData(nameof(Groups))]
    public void Every_save_leaves_the_files_that_the_frozen_engine_leaves(string group)
    {
        using var scratch = new TempDir();
        var receipt = new SaveReceipt();
        SaveScripts.Run(group, receipt, scratch.Path, Path.Combine(AppContext.BaseDirectory, "Fixtures", "format1"));

        SaveDifference[] differences = SaveComparison.Between(SaveComparison.ReadAnswers(Path.Combine(Fixtures, group + ".tsv")), SaveReceipt.ForFixture(receipt.Answers),
            SaveComparison.ReadWanted(Path.Combine(Fixtures, "wanted.tsv")).Where(one => one.Key.StartsWith(group + "/", StringComparison.Ordinal)), receipt.Unavailable);

        Assert.True(differences.Length == 0, $"{differences.Length} rows differ, the first:\n{string.Join('\n', differences.Take(5))}");
    }

    [Theory]
    [InlineData("world/world.json")]
    [InlineData("world/regions/r_0_-1.json")]
    [InlineData("prefab.json")]
    public void The_small_world_reads_like_the_frozen_one(string file)
    {
        using var scratch = new TempDir();
        TileWorldFile.Save(SaveWorlds.Small(), scratch.Sub("world"));
        TilePrefabFile.Save(SaveWorlds.SmallPrefab(), scratch.Sub("prefab.json"));

        Assert.Equal(File.ReadAllText(Path.Combine(Fixtures, "small", file)), File.ReadAllText(scratch.Sub(file)));
    }

    [Fact]
    public void A_difference_passes_only_when_it_is_wanted_and_comes()
    {
        var control = new Dictionary<string, string> { ["a"] = "left", ["b"] = "left", ["c"] = "left", ["open/x"] = "saved" };
        var candidate = new Dictionary<string, string> { ["a"] = "written", ["b"] = "written", ["c"] = "left", ["d"] = "new" };
        WantedDifference[] wanted = [new("b", "left", "written"), new("c", "left", "written"), new("d", "no answer", "new"), new("e", "left", "written")];

        Assert.Equal(["a", "c", "e"], SaveComparison.Between(control, candidate, wanted, ["open"]).Select(one => one.Key));
    }
}
