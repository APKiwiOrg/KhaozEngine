using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.ShaderBuild;

/// <summary>Compiles every program and variant a manifest lists into the bytes of one bundle.</summary>
public static class ShaderBundleBuilder
{
    /// <summary>Builds in a work folder of its own, so concurrent builds of several projects never share files.</summary>
    public static byte[] Build(string manifestPath, string slangc, string slangcVersion, Func<string, string?> environment, TextWriter diagnostics)
        => Build(manifestPath, slangc, slangcVersion, environment, diagnostics, RemoveWorkFolder);

    internal static StageCounts BuildToFile(
        string manifestPath, ResolvedSlangc slangc, string slangcVersion, Func<string, string?> environment, TextWriter diagnostics,
        string bundlePath, string? cacheDirectory, string? sharedCacheRoot, bool strictDiagnostics = false)
        => Build(manifestPath, slangc, slangcVersion, environment, diagnostics, RemoveWorkFolder, cacheDirectory, sharedCacheRoot,
            bytes => AtomicFile.WriteReplacing(bundlePath, bytes), strictDiagnostics).Stages;

    internal static byte[] Build(
        string manifestPath, string slangc, string slangcVersion, Func<string, string?> environment, TextWriter diagnostics,
        Action<string> removeWorkFolder)
        => Build(manifestPath, new ResolvedSlangc(slangc, ArchiveSha256: null), slangcVersion, environment, diagnostics,
            removeWorkFolder, cacheDirectory: null, sharedCacheRoot: null, publish: null).Bundle;

    private static (byte[] Bundle, StageCounts Stages) Build(
        string manifestPath, ResolvedSlangc slangc, string slangcVersion, Func<string, string?> environment, TextWriter diagnostics,
        Action<string> removeWorkFolder, string? cacheDirectory, string? sharedCacheRoot, Action<byte[]>? publish,
        bool strictDiagnostics = false)
    {
        var manifest = ShaderManifest.Load(manifestPath);
        var degree = ShaderVariantCompiler.GetDegree(environment);
        var validator = SpirvValidator.Find(environment);
        var work = Path.Combine(Path.GetTempPath(), $"khaozengine-shaderbuild-{Guid.NewGuid():N}");
        try
        {
            var sources = new StagedSlangSources(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, work);
            var stagedManifest = sources.ResolveProgramSources(manifest);
            using var cache = SlangStageCache.Open(cacheDirectory, sharedCacheRoot, sources, slangcVersion, slangc);
            var compiler = new SlangCompiler(slangc.Executable, sources, work, diagnostics, cache);
            var programs = ShaderVariantCompiler.Compile(stagedManifest, degree, diagnostics,
                (program, variant, buffered) => BuildVariant(compiler, validator, program, variant, buffered), strictDiagnostics);
            var bundle = BundleWriter.Write(slangcVersion, programs);
            publish?.Invoke(bundle);
            cache?.Prune();
            return (bundle, compiler.Counts);
        }
        finally
        {
            try
            {
                removeWorkFolder(work);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                // A scanner holding a file in the work folder must not replace the build's own result.
            }
        }
    }

    private static void RemoveWorkFolder(string work)
    {
        if (Directory.Exists(work))
            Directory.Delete(work, recursive: true);
    }

    private static BundleProgram BuildVariant(
        SlangCompiler compiler, string? validator, ManifestProgram program, ManifestVariant variant, TextWriter diagnostics)
    {
        try
        {
            return program.Stages switch
            {
                ManifestGraphicsStages graphics => BuildGraphics(compiler, validator, program, variant, graphics, diagnostics),
                ManifestComputeStage compute => BuildCompute(compiler, validator, program, variant, compute, diagnostics),
                _ => throw new InvalidOperationException("Unknown manifest stage shape."),
            };
        }
        catch (ShaderBuildException refusal) when (refusal.Variant is null)
        {
            string context = refusal.ProgramId is null
                ? $"Shader program '{program.Id}' variant '{variant.Name}'"
                : $"Variant '{variant.Name}'";
            throw new ShaderBuildException(
                refusal.Failure,
                $"{context}: {refusal.Message}",
                refusal.AssetUrl,
                refusal.OverrideVariable,
                refusal)
            {
                ProgramId = refusal.ProgramId ?? program.Id,
                Variant = variant.Name,
                Parameter = refusal.Parameter,
                EntryPoint = refusal.EntryPoint,
                Target = refusal.Target,
                Varying = refusal.Varying,
            };
        }
    }

