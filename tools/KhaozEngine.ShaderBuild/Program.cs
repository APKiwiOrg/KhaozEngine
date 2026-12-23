using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.ShaderBuild;

internal static class Program
{
    private const string Usage =
        "usage: KhaozEngine.ShaderBuild --manifest <programs.json> --out <output.json> --pins <slangc.pins.json> [--slangc <path>] [--cache-dir <path>] [--strict-diagnostics true] [--module-dependencies <module-list.txt>]";

    private static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    /// <summary>Exit 0 on success, 1 for compiler, validator or strict diagnostics failure, 2 on any other refusal.</summary>
    internal static int Run(string[] args, TextWriter output, TextWriter error, Func<string, string?>? environment = null)
    {
        var options = ParseOptions(args);
        if (options is null
            || !options.TryGetValue("--manifest", out var manifest)
            || !options.TryGetValue("--out", out var bundle)
            || !options.TryGetValue("--pins", out var pinsPath)
            || options.GetValueOrDefault("--strict-diagnostics") is not (null or "true"))
        {
            error.WriteLine(Usage);
            return 2;
        }
        try
        {
            environment ??= Environment.GetEnvironmentVariable;
            var pins = SlangcPins.Load(pinsPath);
            var slangc = SlangcResolver.ResolveToolchain(
                pins,
                options.GetValueOrDefault("--slangc") ?? environment(SlangcResolver.OverrideVariable),
                SlangcResolver.DefaultCacheRoot(environment));
            if (options.TryGetValue("--module-dependencies", out var modules))
                SlangModuleDependencies.Write(manifest, modules, slangc.Executable, bundle);
            else
            {
                var cacheDirectory = options.GetValueOrDefault("--cache-dir");
                var stages = ShaderBundleBuilder.BuildToFile(manifest, slangc, pins.Version, environment, error, bundle,
                    cacheDirectory, cacheDirectory is null ? null : SharedStageStore.DefaultRoot(environment),
                    options.ContainsKey("--strict-diagnostics"));
                output.WriteLine(
                    $"Shader stages: {stages.Compiled} compiled, {stages.Project} from the project cache, {stages.Shared} from the shared cache");
            }
            output.WriteLine($"Wrote {bundle}");
            return 0;
        }
        catch (ShaderBuildException refusal)
        {
            error.WriteLine($"error {refusal.Failure}: {refusal.Message}");
            return refusal.Failure is ShaderBuildFailure.CompileFailed or ShaderBuildFailure.StrictDiagnostics ? 1 : 2;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
        {
            error.WriteLine($"error {problem.GetType().Name}: {problem.Message}");
            return 2;
        }
    }

    private static Dictionary<string, string>? ParseOptions(string[] args)
    {
        if (args.Length % 2 != 0)
            return null;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
            if (args[i] is not ("--manifest" or "--out" or "--pins" or "--slangc" or "--cache-dir" or "--strict-diagnostics"
                or "--module-dependencies")
                || !options.TryAdd(args[i], args[i + 1]))
                return null;
        return options;
    }
}
