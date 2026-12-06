using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal;

/// <summary>Exact available GLSL and emitted MSL identity. MSL is source, never a native compiler artifact.</summary>
internal sealed record MetalShaderEvidence(MetalShaderStage Stage, string EntryPoint, string SourceSha256,
    string Msl, string Configuration)
{
    internal const string GlslEncoding = "glsl.utf8/1";
    internal const string BundleEncoding = "khaozengine.bundle-msl/1";

    internal GpuEffectiveDiagnosticConfiguration? Effective { get; init; }
    internal string CompileIdentity { get; init; } = MslCompilePin.Identity;

    /// <summary>The encoding <see cref="SourceSha256"/> was taken over.</summary>
    internal string SourceEncoding { get; init; } = GlslEncoding;

    internal static MetalShaderEvidence Capture(MetalMslStage stage, string glsl, GpuEffectiveDiagnosticConfiguration? effective = null,
        GpuShaderCompileOptions options = default)
    {
        string configuration = MslCompilePin.IdentityFor(stage.Stage, options) + ";" + SpirvFrontEndPin.IdentityFor(options) + ";"
            + MslCrossCompilePin.Identity + ";" + SpirvToolchainVersion.Identity + Observation(effective);
        return new(stage.Stage, stage.EntryPointName, GpuDiagnosticIdentityEncoding.Text(glsl, GlslEncoding).Sha256 ?? "", stage.Msl, configuration) { Effective = effective };
    }

    internal static MetalShaderEvidence Bundled(MetalMslStage stage, GpuShaderProgram program,
        GpuEffectiveDiagnosticConfiguration? effective, GpuShaderCompileOptions options)
        => Bundled(stage, program.Id, program.Variant, effective, MslCompilePin.IdentityFor(stage.Stage, options));

    internal static MetalShaderEvidence Bundled(MetalMslStage stage, GpuComputeProgram program,
        GpuEffectiveDiagnosticConfiguration? effective, bool fastMathEnabled)
        => Bundled(stage, program.Id, program.Variant, effective, MslCompilePin.IdentityFor(fastMathEnabled));

    static MetalShaderEvidence Bundled(MetalMslStage stage, string id, string variant,
        GpuEffectiveDiagnosticConfiguration? effective, string compileIdentity)
    {
        string configuration = compileIdentity
            + ";khaozengine.shader-bundle/1,program=" + EscapeBundleName(id) + ",variant=" + EscapeBundleName(variant)
            + Observation(effective);
        return new(stage.Stage, stage.EntryPointName, GpuDiagnosticIdentityEncoding.Text(stage.Msl, BundleEncoding).Sha256 ?? "",
            stage.Msl, configuration) { Effective = effective, SourceEncoding = BundleEncoding, CompileIdentity = compileIdentity };
    }

    static string EscapeBundleName(string value)
        => value.Replace("%", "%25", StringComparison.Ordinal)
            .Replace(",", "%2C", StringComparison.Ordinal)
            .Replace("=", "%3D", StringComparison.Ordinal)
            .Replace(";", "%3B", StringComparison.Ordinal)
            .Replace("|", "%7C", StringComparison.Ordinal);

    static string Observation(GpuEffectiveDiagnosticConfiguration? effective)
    {
        var validation = effective is null ? MetalValidationReader.Current() : default;
        return ";capture=none;reflection=none;nativeCompilerVersion=unavailable;debugLayer="
            + (effective?.DebugLayerEnabled ?? validation.DebugLayerArmed) + ";shaderValidation=" + (effective?.ValidationEnabled ?? validation.ShaderValidationArmed)
            + ";os=" + System.Environment.OSVersion.VersionString;
    }
}
