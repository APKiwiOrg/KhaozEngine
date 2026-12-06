using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal static class SlangModuleDependencies
{
    internal static void Write(string manifestPath, string moduleList, string slangc, string outputPath)
    {
        var manifest = ShaderManifest.Load(manifestPath);
        var work = Directory.CreateTempSubdirectory("khaoz-shader-dependencies-");
        try
        {
            var sources = new StagedSlangSources(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, work.FullName);
            var stagedManifest = sources.ResolveProgramSources(manifest);
            var canonicalRoot = StagedSlangSources.CanonicalDirectory(new DirectoryInfo(sources.Root));
            var report = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var source in File.ReadLines(moduleList))
            {
                var relative = sources.RelativeSourcePath(source);
                if (relative is null)
                    throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid, $"Unknown Slang module '{source}'.")
                    { Parameter = source };

                var dependencies = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var defines in CompileDefines(stagedManifest, relative))
                    dependencies.UnionWith(ReadModule(slangc, work.FullName, sources, canonicalRoot, relative, defines));
                report.Add(Portable(relative), dependencies.ToArray());
            }
            AtomicFile.WriteReplacing(outputPath, JsonSerializer.SerializeToUtf8Bytes(report));
        }
        finally
        {
            try { work.Delete(recursive: true); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { }
        }
    }

    private static IEnumerable<IEnumerable<KeyValuePair<string, string>>> CompileDefines(ShaderManifest stagedManifest, string source)
    {
        var variants = stagedManifest.Programs.Where(program => program.Source == source)
            .SelectMany(program => program.Variants).ToArray();
        if (variants.Length == 0) yield return [];
        foreach (var variant in variants)
        {
            yield return variant.Defines;
            foreach (var targetDefines in variant.FragmentTargetDefines.Values)
                yield return variant.Defines.Concat(targetDefines);
        }
    }

    private static IEnumerable<string> ReadModule(string slangc, string work, StagedSlangSources sources,
        string canonicalRoot, string source, IEnumerable<KeyValuePair<string, string>> defines)
    {
        var output = Path.Combine(work, "reference.slang-module");
        var depfile = Path.Combine(work, "reference.d");
        File.Delete(depfile);
        var arguments = new List<string> { Portable(source), "-I", sources.Root, "-o", output, "-depfile", depfile };
        foreach (var define in defines.OrderBy(define => define.Key, StringComparer.Ordinal))
            arguments.AddRange(["-D", $"{define.Key}={define.Value}"]);

        try
        {
            var result = ToolProcess.Run(slangc, arguments, sources.Root);
            if (result.ExitCode != 0)
                throw new ShaderBuildException(ShaderBuildFailure.CompileFailed,
                    $"slangc could not report dependencies for '{source}':\n{(result.Error + result.Output).TrimEnd()}");
        }
        catch (Win32Exception problem)
        {
            throw new ShaderBuildException(ShaderBuildFailure.ToolchainMissing,
                $"Could not run slangc at {slangc}: {problem.Message}",
                overrideVariable: SlangcResolver.OverrideVariable, innerException: problem);
        }

        var paths = SlangDepfile.Read(depfile)?.Select(path => sources.RelativeDependencyPath(path, canonicalRoot)).ToArray();
        if (paths is null || paths.Any(path => path is null) || !paths.Contains(source, StringComparer.Ordinal))
            throw new ShaderBuildException(ShaderBuildFailure.CompileFailed,
                $"slangc did not report a complete dependency list inside the staged sources for '{source}'.");
        return paths.Where(path => path != source).Select(path => Portable(path!));
    }

    private static string Portable(string path) => path.Replace('\\', '/');
}
