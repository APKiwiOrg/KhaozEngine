using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

public sealed class SpirvFragmentDerivativeOrderTests
{
    const string EarlyExit = """
        #version 450
        layout(set = 0, binding = 0) uniform sampler2D SceneDepth;
        layout(location = 0) out float color;
        void main() {
            vec2 uv = gl_FragCoord.xy / 64.0;
            do {
                if (uv.x < 0.5) {
                    color = 0.0;
                    break;
                }
                color = texture(SceneDepth, uv).r;
            } while (false);
        }
        """;

    const string HelperAfterKill = """
        #version 450
        layout(location = 0) out float color;
        float slope(float x) { return fwidth(x); }
        void main() {
            float x = gl_FragCoord.x;
            if (x < 1.0) discard;
            color = slope(x);
        }
        """;

    [Fact]
    public void ImplicitLodAfterAPixelDependentBranchToTheSharedReturnIsRejected()
    {
        Require(EarlyExit.Replace("texture(SceneDepth, uv)", "textureLod(SceneDepth, uv, 0.0)"));
        Require(EarlyExit.Replace("break;", ""));
        Assert.ThrowsAny<XunitException>(() => Require(EarlyExit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlainGatherCanFollowAPixelDependentExit(bool callee)
    {
        const string gather = "textureGather(SceneDepth, uv)";
        string source = EarlyExit.Replace("texture(SceneDepth, uv)", gather);
        if (callee)
            source = source.Replace("void main()", $"vec4 readDepth(vec2 uv) {{ return {gather}; }}\nvoid main()")
                .Replace($"color = {gather}.r", "color = readDepth(uv).r");

        Require(source);
        Assert.ThrowsAny<XunitException>(() => Require(source.Replace(gather, "texture(SceneDepth, uv)")));
        Assert.ThrowsAny<XunitException>(() => Require(source.Replace(gather,
            "textureGatherOffset(SceneDepth, uv, ivec2(1, 0))")));
        Assert.ThrowsAny<XunitException>(() => Require(source.Replace("sampler2D SceneDepth", "sampler2DShadow SceneDepth")
            .Replace(gather, "textureGather(SceneDepth, uv, 0.5)")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHelperInheritsTheEntryDiscardAtTheCallSite(bool crlf)
    {
        string source = HelperAfterKill.ReplaceLineEndings(crlf ? "\r\n" : "\n");
        string normalized = source.ReplaceLineEndings("\n");
        Require(normalized.Replace("if (x < 1.0) discard;\n    color = slope(x);",
            "float width = slope(x);\n    if (x < 1.0) discard;\n    color = width;"));
        Assert.ThrowsAny<XunitException>(() => Require(source));
    }

    [Fact]
    public void SwitchFallthroughRemainsDivergentUntilTheDeclaredMerge()
    {
        const string fallthrough = """
            #version 450
            layout(location = 0) out float color;
            void main() {
                float x = gl_FragCoord.x;
                float result = 0;
                switch (int(x) & 1) {
                    case 0: result = 1;
                    default: result += fwidth(x); break;
                }
                color = result;
            }
            """;
        Require(fallthrough.Replace("result += fwidth(x)", "result += 2").Replace("color = result", "color = result + fwidth(x)"));
        Assert.ThrowsAny<XunitException>(() => Require(fallthrough));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConstantInfiniteLoopCanPreventLanesFromReachingTheDerivative(bool helper)
    {
        string source = $$"""
            #version 450
            layout(location = 0) out float color;
            {{(helper ? "void route(float x) { if (x < 4) { while (true) {} } }" : "")}}
            void main() {
                float x = gl_FragCoord.x;
                {{(helper ? "route(x);" : "if (x < 4) { while (true) {} }")}}
                color = fwidth(x);
            }
            """;
        Require(source.Replace("while (true)", "while (false)"));
        Assert.ThrowsAny<XunitException>(() => Require(source));
    }

    [Fact]
    public void AnIntegerExtInstSelectorCanBranchAfterTheDerivative()
    {
        Require("""
            #version 450
            layout(location = 0) out float color;
            void main() {
                float x = gl_FragCoord.x;
                color = fwidth(x);
                switch (findLSB(int(x))) {
                    case 0: color += 1; break;
                    default: color += 2; break;
                }
            }
            """);
    }

    [Fact]
    public void AnImplicitLodQueryAfterAVaryingDiscardIsRejected()
    {
        const string source = """
            #version 450
            layout(location = 0) out float color;
            layout(set = 0, binding = 0) uniform sampler2D tex;
            void main() {
                vec2 uv = gl_FragCoord.xy / 64;
                if (uv.x < 0.5) discard;
                color = textureQueryLod(tex, uv).y;
            }
            """;
        Require(source.Replace("if (uv.x < 0.5) discard;", "").Replace(".y;", ".y; if (uv.x < 0.5) discard;"));
        Assert.ThrowsAny<XunitException>(() => Require(source));
    }

    [Fact]
    public void ACallerNeedsASingleReconvergedReturnFromItsHelper()
    {
        const string source = """
            #version 450
            layout(location = 0) out float color;
            float route(float x) {
                if (x < 4) return 0;
                return 1;
            }
            void main() { color = route(gl_FragCoord.x) + fwidth(gl_FragCoord.x); }
            """;
        Require(source.Replace("if (x < 4) return 0;", "if (x < 4) x = 0;"));
        Assert.ThrowsAny<XunitException>(() => Require(source));
    }

    [Fact]
    public void SwitchValuesSharingOneCaseStillSplitBeforeTheMerge()
    {
        const string source = """
            #version 450
            layout(location = 0) out float color;
            void main() {
                switch (int(gl_FragCoord.x) & 1) {
                    case 0:
                    default: color = fwidth(gl_FragCoord.x); break;
                }
            }
            """;
        Require(source.Replace("int(gl_FragCoord.x) & 1", "0"));
        Assert.ThrowsAny<XunitException>(() => Require(source));
    }

    [Fact]
    public void AFootprintAfterDiscardNeedsExplicitLodOrGrad()
    {
        const string source = """
            #version 450
            #extension GL_NV_shader_texture_footprint : require
            layout(set = 0, binding = 0) uniform sampler2D tex;
            layout(location = 0) out float color;
            void main() {
                vec2 uv = gl_FragCoord.xy;
                if (uv.x < 4) discard;
                gl_TextureFootprint2DNV footprint;
                textureFootprintNV(tex, uv, 1, false, footprint);
                color = float(footprint.lod);
            }
            """;
        Require(source.Replace("textureFootprintNV(tex, uv,", "textureFootprintLodNV(tex, uv, 0,"));
        Assert.ThrowsAny<XunitException>(() => Require(source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImplicitSamplingRequiresADrawUniformBranch(bool uniform)
    {
        const string source = """
            #version 450
            layout(set = 0, binding = 0) uniform sampler2D tex;
            layout(set = 0, binding = 1) uniform Params { float mode; } params;
            layout(location = 0) out float color;
            void main() {
                color = 0;
                if (params.mode > 0) color = texture(tex, gl_FragCoord.xy).r;
            }
            """;
        if (uniform) Require(source);
        else Assert.ThrowsAny<XunitException>(() => Require(source.Replace("params.mode", "gl_FragCoord.x")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DerivativesInACountedLoopRequireADrawUniformExit(bool uniform)
    {
        const string source = """
            #version 450
            layout(location = 0) out float color;
            layout(set = 0, binding = 0) uniform Params { float count; float weights[8]; } params;
            void main() {
                float x = gl_FragCoord.x;
                float result = 0.0;
                for (int i = 0; i < 8; ++i) {
                    if (i >= int(params.count)) break;
                    if (params.weights[i] > 0.0) result += fwidth(x * float(i));
                }
                color = result;
            }
            """;
        if (uniform) Require(source, preciseMath: false);
        else Assert.ThrowsAny<XunitException>(() => Require(source.Replace("params.count", "x"), preciseMath: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALocalExitReconvergesAtTheEnclosingSwitchMerge(bool afterMerge)
    {
        const string source = """
            #version 450
            layout(location = 0) out float color;
            void main() {
                float x = gl_FragCoord.x;
                float result = 0.0;
                switch (0) {
                    default:
                        if (x < 4.0) break;
                        result = 1.0;
                }
                color = result + fwidth(x);
            }
            """;
        if (afterMerge) Require(source);
        else Assert.ThrowsAny<XunitException>(() => Require(source.Replace("result = 1.0", "result = fwidth(x)")
            .Replace("result + fwidth(x)", "result")));
    }

    static void Require(string fragmentSource, bool preciseMath = true)
    {
        byte[] spirv = SpirvFrontEnd.ToSpirv(fragmentSource.ReplaceLineEndings("\n"), GpuShaderStages.Fragment,
            nameof(SpirvFragmentDerivativeOrderTests), new GpuShaderCompileOptions(PreciseMath: preciseMath));
        var fragment = new GpuShaderStageCode("main", spirv, "", "");
        var program = new GpuShaderProgram("derivative-order-control", "", false, fragment, fragment, []);
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(program);
    }
}
