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

    [Fact]
    public void AHelperInheritsTheEntryDiscardAtTheCallSite()
    {
        Require(HelperAfterKill.Replace("if (x < 1.0) discard;\n    color = slope(x);",
            "float width = slope(x);\n    if (x < 1.0) discard;\n    color = width;"));
        Assert.ThrowsAny<XunitException>(() => Require(HelperAfterKill));
    }

    static void Require(string fragmentSource)
    {
        byte[] spirv = SpirvFrontEnd.ToSpirv(fragmentSource, GpuShaderStages.Fragment,
            nameof(SpirvFragmentDerivativeOrderTests), new GpuShaderCompileOptions(PreciseMath: true));
        var fragment = new GpuShaderStageCode("main", spirv, "", "");
        var program = new GpuShaderProgram("derivative-order-control", "", false, fragment, fragment, []);
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(program);
    }
}
