using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalArtifactRoles
{
    internal static bool IsNoBarriers(string id) => id is "temporalDetailFixture.no-barriers-resolve"
        or "temporalDetailFixture.no-barriers-accumulate" or "temporalDetailFixture.no-barriers-accumulate-display";

    internal static (int Decisions, int Releases) Work(GpuShaderProgram program) => program.Id switch
    {
        "temporalVisibilityProbe.decision" => (1, 0),
        "temporal.detail-resolve" or "temporal.detail-debug" or "temporal.detail-probe" => (2, 2),
        _ when IsNoBarriers(program.Id) => (0, 0),
        "temporal.resolve" or "temporal.accumulate" or "temporal.accumulate-display" or "temporal.debug" or "temporal.probe"
            => (program.Variant == "checked" ? 1 : 0, 1),
        _ => (0, 0),
    };
}
