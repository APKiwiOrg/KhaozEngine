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

    static void Require(string fragmentSource)
    {
        byte[] spirv = SpirvFrontEnd.ToSpirv(fragmentSource.ReplaceLineEndings("\n"), GpuShaderStages.Fragment,
            nameof(SpirvFragmentDerivativeOrderTests), new GpuShaderCompileOptions(PreciseMath: true));
        var fragment = new GpuShaderStageCode("main", spirv, "", "");
        var program = new GpuShaderProgram("derivative-order-control", "", false, fragment, fragment, []);
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(program);
    }
}
