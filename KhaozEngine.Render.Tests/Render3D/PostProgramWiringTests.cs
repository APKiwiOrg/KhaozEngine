using System.Linq;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class PostProgramWiringTests
{
    public static TheoryData<string, string[]> ChainSettings => new()
    {
        { "defaults", [PostProgramIds.Blit] },
    };

    [Theory, MemberData(nameof(ChainSettings))]
    public void Each_post_pass_draws_with_its_bundled_program(string settingsName, string[] expectedProgramIds)
    {
        using var rig = new HeadlessSceneRig();
        using var commands = new RecordingGpuCommandList(rig.Device.Factory.CreateCommandList()) { CommandTrace = [] };
        rig.Frame(commands: commands);

        var programIds = commands.CommandTrace!
            .Where(command => command.Kind == "draw")
            .Select(command => (command.Pipeline as FakePipeline)?.Request?.ProgramId)
            .OfType<string>()
            .ToHashSet();
        Assert.True(programIds.IsSupersetOf(expectedProgramIds),
            $"Post settings '{settingsName}' did not draw: {string.Join(", ", expectedProgramIds.Except(programIds))}.");
    }
}