    private static BundleGraphicsProgram BuildGraphics(SlangCompiler compiler, string? validator,
        ManifestProgram program, ManifestVariant variant, ManifestGraphicsStages graphics, TextWriter diagnostics)
    {
        var vertex = BuildStage(compiler, validator, program, graphics.Vertex, "vertex", variant, graphics.VertexPreciseMath, diagnostics);
        D3D11LinkageRules.RequireGraphicsBindings(vertex.Bindings);
        var fragment = BuildStage(compiler, validator, program, graphics.Fragment, "fragment", variant, preciseMath: false, diagnostics);
        D3D11LinkageRules.RequireGraphicsBindings(fragment.Bindings);
        if (!vertex.Bindings.SequenceEqual(fragment.Bindings))
            throw new ShaderBuildException(
                ShaderBuildFailure.ManifestInvalid, "The vertex and fragment reflection give different bindings.");
        if (variant.FragmentTargetDefines.Values.Any(defines => defines.Count != 0))
        {
            FragmentTargetReflection.RequireSameResources(graphics.Fragment, SlangTarget.Spirv, vertex.SpirvReflection, fragment.SpirvReflection);
            FragmentTargetReflection.RequireSameResources(graphics.Fragment, SlangTarget.Metal, vertex.MetalReflection, fragment.MetalReflection);
            FragmentTargetReflection.RequireSameResources(graphics.Fragment, SlangTarget.Hlsl, vertex.HlslReflection, fragment.HlslReflection);
            FragmentCarrierSignature.RequireAgreement(fragment.Code);
            FragmentTargetReflection.RequireSameVaryings(graphics.Fragment, fragment.SpirvReflection, fragment.MetalReflection, fragment.HlslReflection);
        }
        D3D11LinkageRules.RequireRegisters(vertex.Bindings);
        return new BundleGraphicsProgram(program.Id, variant.Name, vertex.Bindings, graphics.VertexPreciseMath, vertex.Code, fragment.Code);
    }

    private static BundleComputeProgram BuildCompute(SlangCompiler compiler, string? validator,
        ManifestProgram program, ManifestVariant variant, ManifestComputeStage compute, TextWriter diagnostics)
    {
        var built = BuildStage(compiler, validator, program, compute.Compute, "compute", variant, compute.ComputePreciseMath, diagnostics);
        var size = ComputeWorkgroupReflection.RequireAgreement(compute.Compute, built.SpirvReflection, built.MetalReflection, built.HlslReflection);
        D3D11LinkageRules.RequireRegisters(built.Bindings);
        return new BundleComputeProgram(program.Id, variant.Name, built.Bindings, compute.ComputePreciseMath, size, built.Code);
    }

    private static BuiltStage BuildStage(
        SlangCompiler compiler, string? validator, ManifestProgram program, string entryPoint, string stage, ManifestVariant variant,
        bool preciseMath, TextWriter diagnostics)
    {
        var source = program.Source;
        var spirv = compiler.Compile(source, entryPoint, stage, SlangTarget.Spirv, variant, preciseMath, diagnostics, validator);
        if (stage == "vertex")
            VertexInputFormats.RequireSpirv(spirv.Code, program.Id, variant.Name, entryPoint);
        if (stage is "vertex" or "fragment")
            D3D11LinkageRules.RequireVaryings(entryPoint, stage, spirv.Reflection);
        var metal = compiler.Compile(source, entryPoint, stage, SlangTarget.Metal, variant, preciseMath, diagnostics);
        if (stage == "vertex")
            VertexInputFormats.RequireReflectedInputs(metal.Reflection, program.Id, variant.Name, entryPoint, SlangTarget.Metal);
        var hlsl = compiler.Compile(source, entryPoint, stage, SlangTarget.Hlsl, variant, preciseMath, diagnostics);
        if (stage == "vertex")
            VertexInputFormats.RequireReflectedInputs(hlsl.Reflection, program.Id, variant.Name, entryPoint, SlangTarget.Hlsl);
        var msl = RequireEntryPoint(entryPoint, SlangTarget.Metal, metal.Text);
        var hlslText = RequireEntryPoint(entryPoint, SlangTarget.Hlsl, hlsl.Text);
        var bindings = SlangReflection.Join(program.Id, spirv.Reflection, metal.Reflection, hlsl.Reflection, entryPoint, variant.Name);
        return new BuiltStage(new BundleStage(entryPoint, spirv.Code, msl, hlslText), bindings,
            spirv.Reflection, metal.Reflection, hlsl.Reflection);
    }

    // slangc renames every SPIR-V entry point to main but keeps the declared name in MSL and HLSL unless it
    // collides with a target keyword, and the runtime compiles those by the declared name.
    private static string RequireEntryPoint(string entryPoint, SlangTarget target, string code)
        => Regex.IsMatch(code, $@"\b{entryPoint}\s*\(")
            ? code
            : throw new ShaderBuildException(
                ShaderBuildFailure.ManifestInvalid,
                $"slangc renamed entry point '{entryPoint}' in its {target} output. Choose a name the target does not reserve.");

    private sealed record BuiltStage(BundleStage Code, IReadOnlyList<BundleBinding> Bindings,
        string SpirvReflection, string MetalReflection, string HlslReflection);
}
