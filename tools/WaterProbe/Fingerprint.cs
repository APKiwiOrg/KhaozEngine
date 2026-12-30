using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace KhaozEngine.WaterProbe;

/// <summary>Names a shader by its bytes.</summary>
internal static class Fingerprint
{
    internal const string MeasuredFragment = "aa011485da22e074f6ca3cfa1995c423b6c7f7b381ed6f17c6a86784e7f706c2";
    internal const string TodaysFragment = "7bf8887d3a5eac8364055990b6bd009023dbb6ea63fff6cf6eda868c6702cef6";
    internal const string WaterVertex = "b28787c2e0f0888e1e7baa57fe4add9eb3bc63975afefb581923aa106c1a159e";

    static readonly (string Hash, string Name)[] Known =
    [
        (MeasuredFragment, "triangle fragment as it was measured red"),
        (TodaysFragment, "triangle fragment of today's main"),
        (WaterVertex, "vertex shader of the flat and the focused grid")
    ];

    internal static string Of(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>Prints what a test process gave to the driver and says whether it was the measured fragment alone.</summary>
    internal static bool ReadModules(string folder)
    {
        string[] files = Directory.GetFiles(folder, "*.spv");
        var found = files.ToLookup(Of);
        Console.WriteLine($"  the test process gave the driver {files.Length} shader modules");
        foreach ((string hash, string name) in Known)
        {
            long size = found[hash].Select(path => new FileInfo(path).Length).FirstOrDefault();
            Console.WriteLine($"  {(size > 0 ? $"used, {size} bytes" : "not used")}: {name}, {hash}");
        }
        return found.Contains(MeasuredFragment) && !found.Contains(TodaysFragment);
    }
}
