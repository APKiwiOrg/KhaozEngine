using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Tests.Gpu;
using Microsoft.Win32;

namespace KhaozEngine.WaterProbe;

/// <summary>Draws the water frame with several lavapipe versions, one after the other on the same machine.</summary>
internal static class DriverVersions
{
    sealed record Driver(string Version, string Release, string Sha256)
    {
        internal string Uri => $"https://github.com/jakoch/rasterizers/releases/download/{Release}/lavapipe-x64-{Version}.zip";
    }

    const string Pinned = "25.2.5";
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(280);

    static readonly Driver[] Newer =
    [
        new("26.1.5", "20260730", "89a6af938bc6aa60989d468d1a7d5e05f443661ad210fb2e3b2f710834a87cdc"),
        new("26.2.4", "20261006", "dd6d69c0df698bacf6633711912e8eb1cf6e70b2796d46240c7ee3708e27a438"),
        new("25.3.3", "20260113", "86c93d210af71eecd77fcd1cc10af205298e5f26dbe5383548203470ddc9acec")
    ];

    static async Task<int> Main()
    {
        string native = Path.GetFullPath(Environment.GetEnvironmentVariable("TIMING_NATIVE")!);
        string output = Path.GetFullPath(Environment.GetEnvironmentVariable("TIMING_OUTPUT")!);
        string work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "water-drivers")).FullName;

        ProcessorFacts processor = ProcessorFacts.Read();
        Console.WriteLine($"== processor\n  {processor.Brand}, AVX-512 {processor.X86Features?.AVX512F}");
        if (OperatingSystem.IsWindows() && !SetUpPinned(native, output, work)) return 1;

        var answers = new List<string>();
        bool? control = Ask(Pinned, native, output, answers, withoutAvx512: false);
        bool wanted = processor.Brand?.Contains("8573C", StringComparison.Ordinal) == true;
        if (control is null) return Finish(processor, answers, 1);
        if (control.Value && !wanted) return Finish(processor, answers, 0);
        if (!OperatingSystem.IsWindows()) return Finish(processor, answers, 0);

        bool answered = true;
        foreach (Driver driver in Newer)
        {
            Register(await Fetch(driver, work));
            bool? right = Ask(driver.Version, native, output, answers, withoutAvx512: false);
            if (right == false) Ask(driver.Version, native, output, answers, withoutAvx512: true);
            answered &= right is not null;
        }
        return Finish(processor, answers, answered ? 0 : 1);
    }

    static int Finish(ProcessorFacts processor, List<string> answers, int status)
    {
        Console.WriteLine($"== answers\n  processor: {processor.Brand}");
        foreach (string answer in answers) Console.WriteLine($"  {answer}");
        return status;
    }

    /// <summary>True when every picture of a version is right, false when one is not, null without an answer.</summary>
    static bool? Ask(string version, string native, string output, List<string> answers, bool withoutAvx512)
    {
        string name = withoutAvx512 ? $"{version}-without-avx512" : version;
        Console.WriteLine($"== lavapipe {name}");
        string folder = Directory.CreateDirectory(Path.Combine(output, name)).FullName;
        string program = Path.Combine(native, OperatingSystem.IsWindows() ? "khaoz_water_draw.exe" : "khaoz_water_draw");
        string data = Path.Combine(AppContext.BaseDirectory, "draw");
        // The pinned version only shows whether this machine has the fault. A newer one draws every variant.
        string[] arguments = version == Pinned ? [data, folder] : [data, folder, "full"];
        var process = ProbeProcess.Run(program, arguments,
            Path.Combine(folder, "draw.log"), Limit, new Dictionary<string, string?>
            {
                ["MESA_SHADER_CACHE_DISABLE"] = "true",
                ["GALLIUM_DUMP_CPU"] = "true",
                ["GALLIUM_OVERRIDE_CPU_CAPS"] = withoutAvx512 ? "avx" : null
            });
        MesaReport.Print(process.Log);
        string[] lines = process.Log.Split('\n').Select(line => line.TrimEnd()).Where(line => !MesaReport.IsPartOf(line)).ToArray();
        foreach (string line in lines) Console.WriteLine($"  {line}");
        int Count(string verdict) => lines.Count(line => line.StartsWith($"  {verdict} picture.", StringComparison.Ordinal));
        (int right, int wrong, int neither) = (Count("right"), Count("wrong"), Count("neither"));
        string device = lines.FirstOrDefault(line => line.StartsWith("device ", StringComparison.Ordinal)) ?? "no device";
        string? result = lines.LastOrDefault(line => line.StartsWith("RESULT ", StringComparison.Ordinal));
        bool complete = result is not null && process.ExitCode == 0
            && (version == Pinned || !OperatingSystem.IsWindows() || device.Contains($"Mesa {version} ", StringComparison.Ordinal));
        answers.Add($"{name}: {(complete ? "" : "NOT ANSWERED, ")}{right} right, {wrong} wrong, {neither} neither, "
            + $"{process.Time.TotalSeconds:F0} s, {process.Ending}, {device}, {result}");
        return complete ? wrong + neither == 0 : null;
    }

    static bool SetUpPinned(string native, string output, string work)
    {
        Console.WriteLine($"== setup of {Pinned}");
        string script = Path.Combine(AppContext.BaseDirectory, "setup", "scripts", "setup-windows-vulkan-leg.ps1");
        var process = ProbeProcess.Run("pwsh", ["-NoProfile", "-File", script, Path.Combine(work, Pinned), "-SkipTestHostStage"],
            Path.Combine(output, "setup.log"), TimeSpan.FromSeconds(120), new Dictionary<string, string?>
            {
                ["KhaozNativeLibPath"] = native,
                ["GITHUB_ENV"] = null
            }, work);
        Console.WriteLine($"  {process.Ending}\n  {process.Log.Trim().ReplaceLineEndings("\n  ")}");
        return process.ExitCode == 0;
    }

    static async Task<string> Fetch(Driver driver, string work)
    {
        string folder = Path.Combine(work, driver.Version);
        using var client = new HttpClient();
        byte[] archive = await client.GetByteArrayAsync(driver.Uri);
        string hash = Convert.ToHexStringLower(SHA256.HashData(archive));
        if (hash != driver.Sha256) throw new InvalidDataException($"{driver.Uri} has the hash {hash}");
        ZipFile.ExtractToDirectory(new MemoryStream(archive), folder);
        string manifest = Path.Combine(folder, "lavapipe.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            file_format_version = "1.0.0",
            ICD = new { library_path = Path.Combine(folder, "bin", "vulkan_lvp.dll"), api_version = "1.3.0" }
        }));
        return manifest;
    }

    /// <summary>An elevated Vulkan loader takes its drivers from the registry alone.</summary>
    [SupportedOSPlatform("windows")]
    static void Register(string manifest)
    {
        using RegistryKey key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Khronos\Vulkan\Drivers");
        foreach (string name in key.GetValueNames()) key.DeleteValue(name);
        key.SetValue(manifest, 0, RegistryValueKind.DWord);
    }
}
