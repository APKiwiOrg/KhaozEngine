using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Draws the bundled visibility probes and the independent D oracle over the same cases.</summary>
internal sealed class TemporalVisibilityEquivalenceProbe : IDisposable
{
    /// <summary>The bits of a case. The first <see cref="ClassifierFlags"/> are the classifier program's own, in its
    /// bit order. The rest are joined from the D and production programs' outputs.</summary>
    internal enum Flag
    {
        PredictedFast, PredictedSlowEdge, PredictedSlowDeviation, PredictedSlowBorder, PredictedSlowBinade,
        PredictedRangeSkip,
        RangeSkipNearMarginBelow, RangeSkipNearMarginAbove, EdgeCentre, CornerCentre, NearIntegerFraction, NaN,
        PositiveInfinity, NegativeInfinity, Background, CurrentToleranceExact, CurrentToleranceUlp,
        PreviousToleranceExact, PreviousToleranceUlp, EmptyHistory, FastNonFiniteNeighbour, FastNonFiniteStored,
        DValid, DRelease, NewComputed, NewRelease, DecisionMismatch, ValidityMismatch, ChangeMismatch, Written,
        RangeSkipMeetsRelease, NearThresholdAbove, NearThresholdBelow, ReportedFast, ReportedSlow, ReportedRangeSkip,
        ReportedSlowBinade, ReportedPathMismatch,
    }

    /// <summary>How many of <see cref="Flag"/>'s bits the classifier program sets.</summary>
    internal const int ClassifierFlags = (int)Flag.FastNonFiniteStored + 1;

    // The original D oracle consumes the same stored case inputs as the bundled probes.
    const string Header = @"
layout(set=0,binding=0) uniform texture2D SceneDepth;
layout(set=0,binding=1) uniform texture2D MotionTex;
layout(set=0,binding=2) uniform texture2D PrevDepth;
layout(set=0,binding=3) uniform texture2D KeyShadowVisibility;
layout(set=0,binding=4) uniform texture2D PreviousKeyShadowVisibility;
layout(set=0,binding=5) uniform sampler LinearClamp;
layout(set=0,binding=6) uniform Probe { vec4 CurrentDepth; vec4 Sizes; vec4 Jitter; vec4 PreviousJitter; vec4 Seed; };
layout(set=0,binding=7) uniform texture2D CaseUvX;
layout(set=0,binding=8) uniform texture2D CaseUvY;
layout(set=0,binding=9) uniform texture2D CasePreviousUvX;
layout(set=0,binding=10) uniform texture2D CasePreviousUvY;
layout(set=0,binding=11) uniform texture2D CaseCentre;
layout(set=0,binding=12) uniform texture2D CaseExpectedDepth;
";

    // The case, as every program holds it.
    const string CaseStructGlsl = @"
struct VisibilityCase { vec2 uv; ivec2 centre; vec2 previousUv; float expectedDepth; };
";

    const string ReadCaseGlsl = @"
VisibilityCase readCase(ivec2 f) {
    VisibilityCase c;
    c.uv = vec2(texelFetch(sampler2D(CaseUvX, LinearClamp), f, 0).r, texelFetch(sampler2D(CaseUvY, LinearClamp), f, 0).r);
    c.previousUv = vec2(texelFetch(sampler2D(CasePreviousUvX, LinearClamp), f, 0).r,
        texelFetch(sampler2D(CasePreviousUvY, LinearClamp), f, 0).r);
    int packed = int(texelFetch(sampler2D(CaseCentre, LinearClamp), f, 0).r);
    c.centre = ivec2(packed % 4096, packed / 4096);
    c.expectedDepth = texelFetch(sampler2D(CaseExpectedDepth, LinearClamp), f, 0).r;
    return c;
}
";

    // D's program: D's helper as it shipped, alone with the case.
    const string DMain = @"
layout(location=0) out float oFlags;
layout(location=1) out float oChange;
void main() {
    VisibilityCase c = readCase(ivec2(gl_FragCoord.xy));
    float change = 0.0;
    bool valid = temporalVisibilityChange(c.uv, c.centre, ivec2(Sizes.xy) - 1, c.previousUv, c.expectedDepth, change);
    bool release = valid && abs(change) > VisibilityReleaseThreshold;
    oFlags = float((valid ? 1u : 0u) | (release ? 2u : 0u));
    oChange = change;
}
";

