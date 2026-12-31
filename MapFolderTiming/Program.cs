using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

string native = Path.Combine(Environment.GetEnvironmentVariable("TIMING_NATIVE") ?? AppContext.BaseDirectory,
    OperatingSystem.IsWindows() ? "khaoz_map_folder_timing.exe" : "khaoz_map_folder_timing");
if (!OperatingSystem.IsWindows())
    File.SetUnixFileMode(native, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
(int X, int Z)[] worlds = [.. args.Select(size => size.Split('x')).Select(s => (Number(s[0]), Number(s[1])))];
if (worlds.Length == 0) worlds = [(10, 6), (40, 25), (70, 60)];
foreach (var (x, z) in worlds)
{
    string folder = Directory.CreateTempSubdirectory("map-folder-timing-").FullName;
    try
    {
        string map = Path.Combine(folder, "map"), size = $"{x} {z}";
        Console.WriteLine($"## {x} x {z} = {x * z} squares");
        Run($"write {map} {size} 200");
        // Three cold readings, each by a process of its own, then five warm rounds in one.
        for (int cold = 0; cold < 3; cold++)
        {
            Run($"forget {map}");
            Console.Write("cold ");
            Run($"read {map} {size} 1");
        }
        Console.WriteLine("warm");
        Run($"read {map} {size} 5");
    }
    finally
    {
        Directory.Delete(folder, true);
    }
}

static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

void Run(string words)
{
    // The program finds the public maps beside this one.
    using var process = Process.Start(new ProcessStartInfo(native, words) { WorkingDirectory = AppContext.BaseDirectory })!;
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException($"{words}: exit {process.ExitCode}");
}
