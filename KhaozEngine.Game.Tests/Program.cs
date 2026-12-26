using KhaozEngine.Tests.Game;

namespace KhaozEngine.Tests;

/// <summary>The test runner never calls this. A test starts the assembly as a child for a scenario that ends its process.</summary>
internal static class Program
{
    static int Main(string[] args)
        => args is [StartupFailureProcess.Command, var scenario, var folder] ? StartupFailureProcess.Run(scenario, folder) : 2;
}
