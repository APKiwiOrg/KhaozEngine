using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const string ReflectionFreeReport = "compiler-report-without-reflection";
    const string AvailableEnd = " \"Status\":0}";
    const string UnsupportedEnd = " \"Status\":1,\"Reason\":\"No statistics.\"}";

    const string CompilerReportPayload = """
        {"Identity":{
          "PipelineSha256":{"Sha256":"aa","Source":"test-pipeline/1","Status":0,"Reason":null},
          "SourceSha256":{"Sha256":null,"Source":"test-source/1","Status":1,"Reason":"No source."},
          "ShaderArtifactSha256":{"Sha256":"bb","Source":"test-artifact/1","Status":0,"Reason":null},
          "LayoutSha256":{"Sha256":"cc","Source":"test-layout/1","Status":0,"Reason":null},
          "DiagnosticConfigurationSha256":{"Sha256":"dd","Source":"test-capture/1","Status":0,"Reason":null},
          "CodeGenerationSha256":{"Sha256":"ee","Source":"test-codegen/1","Status":0,"Reason":null},
          "CompilerFlags":"capture-statistics","LocalSizeX":8,"LocalSizeY":4,"LocalSizeZ":2,
          "Stages":[
            {"Stage":"vertex","EntryPoint":"vsMain","SourceSha256":{"Sha256":"01","Source":"s","Status":0,"Reason":null},
             "EmittedSourceSha256":null,"ShaderArtifactSha256":{"Sha256":"02","Source":"a","Status":0,"Reason":null}},
            {"Stage":"fragment","EntryPoint":"psMain","SourceSha256":{"Sha256":"03","Source":"s","Status":0,"Reason":null},
             "EmittedSourceSha256":{"Sha256":"04","Source":"e","Status":0,"Reason":null},
             "ShaderArtifactSha256":{"Sha256":"05","Source":"a","Status":0,"Reason":null}}]},
         "Executables":[
          {"Name":"VS","Stage":"vertex","EntryPoint":"main",
           "PhysicalRegisters":{"Unit":"registers","Source":"x","Status":1,"Reason":"No registers."},
           "SpillBytes":{"Unit":"bytes","Source":"x","Status":1,"Reason":"No spills."},
           "AchievedOccupancy":{"Unit":"ratio","Source":"x","Status":1,"Reason":"No occupancy."},
           "ExecutionWidth":{"Unit":"threads","Source":"x","Status":1,"Reason":"No width."},
           "MaximumThreadsPerGroup":{"Unit":"threads","Source":"x","Status":1,"Reason":"No group."},
           "Statistics":[
            {"Name":"flag","Description":"b","Metric":{"Unit":"u","Source":"q","Provenance":1,"Value":{"Type":0,"Boolean":true},"Status":0}},
            {"Name":"signed","Description":"i","Metric":{"Unit":"u","Source":"q","Provenance":1,"Value":{"Type":1,"Int64":-9223372036854775808},"Status":0}},
            {"Name":"unsigned","Description":"u","Metric":{"Unit":"u","Source":"q","Provenance":1,"Value":{"Type":2,"UInt64":18446744073709551615},"Status":0}},
            {"Name":"real","Description":"f","Metric":{"Unit":"u","Source":"q","Provenance":1,"Value":{"Type":3,"Float64":0.1},"Status":0}},
            {"Name":"bad","Description":"n","Metric":{"Unit":"u","Source":"q","Provenance":1,"Value":null,"Status":2,"Reason":"Bad."}}]},
          {"Name":"FS","Stage":"fragment","EntryPoint":"main",
           "PhysicalRegisters":{"Unit":"registers","Source":"x","Status":1,"Reason":"No registers."},
           "SpillBytes":{"Unit":"bytes","Source":"x","Status":1,"Reason":"No spills."},
           "AchievedOccupancy":{"Unit":"ratio","Source":"x","Status":1,"Reason":"No occupancy."},
           "ExecutionWidth":{"Unit":"threads","Source":"x","Status":1,"Reason":"No width."},
           "MaximumThreadsPerGroup":{"Unit":"threads","Source":"x","Status":1,"Reason":"No group."},
           "Statistics":[]}],
         "Status":0}
        """;

    [Fact, Trait("Category", "Native")]
    public Task AvailableCompilerReportReadsWithoutReflectionSerialization()
        => NativeTestProcess.Run(typeof(CandidateTests).Assembly, new Dictionary<string, string?>(), null, ReflectionFreeReport);

    static int VerifyCompilerReportWithoutReflection()
    {
        // JsonSerializer reads this switch once, at its first use.
        AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", false);
        Assert.False(JsonSerializer.IsReflectionEnabledByDefault);

        var report = MaterializeAvailable(CompilerReportPayload);
        Assert.Equal(GpuDiagnosticStatus.Available, report.Status);
        Assert.Null(report.Reason);
        Assert.Equal(new GpuPipelineConstructionIdentity(Digest("aa", "test-pipeline/1"),
            new(null, "test-source/1", GpuDiagnosticStatus.Unsupported, "No source."), Digest("bb", "test-artifact/1"),
            Digest("cc", "test-layout/1"), Digest("dd", "test-capture/1"), Digest("ee", "test-codegen/1"),
            "capture-statistics", 8, 4, 2, []), report.Identity with { Stages = [] });
        Assert.Equal<GpuPipelineStageIdentity>(
        [
            new("vertex", "vsMain", Digest("01", "s"), null, Digest("02", "a")),
            new("fragment", "psMain", Digest("03", "s"), Digest("04", "e"), Digest("05", "a")),
        ], report.Identity.Stages);

        Assert.Equal<string>(["VS", "FS"], report.Executables.Select(executable => executable.Name));
        var vertex = report.Executables[0];
        Assert.Equal(new GpuPipelineExecutableReport("VS", "vertex", "main", 0, 0, 0, [],
            Absent("registers", "No registers."), Absent("bytes", "No spills."), Absent("ratio", "No occupancy."),
            Absent("threads", "No width."), Absent("threads", "No group.")), vertex with { Statistics = [] });
        Assert.Equal<GpuPipelineStatistic>(
        [
            Statistic("flag", "b", new(GpuDiagnosticValueType.Boolean, Boolean: true)),
            Statistic("signed", "i", new(GpuDiagnosticValueType.Int64, Int64: long.MinValue)),
            Statistic("unsigned", "u", new(GpuDiagnosticValueType.UInt64, UInt64: ulong.MaxValue)),
            Statistic("real", "f", new(GpuDiagnosticValueType.Float64, Float64: 0.1)),
            new("bad", "n", new(null, "u", "q", GpuDiagnosticStatus.Invalid, "Bad.", GpuDiagnosticProvenance.VendorCompiler)),
        ], vertex.Statistics);
        Assert.False(report.Executables[1].Statistics.IsDefault);
        Assert.Empty(report.Executables[1].Statistics);

        var unsupported = MaterializeAvailable(CompilerReportPayload.Replace(AvailableEnd, UnsupportedEnd, StringComparison.Ordinal));
        Assert.Equal(GpuDiagnosticStatus.Unsupported, unsupported.Status);
        Assert.Equal("No statistics.", unsupported.Reason);
        return 0;

        static GpuDiagnosticDigest Digest(string value, string source) => new(value, source, GpuDiagnosticStatus.Available, null);
        static GpuDiagnosticMetric Absent(string unit, string reason)
            => new(null, unit, "x", GpuDiagnosticStatus.Unsupported, reason, GpuDiagnosticProvenance.Unknown);
        static GpuPipelineStatistic Statistic(string name, string description, GpuDiagnosticValue value)
            => new(name, description, new(value, "u", "q", GpuDiagnosticStatus.Available, null, GpuDiagnosticProvenance.VendorCompiler));
    }

    [Theory, Trait("Category", "Native")]
    [InlineData("\"Status\":2", "\"Status\":2")]
    [InlineData("\"Status\"", "\"status\"")]
    [InlineData("\"Status\":2", "\"Status\":\"Invalid\"")]
    [InlineData("\"Statistics\":[]", "\"Statistics\":null")]
    [InlineData(AvailableEnd, UnsupportedEnd)]
    public void CompilerReportAcceptsTheSameJsonAsTheReflectionReader(string original, string replacement)
    {
        Assert.Contains(original, CompilerReportPayload);
        string payload = CompilerReportPayload.Replace(original, replacement, StringComparison.Ordinal);

        Assert.Equal(Outcome(() => JsonSerializer.Deserialize<GpuPipelineCompilerReport>(payload)!),
            Outcome(() => MaterializeAvailable(payload)));

        static string Outcome(Func<GpuPipelineCompilerReport> read)
        {
            try { return JsonSerializer.Serialize(read()); }
            catch (JsonException) { return nameof(JsonException); }
        }
    }

    static GpuPipelineCompilerReport MaterializeAvailable(string payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        var native = new khaoz_gpu_diagnostic_read_result
        {
            status = (uint)GpuDiagnosticStatus.Available,
            written_bytes = (uint)bytes.Length,
        };
        return CppGpuDiagnosticPipeline.MaterializeCompilerReport(VulkanPipelineDiagnostics.DisabledIdentity, in native, bytes);
    }
}
