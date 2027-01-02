using System;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

internal static class ExecutableStub
{
    /// <summary>Writes a script that a test can start at once.</summary>
    public static void Write(string path, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, script);
            return;
        }
        // Linux refuses to start a file that is open for writing, and a process that another test forks inherits our handle
        // until it calls exec. So only a child ever opens it. https://github.com/golang/go/issues/22315
        var (exitCode, _, error) = KhaozEngine.ShaderBuild.ToolProcess.Run(
            "/bin/sh", ["-c", "printf %s \"$2\" > \"$1\" && chmod 700 \"$1\"", "sh", path, script]);
        Assert.True(exitCode == 0, error);
    }
}
