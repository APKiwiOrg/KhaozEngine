using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    public static TheoryData<string, string> LitProgramKeys
    {
        get
        {
            var keys = new TheoryData<string, string> { { "litPacking.readback", "" } };
            var bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
            foreach (var program in bundle.Programs.Where(program => program.Id.StartsWith("model.", StringComparison.Ordinal)))
                keys.Add(program.Id, program.Variant);
            return keys;
        }
    }

    [Theory, MemberData(nameof(LitProgramKeys))]
    public void BundledLitProgramSurvivesFxc(string id, string variant)
    {
        var program = id == "litPacking.readback"
            ? GpuShaderBundle.FromAssembly(typeof(D3D11FxcValidationTests).Assembly).Get(id, variant)
            : Render3DShaderBundle.Get(id, variant);
        if (!OperatingSystem.IsWindows()) return;

        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.NotEmpty(compiled.VertexDxbc);
        Assert.NotEmpty(compiled.FragmentDxbc);
    }
}
