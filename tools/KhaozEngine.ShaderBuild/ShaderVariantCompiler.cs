using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace KhaozEngine.ShaderBuild;

internal static class ShaderVariantCompiler
{
    private const string JobsVariable = "KHAOZ_SHADER_BUILD_JOBS";

    public static int GetDegree(Func<string, string?> environment)
    {
        var value = environment(JobsVariable);
        if (value is null)
            return Math.Min(Environment.ProcessorCount, 4);
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var degree) && degree > 0)
            return degree;
        throw new ShaderBuildException(ShaderBuildFailure.InvalidParallelism,
            $"{JobsVariable} must be a positive integer.", overrideVariable: JobsVariable);
    }

    public static IReadOnlyList<BundleProgram> Compile(
        ShaderManifest manifest, int degree, TextWriter diagnostics,
        Func<ManifestProgram, ManifestVariant, TextWriter, BundleProgram> compile, bool strictDiagnostics = false)
    {
        var variants = manifest.Programs.SelectMany(
            program => program.Variants.Select(variant => (Program: program, Variant: variant))).ToArray();
        var results = new VariantResult[variants.Length];
        var newLine = diagnostics.NewLine;
        Parallel.For(0, variants.Length, new ParallelOptions { MaxDegreeOfParallelism = degree }, (index, loop) =>
        {
            var (program, variant) = variants[index];
            using var buffered = new StringWriter(CultureInfo.InvariantCulture) { NewLine = newLine };
            try
            {
                var built = compile(program, variant, buffered);
                if (strictDiagnostics && buffered.GetStringBuilder().Length != 0)
                    throw new ShaderBuildException(ShaderBuildFailure.StrictDiagnostics,
                        $"Shader program '{program.Id}' variant '{variant.Name}' emitted compiler diagnostics.")
                    { ProgramId = program.Id, Variant = variant.Name };
                results[index] = new VariantResult(built, buffered.ToString(), null);
            }
            catch (Exception problem)
            {
                results[index] = new VariantResult(null, buffered.ToString(), ExceptionDispatchInfo.Capture(problem));
                // Break still runs earlier iterations, which may carry the refusal a serial build would report.
                loop.Break();
            }
        });

        var programs = new BundleProgram[results.Length];
        for (var i = 0; i < results.Length; i++)
        {
            var result = results[i];
            if (result.Diagnostics.Length != 0)
                diagnostics.Write(result.Diagnostics);
            result.Failure?.Throw();
            programs[i] = result.Program!;
        }
        return programs;
    }

    private readonly record struct VariantResult(BundleProgram? Program, string Diagnostics, ExceptionDispatchInfo? Failure);
}
