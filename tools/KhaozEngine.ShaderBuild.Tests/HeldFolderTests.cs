using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class HeldFolderTests : IDisposable
{
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int DiskFull = unchecked((int)0x80070070);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "khaozengine-held-folder-tests", Guid.NewGuid().ToString("N"));

    private string Source => Path.Combine(_root, "staged");
    private string Destination => Path.Combine(_root, "published");

    public HeldFolderTests()
    {
        Directory.CreateDirectory(Source);
        File.WriteAllText(Path.Combine(Source, "slangc"), "slangc");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(AccessDenied)]
    [InlineData(SharingViolation)]
    public void A_folder_held_for_a_moment_is_moved_once_it_is_free(int code)
    {
        HeldFolder.Move(Source, Destination, TimeSpan.FromMinutes(1), RefusingOnce(code));

        Assert.True(File.Exists(Path.Combine(Destination, "slangc")));
        Assert.False(Directory.Exists(Source));
    }

    [Fact]
    public void A_folder_that_stays_held_is_refused_and_left_whole()
    {
        var refusal = Assert.Throws<ShaderBuildException>(
            () => HeldFolder.Move(Source, Destination, TimeSpan.Zero, RefusingOnce(AccessDenied)));

        Assert.Equal(ShaderBuildFailure.ToolchainMissing, refusal.Failure);
        Assert.Equal("SLANGC", refusal.OverrideVariable);
        Assert.True(File.Exists(Path.Combine(Source, "slangc")));
    }

    [Fact]
    public void Another_failure_of_the_move_is_not_waited_for()
    {
        Assert.Throws<IOException>(() => HeldFolder.Move(Source, Destination, TimeSpan.FromMinutes(1), RefusingOnce(DiskFull)));

        Assert.False(Directory.Exists(Destination));
    }

    private static Action<string, string> RefusingOnce(int code)
    {
        var refused = false;
        return (source, destination) =>
        {
            if (!refused)
            {
                refused = true;
                throw new IOException("refused", code);
            }
            Directory.Move(source, destination);
        };
    }
}