    static readonly string[] CaseTargets =
        ["CaseUvX", "CaseUvY", "CasePreviousUvX", "CasePreviousUvY", "CaseCentre", "CaseExpectedDepth"];

    const int CentreTarget = 4;

    static string Program(string body) => "#version 450\n" + Header + ShaderSources.TemporalCommonGlsl
        + ShaderSources.TemporalResolveTuningGlsl + body;

    /// <summary>Frozen D alone, its helper as it shipped.</summary>
    internal static string DSource => Program(TemporalVisibilityFrozenD.VisibilityGlsl + CaseStructGlsl + ReadCaseGlsl
        + DMain);

    readonly GpuDeviceContext _gpu = GpuDeviceContext.CreateHeadless();
    readonly List<IDisposable> _owned = [];
    readonly IGpuResourceLayout _caseLayout, _layout;
    readonly Pass _case, _d, _production, _classifier, _unruled;
    readonly Pass? _legacyD, _materializedD;
    readonly IGpuBuffer _uniforms;
    readonly IGpuTexture[] _caseTargets;
    internal IGpuDevice Device => _gpu.GpuDevice;
    internal readonly int Size;

    sealed record Pass(string Name, IGpuShaderSet Shaders, IGpuPipeline Pipeline, IGpuFramebuffer Framebuffer, IGpuTexture[] Targets);

