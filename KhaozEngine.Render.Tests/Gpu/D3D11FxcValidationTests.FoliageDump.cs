using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [FoliageDxbcDumpFact]
    public void DumpFoliageOpaqueDisassembly()
    {
        if (!OperatingSystem.IsWindows()) return;
        DumpFoliage();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    void DumpFoliage()
    {
        string? path = Environment.GetEnvironmentVariable("KE_FOLIAGE_DXBC_OUTPUT");
        using var capture = new StringWriter { NewLine = "\n" };
        FoliageFxcKey[] keys = FoliageFxcKey.All.ToArray();
        foreach (FoliageFxcKey key in keys)
        {
            var program = key.Load();
            var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
            FoliageFxcInspection.Read(compiled).Write(capture, key.FixtureName);
            capture.WriteLine($"FOLIAGEDXBCSOURCE|{key.FixtureName}|{FoliageFxcKey.HlslPin(program)}");
            if (!key.IsOpaque) continue;

            string listing = Disassemble(compiled.FragmentDxbc).ReplaceLineEndings("\n");
            int index = 0;
            foreach (string line in listing.Split('\n'))
                capture.WriteLine($"FOLIAGEDXBC|{key.FixtureName}|{index++}|{line}");
        }
        capture.WriteLine($"FOLIAGEFXCCOMPLETE|{keys.Length}|{keys.Count(key => key.IsOpaque)}");
        if (path is null) _output!.WriteLine(capture.ToString());
        else File.WriteAllText(path, capture.ToString());
        Assert.Fail("Foliage DXBC capture complete.");
    }
}

public sealed class FoliageDxbcDumpFactAttribute : FactAttribute
{
    public FoliageDxbcDumpFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("KE_DUMP_FOLIAGE_DXBC") != "1")
            Skip = "The hosted Windows foliage dump is opt-in.";
    }
}
