using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>The native writer against the managed one, over every save of the judge's scripts. Only these tests use it.</summary>
public sealed class SavedWorldWriterTests(ITestOutputHelper output)
{
    /// <summary>Saves of documents that the native store does not take, each with the reason. A row that it takes is a wrong row.</summary>
    static readonly Dictionary<string, string> NotTaken = new(StringComparer.Ordinal)
    {
        ["refused/a plane that is null/saved"] = nameof(TileLiveIssue.NullPlane),
    };

    static IEnumerable<KeyValuePair<string, string>> AllowedSkips(string group)
    {
        if (group == "refused")
        {
            yield return new("refused/arguments/no world", "missing doc");
            yield return new("refused/arguments/no folder", "missing directory");
            yield return new("refused/arguments/an empty folder name", "blank directory");
            yield return new("refused/arguments/a blank folder name", "blank directory");
            yield return new("refused/arguments/a file where the folder has to go", "filesystem write");
        }
        if (group == "prefabs")
        {
            yield return new("prefabs/made by hand/no prefab", "missing prefab");
            yield return new("prefabs/stopped/a folder where the file has to go", "filesystem write");
            yield return new("prefabs/stopped/a folder where the first copy has to go", "filesystem write");
        }
        if (group == "saving")
        {
            yield return new("saving/over a manifest/null regions/saved", "old region list");
            yield return new("saving/over a manifest/a null region/saved", "old region list");
        }
        if (group != "stopped") yield break;
        foreach (string when in (string[])["first", "later"])
            foreach (string where in (string[])["region -1 0", "region 0 0", "region 0 1", "region 1 0", "the manifest"])
                yield return new($"stopped/{when} save at {where}/stopped", "filesystem write");
        foreach (string name in (string[])["at a new region between two old ones", "at a region, with another one deleted", "behind a region that was removed and added again"])
            yield return new($"stopped/{name}/stopped", "filesystem write");
        if (OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
        {
            yield return new("stopped/no file beside the regions can be written/stopped", "filesystem write");
            yield return new("stopped/the old manifest cannot be replaced/stopped", "filesystem write");
            yield return new("stopped/a file that cannot be deleted/stopped", "filesystem deletion");
        }
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            yield return new("stopped/a file that cannot be deleted after two were written/stopped", "filesystem deletion");
            yield return new("stopped/the second region cannot be replaced/stopped", "filesystem write");
        }
    }

    public static TheoryData<string> Groups => [.. SaveScripts.Groups];

    [Theory]
    [Trait("Category", "Native")]
    [MemberData(nameof(Groups))]
    public void Native_code_writes_every_file_that_a_save_writes(string group)
    {
        using var scratch = new TempDir();
        var native = new NativeWriterCheck();
        var receipt = new SaveReceipt { Observer = native.Watch };
        SaveScripts.Run(group, receipt, scratch.Path, Path.Combine(AppContext.BaseDirectory, "Fixtures", "format1"));

        AssertComplete(native, receipt, NotTaken.Where(row => row.Key.StartsWith(group + "/", StringComparison.Ordinal)), AllowedSkips(group));
    }

    /// <summary>Native tests cannot reach the files here, so they have a copy.</summary>
    [Theory]
    [InlineData("prefab.json")]
    [InlineData("world/world.json")]
    [InlineData("world/regions/r_0_-1.json")]
    public void Native_tests_read_the_same_small_world(string file) => Assert.Equal(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SavedWorlds", "small", file)),
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeSavedWorlds", "small", file)));

    /// <summary>The same for each world below the folders in M5_WORLD, or for a generated one without them.</summary>
    [Fact]
    [Trait("Category", "Diagnostic")]
    public void Native_code_writes_every_file_of_a_supplied_world()
    {
        using var scratch = new TempDir();
        var native = new NativeWriterCheck();
        var receipt = new SaveReceipt { Observer = native.Watch };
        var cases = new SaveCases(receipt);
        string[] roots = (Environment.GetEnvironmentVariable("M5_WORLD") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < roots.Length; index++)
        {
            string root = roots[index];
            string prefix = roots.Length > 1 ? $"{index}." : "";
            foreach (string manifest in Directory.EnumerateFiles(root, TileWorldFile.ManifestFileName, SearchOption.AllDirectories))
                cases.Add($"worlds/{prefix}{Path.GetRelativePath(root, Path.GetDirectoryName(manifest)!).Replace(Path.DirectorySeparatorChar, '.')}", c =>
                {
                    CopyWorld(Path.GetDirectoryName(manifest)!, c.World);
                    SaveScripts.AnyWorld(c);
                });
        }
        if (roots.Length == 0) cases.Add("worlds/generated", c => SaveScripts.AnyWorld(c, SaveWorlds.Generated(9, 3, new(0, 0), new(1, 0), new(-1, 2))));
        cases.Run(scratch.Path);

        AssertComplete(native, receipt, [], []);
    }

    void AssertComplete(NativeWriterCheck native, SaveReceipt receipt, IEnumerable<KeyValuePair<string, string>> notTaken,
        IEnumerable<KeyValuePair<string, string>> allowedSkips)
    {
        string[] written = [.. NativeWriterCheck.WrittenFiles(receipt.Answers)];
        output.WriteLine($"{native.Files.Count} of {written.Length} files compared, from {receipt.Answers.Values.Count(answer => answer == "saved")} finished saves, {native.Refused.Count} saves refused by both, {native.Skipped.Count} skipped, {native.NotTaken.Count} not taken");

        Assert.True(native.Problems.Count == 0, $"{native.Problems.Count} problems, the first:\n{string.Join('\n', native.Problems.Take(15))}");
        Assert.Equal(notTaken.OrderBy(row => row.Key, StringComparer.Ordinal), native.NotTaken.OrderBy(row => row.Key, StringComparer.Ordinal));
        Assert.Equal(allowedSkips.OrderBy(row => row.Key, StringComparer.Ordinal), native.Skipped.OrderBy(row => row.Key, StringComparer.Ordinal));
        Assert.Empty(SaveReceipt.Stopped(receipt.Answers));
        string[] refused = [.. receipt.RefusedSaves.Order(StringComparer.Ordinal)];
        Assert.Equal(refused, native.Refused.Concat(native.Skipped.Keys)
            .Concat(native.NotTaken.Keys.Intersect(refused, StringComparer.Ordinal)).Order(StringComparer.Ordinal));
        foreach (var skipped in native.Skipped.OrderBy(row => row.Key, StringComparer.Ordinal))
            output.WriteLine($"Skipped {skipped.Key}: {skipped.Value}");
        Assert.NotEmpty(written);
        Assert.Equal(written.Where(file => !native.NotTaken.ContainsKey(NativeWriterCheck.StepOf(receipt.Answers, file))).Order(StringComparer.Ordinal),
            native.Files.Order(StringComparer.Ordinal));
    }

    static void CopyWorld(string from, string to)
    {
        foreach (string file in (string[])[TileWorldFile.ManifestPath(from), .. Directory.EnumerateFiles(Path.Combine(from, TileWorldFile.RegionsDirectoryName))])
        {
            string copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllBytes(copy, File.ReadAllBytes(file));
        }
    }
}
