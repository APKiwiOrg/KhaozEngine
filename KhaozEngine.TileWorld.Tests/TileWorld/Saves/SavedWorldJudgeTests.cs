using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Every file of every save against the frozen engine, as Fixtures/SavedWorlds/README.md explains.</summary>
[Trait("Category", "Native")]
public sealed class SavedWorldJudgeTests(ITestOutputHelper output)
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SavedWorlds");
    static readonly string Wanted = Path.Combine(Fixtures, "wanted.tsv");

    public static TheoryData<string> Groups => [.. SaveScripts.Groups];

    [Theory]
    [MemberData(nameof(Groups))]
    public void Every_save_leaves_the_files_that_the_frozen_engine_leaves(string group)
    {
        using var scratch = new TempDir();
        var receipt = new SaveReceipt();
        SaveScripts.Run(group, receipt, scratch.Path, Path.Combine(AppContext.BaseDirectory, "Fixtures", "format1"));

        foreach (string open in receipt.Unavailable) output.WriteLine($"open on this system: {open}");
        Assert.Equal(OpenCases().Where(key => key.StartsWith(group + "/", StringComparison.Ordinal)).Order(StringComparer.Ordinal), receipt.Unavailable.Order(StringComparer.Ordinal));
        Assert.Empty(SaveReceipt.Stopped(receipt.Answers));

        (Dictionary<string, string> rows, SaveDifference[] files) = SaveComparison.TakeWantedFiles(receipt.Answers, receipt.WorldSaves, SaveComparison.ReadWantedFiles(Wanted));
        SaveDifference[] differences = [.. files, .. SaveComparison.Between(SaveComparison.ReadAnswers(Path.Combine(Fixtures, group + ".tsv")), SaveReceipt.ForFixture(rows),
            SaveComparison.ReadWanted(Wanted).Where(one => one.Key.StartsWith(group + "/", StringComparison.Ordinal)), receipt.Unavailable)];
        if (group == "walks" && differences.Length > 0)
            foreach (var row in receipt.Answers.Where(row => $"{row.Key}/".StartsWith($"{differences[0].Key}/", StringComparison.Ordinal))) output.WriteLine($"{row.Key}\t{row.Value}");
        Assert.True(differences.Length == 0, $"{differences.Length} rows differ, the first:\n{string.Join('\n', differences.Take(5))}");

        using var nativeScratch = new TempDir();
        var witness = new VersionedSaveWitness(receipt, nativeScratch.Path);
        var native = new SaveReceipt { Observer = witness.Watch, RecordUnreadableManifest = true };
        TilePendingSave.WithVersionWriterForTests(() =>
            SaveScripts.Run(group, native, nativeScratch.Path, Path.Combine(AppContext.BaseDirectory, "Fixtures", "format1")));
        var wanted = VersionedSaveJudge.ReadWanted(Path.Combine(Fixtures, "versioned-wanted", group + ".tsv"));
        VersionedSaveJudge.Compare(group, receipt, native, witness, wanted);
    }

    // What this system cannot build, said without asking the scripts: a case that drops out by mistake is a fault.
    static IEnumerable<string> OpenCases()
    {
        bool administrator = Environment.IsPrivilegedProcess;
        if (OperatingSystem.IsLinux()) foreach (string key in (string[])["stopped/a file that cannot be deleted after two were written", "stopped/the second region cannot be replaced"]) yield return key;
        if (OperatingSystem.IsWindows()) yield return "saving/rights of a new file";
        if (OperatingSystem.IsWindows() && !administrator) yield return "saving/a folder that is a link";
        if (OperatingSystem.IsWindows() || administrator) yield return "saving/over a manifest/that nobody may read";
        if (!OperatingSystem.IsWindows() && administrator)
            foreach (string key in (string[])["stopped/no file beside the regions can be written", "stopped/the old manifest cannot be replaced", "stopped/a file that cannot be deleted"]) yield return key;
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

    [Fact]
    public void A_file_with_the_name_of_another_one_counts_as_written()
    {
        using var scratch = new TempDir();
        var receipt = new SaveReceipt();
        SaveCase.Run(receipt, scratch.Path, "case", c =>
        {
            Directory.CreateDirectory(c.Folder("files"));
            foreach (string name in (string[])["a", "b", "c", "leftover"]) File.WriteAllText(Path.Combine(c.Folder("files"), name), name);
            string Way(string name) => Path.Combine(c.Folder("files"), name);
            c.Watch("rename", "files", () => File.Move(Way("leftover"), Way("a"), overwrite: true));
            c.Watch("swap", "files", () =>
            {
                File.Move(Way("b"), Way("between"));
                File.Move(Way("c"), Way("b"));
                File.Move(Way("between"), Way("c"));
            });
            c.Watch("nothing", "files", () => { });
        });
        string Row(string word, string name) => $"{word} {name.Length} {receipt.Digest(Encoding.UTF8.GetBytes(name))}";

        Assert.Equal(new Dictionary<string, string>
        {
            ["case/rename"] = "saved", ["case/rename/a"] = Row("written", "leftover"), ["case/rename/b"] = Row("left", "b"), ["case/rename/c"] = Row("left", "c"), ["case/rename/leftover"] = "deleted",
            ["case/swap"] = "saved", ["case/swap/a"] = Row("left", "leftover"), ["case/swap/b"] = Row("written", "c"), ["case/swap/c"] = Row("written", "b"),
            ["case/nothing"] = "saved", ["case/nothing/a"] = Row("left", "leftover"), ["case/nothing/b"] = Row("left", "c"), ["case/nothing/c"] = Row("left", "b"),
        }.OrderBy(row => row.Key, StringComparer.Ordinal), receipt.Answers);
    }

    [Fact]
    public void A_wanted_file_is_empty_new_once_and_left_alone_afterwards()
    {
        const string empty = "0 e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        using var scratch = new TempDir();
        string list = scratch.Sub("wanted.tsv");
        File.WriteAllText(list, "# why\n*/.lock\tno answer\tempty file\na\tleft\twritten\n");
        var candidate = new Dictionary<string, string>
        {
            ["first"] = "saved", ["first/world.json"] = "new", ["first/.lock"] = $"new {empty}",
            ["later"] = "saved", ["later/world.json"] = "written", ["later/.lock"] = $"left {empty}",
            ["again"] = "saved", ["again/world.json"] = "written", ["again/.lock"] = $"new {empty}",
            ["filled"] = "saved", ["filled/world.json"] = "new", ["filled/.lock"] = "new 1 0",
            ["gone"] = "saved", ["gone/world.json"] = "written", ["gone/.lock"] = "deleted",
            ["missing"] = "saved", ["missing/world.json"] = "new", ["missing/regions/.lock"] = $"new {empty}",
            ["refused"] = "refused", ["refused/world.json"] = "left",
            ["refused late"] = "refused", ["refused late/.lock"] = $"new {empty}",
            ["prefab"] = "saved", ["prefab/prefab.json"] = "new", ["prefab/.lock"] = $"new {empty}",
        };

        ObservedWorldSave[] saves =
        [
            new("first", "world", []), new("later", "world", [".lock"]), new("again", "world", []),
            new("filled", "another", []), new("gone", "world", [".lock"]), new("missing", "missing", []),
            new("refused", "refused", []), new("refused late", "late", [], AllowsLateRefusal: true),
        ];
        (Dictionary<string, string> rows, SaveDifference[] wrong) = SaveComparison.TakeWantedFiles(candidate, saves, SaveComparison.ReadWantedFiles(list));

        Assert.Equal(["again/.lock", "filled/.lock", "gone/.lock", "missing/.lock"], wrong.Select(one => one.Key).Order(StringComparer.Ordinal));
        Assert.Equal(["missing/regions/.lock", "prefab/.lock"], rows.Keys.Where(key => key.EndsWith(".lock", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(["a"], SaveComparison.ReadWanted(list).Select(one => one.Key));
    }
}
