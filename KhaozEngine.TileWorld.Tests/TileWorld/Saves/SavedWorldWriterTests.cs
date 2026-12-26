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

        AssertComplete(native, receipt, NotTaken.Where(row => row.Key.StartsWith(group + "/", StringComparison.Ordinal)));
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
        foreach (string root in roots)
            foreach (string manifest in Directory.EnumerateFiles(root, TileWorldFile.ManifestFileName, SearchOption.AllDirectories))
                cases.Add($"worlds/{Path.GetRelativePath(root, Path.GetDirectoryName(manifest)!).Replace(Path.DirectorySeparatorChar, '.')}", c =>
                {
                    CopyWorld(Path.GetDirectoryName(manifest)!, c.World);
                    SaveScripts.AnyWorld(c);
                });
        if (roots.Length == 0) cases.Add("worlds/generated", c => SaveScripts.AnyWorld(c, SaveWorlds.Generated(9, 3, new(0, 0), new(1, 0), new(-1, 2))));
        cases.Run(scratch.Path);

        AssertComplete(native, receipt, []);
    }

    void AssertComplete(NativeWriterCheck native, SaveReceipt receipt, IEnumerable<KeyValuePair<string, string>> notTaken)
    {
        string[] written = [.. NativeWriterCheck.WrittenFiles(receipt.Answers)];
        output.WriteLine($"{native.Files.Count} of {written.Length} files compared, from {receipt.Answers.Values.Count(answer => answer == "saved")} finished saves, {native.Refused.Count} saves refused by both, {native.Skipped.Count} skipped, {native.NotTaken.Count} not taken");

        Assert.True(native.Problems.Count == 0, $"{native.Problems.Count} problems, the first:\n{string.Join('\n', native.Problems.Take(15))}");
        Assert.Equal(notTaken.OrderBy(row => row.Key, StringComparer.Ordinal), native.NotTaken.OrderBy(row => row.Key, StringComparer.Ordinal));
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
