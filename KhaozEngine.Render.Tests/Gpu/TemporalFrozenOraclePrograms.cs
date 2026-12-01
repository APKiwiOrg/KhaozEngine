using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using D = KhaozEngine.Tests.Gpu.TemporalVisibilityFrozenDClosure;
using Fine = KhaozEngine.Tests.Gpu.TemporalDetailFrozenPrograms;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalFrozenOraclePrograms
{
    internal const string Artifact = "temporal-oracles.json.gz";
    internal const string Decision = "temporalFrozen.decision";
    static readonly Lazy<GpuShaderBundle> Bundle = new(Load);

    internal sealed record Input(string Id, string Variant, string Fragment, string? MetalFragment = null)
    {
        internal GpuShaderProgram Program => Bundle.Value.Get(Id, Variant);
        internal string Source(GpuBackendKind backend) =>
            backend == GpuBackendKind.MetalNative ? MetalFragment ?? Fragment : Fragment;
    }

    internal static IEnumerable<Input> Inputs()
    {
        yield return new Input(Decision, "", D.Decision);
        foreach (D.Role role in Enum.GetValues<D.Role>())
        {
            if (role is D.Role.Prepare or D.Role.DepthStore)
            {
                yield return Ordinary(role, TemporalResolvePrecision.Full, D.Lock.Precise);
                continue;
            }
            foreach (D.Lock release in Enum.GetValues<D.Lock>())
                foreach (TemporalResolvePrecision precision in Enum.GetValues<TemporalResolvePrecision>())
                    yield return Ordinary(role, precision, release);
        }
        foreach (Fine.Role role in Enum.GetValues<Fine.Role>())
        {
            yield return Detail(role, TemporalResolvePrecision.Full);
            if (role is Fine.Role.Classify or Fine.Role.Resolve)
                yield return Detail(role, TemporalResolvePrecision.Half);
        }
    }

    internal static Input Ordinary(D.Role role, TemporalResolvePrecision precision, D.Lock release)
    {
        bool fixedSource = role is D.Role.Prepare or D.Role.DepthStore;
        bool half = precision == TemporalResolvePrecision.Half;
        string variant = fixedSource ? "" : (release == D.Lock.Precise ? "d-" : "d-prime-") + (half ? "half" : "full");
        return new Input("temporalFrozen." + DName(role), variant, D.Fragment(role, half, release));
    }

    internal static Input Detail(Fine.Role role, TemporalResolvePrecision precision)
    {
        string variant = role is Fine.Role.Classify or Fine.Role.Resolve ? PrecisionName(precision) : "";
        string pass = role switch
        {
            Fine.Role.Classify => "classify",
            Fine.Role.Resolve => "resolve",
            Fine.Role.Update => "update",
            Fine.Role.DepthStore => "depth-store",
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };
        string source = Fine.Program(role, precision);
        string metal = Fine.MetalProgram(role, source);
        return new Input("temporalFrozen.fine-" + pass, variant, source,
            ReferenceEquals(source, metal) ? null : metal);
    }

    static string DName(D.Role role) => role switch
    {
        D.Role.Prepare => "prepare",
        D.Role.DepthStore => "depth-store",
        D.Role.Resolve => "resolve",
        D.Role.Accumulate => "accumulate",
        D.Role.AccumulateDisplay => "accumulate-display",
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    static string PrecisionName(TemporalResolvePrecision precision) =>
        precision == TemporalResolvePrecision.Half ? "half" : "full";

    internal static GpuShaderProgram DecisionProgram => Bundle.Value.Get(Decision);
    internal static string CapturedCompiler => Bundle.Value.SlangVersion;
    internal static IEnumerable<(string Id, string Variant)> Roster =>
        Bundle.Value.Programs.Select(program => (program.Id, program.Variant));

    static GpuShaderBundle Load()
    {
        using var file = File.OpenRead(TemporalFrozenOracleProvenance.FixturePath(Artifact));
        using var decompressed = new GZipStream(file, CompressionMode.Decompress);
        using var payload = new MemoryStream();
        decompressed.CopyTo(payload);
        var capture = TemporalFrozenOracleProvenance.Read();
        if (TemporalFrozenOracleProvenance.Sha256(payload.GetBuffer().AsSpan(0, checked((int)payload.Length))) != capture.PayloadSha256)
            throw new InvalidDataException($"The prebuilt temporal oracle payload in {Artifact} differs from its capture pin.");
        payload.Position = 0;
        return GpuShaderBundle.Load(payload, Artifact);
    }
}
