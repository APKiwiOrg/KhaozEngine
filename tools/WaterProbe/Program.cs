using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.Gpu;

namespace KhaozEngine.WaterProbe;

/// <summary>Right, wrong or, without a value, not answered.</summary>
internal sealed record Answer(bool? Right, string Text)
{
    public override string ToString() => $"{(Right is { } right ? right ? "right" : "WRONG" : "NOT ANSWERED")}, {Text}";
}

internal static class Program
{
    static int Main(string[] arguments)
    {
        string? native = Environment.GetEnvironmentVariable("TIMING_NATIVE");
        string? output = Environment.GetEnvironmentVariable("TIMING_OUTPUT");
        if (string.IsNullOrEmpty(native) || string.IsNullOrEmpty(output))
        {
            Console.Error.WriteLine("Set TIMING_NATIVE to the folder of the native program and TIMING_OUTPUT to a folder for the results.");
            return 2;
        }
        output = Path.GetFullPath(output);
        string program = Path.Combine(Path.GetFullPath(native), OperatingSystem.IsWindows() ? "khaoz_water_draw.exe" : "khaoz_water_draw");
        string tests = Path.Combine(AppContext.BaseDirectory, "tests", "KhaozEngine.Render.Tests.dll");
        string data = Path.Combine(AppContext.BaseDirectory, "draw");

        Heading("processor");
        string processor = JsonSerializer.Serialize(ProcessorFacts.Read(), ProcessorFactsJson.Default.ProcessorFacts);
        Console.WriteLine($"  {processor}");
        if (OperatingSystem.IsWindows() && !Prepare(tests, output)) return 1;

        var answers = new Dictionary<string, Answer>();
        bool full = arguments.Contains("full");
        foreach (bool avx512 in new[] { true, false })
        {
            string way = avx512 ? "as it is" : "without AVX-512";
            var mesa = new Dictionary<string, string?>
            {
                ["MESA_SHADER_CACHE_DISABLE"] = "true",
                ["GALLIUM_DUMP_CPU"] = "true",
                ["GALLIUM_OVERRIDE_CPU_CAPS"] = avx512 ? null : "avx"
            };
            string Folder(string name) =>
                Directory.CreateDirectory(Path.Combine(output, avx512 ? name : $"{name}-without-avx512")).FullName;
            Heading($"the two tests, {way}");
            answers[$"tests {way}"] = WaterTests.Ask(tests, Folder("tests"), mesa);
            Heading($"the draw outside the engine, {way}");
            answers[$"draw {way}"] = DrawProgram.Ask(program, data, Folder("draw"), full, mesa);
        }

        Heading("answers");
        Console.WriteLine($"  processor: {processor}");
        foreach ((string question, Answer answer) in answers) Console.WriteLine($"  {question}: {answer}");
        Answer decided = answers["tests as it is"];
        Console.WriteLine(decided.Right switch
        {
            false => "  THIS MACHINE IS RED",
            true => "  this machine is green",
            _ => "  this machine gave no answer"
        });
        File.WriteAllText(Path.Combine(output, "answers.json"), JsonSerializer.Serialize(new
        {
            Processor = processor,
            Answers = answers.ToDictionary(item => item.Key, item => item.Value.ToString())
        }));
        return answers.Values.All(answer => answer.Right is not null) ? 0 : 1;
    }

    /// <summary>The Vulkan loader and the pinned driver, from the same script as in the Windows Vulkan leg.</summary>
    static bool Prepare(string tests, string output)
    {
        Heading("driver");
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "water-probe-vulkan")).FullName;
        string script = Path.Combine(AppContext.BaseDirectory, "setup", "scripts", "setup-windows-vulkan-leg.ps1");
        var process = ProbeProcess.Run("pwsh", ["-NoProfile", "-File", script, folder, "-SkipTestHostStage"],
            Path.Combine(output, "driver.log"), TimeSpan.FromSeconds(120), new Dictionary<string, string?>
            {
                ["KhaozNativeLibPath"] = Path.GetDirectoryName(tests),
                ["GITHUB_ENV"] = null
            }, folder);
        Console.WriteLine($"  {process.Time.TotalSeconds:F0} s, {process.Ending}");
        Console.WriteLine($"  {process.Log.Trim().ReplaceLineEndings("\n  ")}");
        return process.ExitCode == 0;
    }

    static void Heading(string text) => Console.WriteLine($"== {text}");
}
