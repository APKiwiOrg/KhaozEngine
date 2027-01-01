using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileOrdinalTests
{
    [NativeFact]
    public Task NativeMemberFoldMatchesOrdinalIgnoreCaseForEveryScalar() =>
        NativeTestProcess.Run(typeof(TileOrdinalTests).Assembly,
            new Dictionary<string, string?> { ["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1" }, null, "tile-ordinal");
}

internal static class TileTestProcess
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["tile-missing-library", var world])
            {
                TileLayerTests.CheckWithoutLibrary(world);
                return 0;
            }
            if (args is ["tile-save-busy", var destination])
            {
                TileWorldSaveTests.CheckBusy(destination);
                return 0;
            }
            if (args is ["map-window-oracle-fixtures", var fixtures])
            {
                MapReading.MapWindowOracleFixtures.Write(fixtures);
                return 0;
            }
            if (args.Length is 2 or 3 && args[0] == "map-window-oracle-validate")
            {
                MapReading.MapWindowOracleFixtures.ValidateGenerated(args[1], args.Length == 3 ? args[2] : null);
                return 0;
            }
            if (args is not ["tile-ordinal"]) return 2;
            Assert.Equal(10, Environment.Version.Major);
            Assert.Equal(CultureInfo.InvariantCulture, Assert.Single(CultureInfo.GetCultures(CultureTypes.AllCultures)));
            await CheckFold();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static async Task CheckFold()
    {
        const int scalarCount = 0x110000 - 0x800;
        var scalars = new StringBuilder();
        for (int value = 0; value <= 0x10ffff; value++)
            if (Rune.IsValid(value))
                scalars.Append(char.ConvertFromUtf32(value));

        string input = scalars.ToString();
        string folded = await FoldWithNativeReader(input);
        var classes = new Dictionary<string, Rune>(scalarCount, StringComparer.OrdinalIgnoreCase);
        var actual = folded.EnumerateRunes();
        int count = 0;
        foreach (Rune scalar in input.EnumerateRunes())
        {
            if (!actual.MoveNext())
                Assert.Fail($"Missing native result at U+{scalar.Value:X4}");
            string key = scalar.ToString();
            Rune result = actual.Current;
            if (scalar != result && !StringComparer.OrdinalIgnoreCase.Equals(key, result.ToString()))
                Assert.Fail($"U+{scalar.Value:X4} folded to unrelated U+{result.Value:X4}");
            if (!classes.TryAdd(key, result) && classes[key] != result)
                Assert.Fail($"U+{scalar.Value:X4} split an ordinal class into " +
                    $"U+{classes[key].Value:X4} and U+{result.Value:X4}");
            count++;
        }
        Assert.Equal(scalarCount, count);
        Assert.False(actual.MoveNext());
    }

    private static async Task<string> FoldWithNativeReader(string input)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            string executable = "khaoz_native_tiles_ordinal_fixture" + (OperatingSystem.IsWindows() ? ".exe" : "");
            File.WriteAllText(Path.Combine(directory.FullName, "scalars.utf8"), input);
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, executable))
            {
                UseShellExecute = false,
                WorkingDirectory = directory.FullName,
            }) ?? throw new InvalidOperationException("The ordinal fixture did not start.");
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            byte[] bytes = File.ReadAllBytes(Path.Combine(directory.FullName, "folded.utf8"));
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