    /// <summary>A probe drawing <paramref name="hardwareSize"/> squared cases a draw, or
    /// <paramref name="softwareSize"/> squared on a software adapter.</summary>
    internal TemporalVisibilityEquivalenceProbe(int hardwareSize, int softwareSize,
        string decisionVariant = "", bool qualifyFrozenD = false, bool slowOnly = false,
        Action<IGpuDevice>? beforeShader = null)
    {
        try
        {
            Size = Device.Diagnostics.SoftwareAdapter == true ? softwareSize : hardwareSize;
            IGpuResourceFactory f = Device.Factory;
            _uniforms = Own(f.CreateBuffer(new GpuBufferDescription(80, GpuBufferUsage.UniformBuffer)));
            _caseLayout = Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("PrevDepth", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("LinearClamp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Probe", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment))));
            var elements = new List<GpuResourceLayoutElement>();
            foreach (string name in new[] { "SceneDepth", "MotionTex", "PrevDepth", "KeyShadowVisibility", "PreviousKeyShadowVisibility" })
                elements.Add(new(name, GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment));
            elements.Add(new("LinearClamp", GpuResourceKind.Sampler, GpuShaderStages.Fragment));
            elements.Add(new("Probe", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment));
            foreach (string name in CaseTargets) elements.Add(new(name, GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment));
            _layout = Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(elements.ToArray())));
            beforeShader?.Invoke(Device);
            _case = MakeBundled("case", _caseLayout, CaseTargets.Length);
            _caseTargets = _case.Targets;
            _d = MakePass("translated D", TemporalFrozenOraclePrograms.DecisionProgram, _layout, 2, f);
            if (qualifyFrozenD)
            {
                _legacyD = MakeOriginalDecision("legacy D", DSource);
                _materializedD = MakeOriginalDecision("materialized D", TemporalVisibilityFrozenDClosure.Decision);
            }
            _production = MakeBundled(slowOnly ? "decisionSlow" : "decision", _layout, 2, decisionVariant);
            _classifier = MakeBundled("classifier", _layout, 2);
            _unruled = MakeBundled("unruled", _layout, 2);
        }
        catch
        {
            GpuFixtureRollback.Release(_gpu, _owned);
            throw;
        }
    }

    Pass MakeBundled(string role, IGpuResourceLayout layout, int targets, string variant = "") =>
        MakePass(role, TemporalVisibilityProbePrograms.Program(role, variant), layout, targets, Device.Factory);

    Pass MakeOriginalDecision(string name, string source)
    {
        var input = new TemporalFrozenOraclePrograms.Input(TemporalFrozenOraclePrograms.Decision, "", source);
        using var original = new TemporalFrozenOracleDraws().UseOn(Device, [input], original: true);
        return MakePass(name, input.Program, _layout, 2, original.Factory);
    }

    Pass MakePass(string name, GpuShaderProgram program, IGpuResourceLayout layout, int targets, IGpuResourceFactory f)
    {
        var textures = new IGpuTexture[targets];
        for (int i = 0; i < targets; i++)
            textures[i] = Own(f.CreateTexture(GpuTextureDescription.Texture2D((uint)Size, (uint)Size,
                GpuPixelFormat.R32Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled)));
        IGpuFramebuffer framebuffer = Own(f.CreateFramebuffer(null, textures));
        IGpuShaderSet shaders = Own(f.CreateShaders(program));
        IGpuPipeline pipeline = Own(f.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = Enumerable.Repeat(GpuBlendAttachment.OverrideBlend, targets).ToArray(),
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout],
            ShaderSet = shaders,
            VertexLayouts = [],
            Outputs = framebuffer.Outputs,
        }));
        return new Pass(name, shaders, pipeline, framebuffer, textures);
    }

    T Own<T>(T resource) where T : IDisposable { _owned.Add(resource); return resource; }

    /// <summary>The textures of one internal size, uploaded once for every draw at that size.</summary>
    internal sealed class Textures(IGpuDevice device, TemporalVisibilityEquivalenceInputs inputs) : IDisposable
    {
        internal readonly TemporalVisibilityEquivalenceInputs Inputs = inputs;
        internal readonly IGpuTexture Depth = Upload(device, inputs, GpuPixelFormat.R32Float, inputs.Depth);
        internal readonly IGpuTexture Motion = Upload(device, inputs, GpuPixelFormat.R16G16Float, inputs.Motion);
        internal readonly IGpuTexture PreviousDepth = Upload(device, inputs, GpuPixelFormat.R32Float, inputs.PreviousDepth);
        internal readonly IGpuTexture Current = Upload(device, inputs, inputs.Current);
        internal readonly IGpuTexture Previous = Upload(device, inputs, inputs.Previous);

        static IGpuTexture Create(IGpuDevice device, TemporalVisibilityEquivalenceInputs inputs, GpuPixelFormat format)
            => device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)inputs.Width, (uint)inputs.Height,
                format, GpuTextureUsage.Sampled));

        static IGpuTexture Upload(IGpuDevice device, TemporalVisibilityEquivalenceInputs inputs, GpuPixelFormat format,
            float[] values)
        {
            IGpuTexture texture = Create(device, inputs, format);
            TemporalTextureIo.Upload(device, texture, values);
            return texture;
        }

        static IGpuTexture Upload(IGpuDevice device, TemporalVisibilityEquivalenceInputs inputs, byte[] bytes)
        {
            IGpuTexture texture = Create(device, inputs, GpuPixelFormat.R8UNorm);
            device.UpdateTexture(texture, bytes, 0, 0, (uint)inputs.Width, (uint)inputs.Height);
            return texture;
        }

        public void Dispose()
        {
            Depth.Dispose();
            Motion.Dispose();
            PreviousDepth.Dispose();
            Current.Dispose();
            Previous.Dispose();
        }
    }

    /// <summary>One draw's outputs, one value per case, rows top to bottom. The unruled program's outputs are empty
    /// unless the draw asked for them.</summary>
    internal sealed record Outputs(float[] Centre, float[] DFlags, float[] DChange, float[] NewFlags, float[] NewChange,
        float[] ClassLow, float[] ClassHigh, float[] UnruledFlags, float[] UnruledChange);

    /// <summary>One draw: every fragment of the target one case, at a display size, a jitter pair and a seed. The case
    /// pass runs first, then D, production and the classifier, each its own program. A binade draw places the
    /// centres on power-of-two columns and rows, and also runs the decision without the binade rule.</summary>
    internal Outputs Run(Textures textures, Vector2 display, Vector2 jitter, Vector2 previousJitter, int seed,
        bool binade = false, string expectedDecisionVariant = "", bool expectSlowOnly = false)
    {
        float[] uniforms = [0, 0, 1, 0, textures.Inputs.Width, textures.Inputs.Height, display.X, display.Y,
            jitter.X, jitter.Y, 1, 1, previousJitter.X, previousJitter.Y, 1, 0, seed, binade ? 1 : 0, 0, 0];
        Device.UpdateBuffer(_uniforms, 0, uniforms);
        using IGpuResourceSet caseSet = Device.Factory.CreateResourceSet(new GpuResourceSetDescription(_caseLayout,
            textures.PreviousDepth, Device.LinearSampler, _uniforms));
        var resources = new List<IGpuBindableResource>
        {
            textures.Depth, textures.Motion, textures.PreviousDepth, textures.Current, textures.Previous,
            Device.LinearSampler, _uniforms,
        };
        resources.AddRange(_caseTargets);
        using IGpuResourceSet set = Device.Factory.CreateResourceSet(new GpuResourceSetDescription(_layout,
            resources.ToArray()));
        Draw(_case, caseSet, FixtureIdentity("case"));
        Draw(_d, set, TemporalDecisionDrawIdentity.Bundled(Device.Backend, TemporalFrozenOraclePrograms.DecisionProgram));
        float[] dFlags = TemporalTextureIo.Read(Device, _d.Targets[0]);
        float[] dChange = TemporalTextureIo.Read(Device, _d.Targets[1]);
        if (_legacyD is not null && _materializedD is not null)
        {
            Draw(_materializedD, set, TemporalDecisionDrawIdentity.Legacy(Device.Backend,
                TemporalVisibilityFrozenDClosure.FullscreenVertex, TemporalVisibilityFrozenDClosure.Decision));
            float[] frozenFlags = TemporalTextureIo.Read(Device, _materializedD.Targets[0]);
            float[] frozenChange = TemporalTextureIo.Read(Device, _materializedD.Targets[1]);
            Assert.NotSame(_materializedD.Pipeline, _legacyD.Pipeline);
            Draw(_legacyD, set, TemporalDecisionDrawIdentity.Legacy(Device.Backend, ShaderSources.FullscreenVert, DSource));
            Assert.Equal(TemporalTextureIo.Read(Device, _legacyD.Targets[0]), frozenFlags);
            float[] legacyChange = TemporalTextureIo.Read(Device, _legacyD.Targets[1]);
            Assert.True(MemoryMarshal.AsBytes(legacyChange.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(frozenChange.AsSpan())),
                "The materialized D decision changed the legacy oracle's change bits.");
            TemporalHistorySample.Exact(seed, "translated D decision flags", frozenFlags, dFlags);
            TemporalHistorySample.Exact(seed, "translated D signed change", frozenChange, dChange);
        }
        Draw(_production, set, FixtureIdentity(expectSlowOnly ? "decisionSlow" : "decision", expectedDecisionVariant));
        Draw(_classifier, set, FixtureIdentity("classifier"));
        if (binade) Draw(_unruled, set, FixtureIdentity("unruled"));
        return new Outputs(TemporalTextureIo.Read(Device, _caseTargets[CentreTarget]),
            dFlags, dChange,
            TemporalTextureIo.Read(Device, _production.Targets[0]), TemporalTextureIo.Read(Device, _production.Targets[1]),
            TemporalTextureIo.Read(Device, _classifier.Targets[0]), TemporalTextureIo.Read(Device, _classifier.Targets[1]),
            binade ? TemporalTextureIo.Read(Device, _unruled.Targets[0]) : [],
            binade ? TemporalTextureIo.Read(Device, _unruled.Targets[1]) : []);

        TemporalDecisionDrawIdentity FixtureIdentity(string stage, string variant = "") =>
            TemporalDecisionDrawIdentity.Bundled(Device.Backend, TemporalVisibilityProbePrograms.Program(stage, variant));
    }

    void Draw(Pass pass, IGpuResourceSet set, TemporalDecisionDrawIdentity expected)
    {
        using IGpuCommandList commands = Device.Factory.CreateCommandList();
        var draw = new RecordingGpuCommandList(commands) { Steps = [] };
        using (GpuRecording.Open(Device, draw, nameof(TemporalVisibilityEquivalenceProbe) + " " + pass.Name))
        {
            draw.SetFramebuffer(pass.Framebuffer);
            for (uint t = 0; t < pass.Targets.Length; t++) draw.ClearColorTarget(t, new Color(-1f, -1f, -1f, -1f));
            draw.SetPipeline(pass.Pipeline);
            draw.SetGraphicsResourceSet(0, set);
            draw.Draw(3);
        }
        Device.Submit(commands);
        Device.WaitForIdle();
        var submitted = Assert.Single(draw.Steps!);
        Assert.Same(pass.Framebuffer, submitted.Framebuffer);
        Assert.Same(pass.Pipeline, submitted.Pipeline);
        Assert.Same(set, submitted.Set0);
        expected.Require(Device.Backend, pass.Shaders, submitted.Pipeline!);
    }

    /// <summary>Case <paramref name="i"/>'s <see cref="Flag"/> bits from one draw's outputs: the classifier's own,
    /// D's and production's results, their comparison, and the classifier's prediction against both.</summary>
    internal static ulong Combine(Outputs o, int i)
    {
        static ulong Bit(Flag flag) => 1UL << (int)flag;
        bool written = o.Centre[i] >= 0f && o.DFlags[i] >= 0f && o.NewFlags[i] >= 0f && o.ClassLow[i] >= 0f
            && o.ClassHigh[i] >= 0f;
        if (!written) return 0;
        ulong bits = (ulong)o.ClassLow[i] | ((ulong)o.ClassHigh[i] << 16) | Bit(Flag.Written);
        uint d = (uint)o.DFlags[i], p = (uint)o.NewFlags[i];
        bool dValid = (d & 1) != 0, dRelease = (d & 2) != 0, computed = (p & 1) != 0, release = (p & 2) != 0;
        bool fast = (p & 4) != 0, slow = (p & 8) != 0, skip = (p & 16) != 0, binade = (p & 32) != 0;
        if (dValid) bits |= Bit(Flag.DValid);
        if (dRelease) bits |= Bit(Flag.DRelease);
        if (computed) bits |= Bit(Flag.NewComputed);
        if (release) bits |= Bit(Flag.NewRelease);
        if (fast) bits |= Bit(Flag.ReportedFast);
        if (slow) bits |= Bit(Flag.ReportedSlow);
        if (skip) bits |= Bit(Flag.ReportedRangeSkip);
        if (binade) bits |= Bit(Flag.ReportedSlowBinade);
        if (dRelease != release) bits |= Bit(Flag.DecisionMismatch);
        if ((computed && !dValid) || (dValid && !computed && !skip)) bits |= Bit(Flag.ValidityMismatch);
        if (computed && dValid && BitConverter.SingleToUInt32Bits(o.DChange[i]) != BitConverter.SingleToUInt32Bits(o.NewChange[i]))
            bits |= Bit(Flag.ChangeMismatch);
        bool predictedFast = (bits & Bit(Flag.PredictedFast)) != 0, predictedSkip = (bits & Bit(Flag.PredictedRangeSkip)) != 0;
        bool predictedBinade = (bits & Bit(Flag.PredictedSlowBinade)) != 0;
        if (predictedSkip && dRelease) bits |= Bit(Flag.RangeSkipMeetsRelease);
        // The reported path must be the predicted one, case for case: fast or slow, the binade and the range skip.
        if (fast != predictedFast || slow == predictedFast || skip != predictedSkip || binade != predictedBinade)
            bits |= Bit(Flag.ReportedPathMismatch);
        float magnitude = MathF.Abs(o.DChange[i]);
        if (dValid && MathF.Abs(magnitude - TemporalResolveTuning.VisibilityReleaseThreshold) <= 2.384185791015625e-7f)
            bits |= magnitude > TemporalResolveTuning.VisibilityReleaseThreshold ? Bit(Flag.NearThresholdAbove)
                : Bit(Flag.NearThresholdBelow);
        return bits;
    }

    /// <summary>Case <paramref name="i"/> of a binade draw, the decision without the binade rule against D: whether
    /// its release decision differs, and whether its change differs in bits where both computed one.</summary>
    internal static (bool Decision, bool Change) UnruledApart(Outputs o, int i)
    {
        uint d = (uint)o.DFlags[i], u = (uint)o.UnruledFlags[i];
        bool dValid = (d & 1) != 0, dRelease = (d & 2) != 0, computed = (u & 1) != 0, release = (u & 2) != 0;
        return (dRelease != release, computed && dValid
            && BitConverter.SingleToUInt32Bits(o.DChange[i]) != BitConverter.SingleToUInt32Bits(o.UnruledChange[i]));
    }

    public void Dispose()
    {
        Device.WaitForIdle();
        for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
        _gpu.Dispose();
    }
}
