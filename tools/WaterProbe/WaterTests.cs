using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace KhaozEngine.WaterProbe;

/// <summary>The two tests of issue 2337, started as the comparison step of the Windows Vulkan leg starts them.</summary>
internal static class WaterTests
{
    const string Class = "KhaozEngine.Tests.Gpu.WaterOpticsTriangleFullRenderGpuTests";
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(125);

    static readonly string[] Methods =
    [
        $"{Class}.FullSceneMode2MatchesAffineControlAndLiteralWetDryCoverage",
        $"{Class}.AlternatingKindsOnFocusedAndClipmapMatchIndependentControlInBothQueueOrders"
    ];

    internal static Answer Ask(string assembly, string folder, IReadOnlyDictionary<string, string?> mesa)
    {
        string modules = Directory.CreateDirectory(Path.Combine(folder, "modules")).FullName;
        var settings = new Dictionary<string, string?>(mesa)
        {
            ["KE_NATIVE_RENDER_TESTS"] = "1",
            ["KE_NATIVE_TESTS"] = "1",
            ["KE_GPU_TESTS"] = "1",
            ["KE_GRAPHICS_BACKEND"] = "vulkan-native",
            ["KE_VULKAN_REQUIRED"] = "1",
            ["KE_VULKAN_PIPELINE_CACHE"] = "off",
            ["KE_GOLDEN_EVIDENCE_DIR"] = Path.Combine(folder, "pictures"),
            ["KE_WATER_PROBE_MODULES"] = modules
        };
        if (OperatingSystem.IsWindows())
        {
            settings["KE_VULKAN_DEVICE"] = "llvmpipe";
            settings["KE_WINDOWS_VULKAN_TESTS"] = "1";
        }
        string filter = string.Join('|', Methods.Select(method => $"FullyQualifiedName={method}"));
        string[] arguments =
        [
            "test", assembly, "--filter", filter, "--results-directory", folder, "--logger", "trx;LogFileName=water.trx",
            "--logger", "console;verbosity=detailed", "--", "RunConfiguration.CaptureStandardOutput=true",
            "RunConfiguration.ForwardStandardOutput=true"
        ];
        var process = ProbeProcess.Run("dotnet", arguments, Path.Combine(folder, "tests.log"), Limit, settings);
        Console.WriteLine($"  {process.Time.TotalSeconds:F0} s, {process.Ending}");
        MesaReport.Print(process.Log);
        bool measured = Fingerprint.ReadModules(modules);
        Directory.Delete(modules, recursive: true);
        return Read(Path.Combine(folder, "water.trx"), process, measured);
    }

    static Answer Read(string results, ProbeProcess process, bool measured)
    {
        if (!File.Exists(results))
        {
            Console.WriteLine(string.Join('\n', process.Log.Split('\n').TakeLast(40)));
            return new(null, "no test results");
        }
        var rows = XDocument.Load(results).Descendants().Where(node => node.Name.LocalName == "UnitTestResult")
            .Select(node => (Name: (string)node.Attribute("testName")!, Outcome: (string)node.Attribute("outcome")!,
                Lines: node.Descendants().Where(part => part.Name.LocalName is "StdOut" or "Message")
                    .SelectMany(part => part.Value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .ToArray())).ToArray();
        foreach (var row in rows)
        {
            Console.WriteLine($"  {row.Outcome}: {row.Name.Split('.')[^1]}");
            foreach (string line in row.Lines) Console.WriteLine($"    {line}");
        }
        bool complete = Methods.All(method => rows.Count(row => row.Name == method) == 1)
            && rows.All(row => row.Outcome is "Passed" or "Failed");
        if (!complete || !measured) return new(null, complete ? "not the measured fragment" : "a test did not run");
        int failed = rows.Count(row => row.Outcome == "Failed");
        return new(failed == 0, failed == 0 ? "both passed" : $"{failed} of 2 failed");
    }
}
