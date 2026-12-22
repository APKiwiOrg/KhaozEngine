using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.Probes.MetalWindow;
using KhaozEngine.Probes.WindowSystem;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public class CocoaSmokeAssembliesTests
{
    [Fact]
    public void ReceiptIdentitiesMatchTheLoadedFiles()
    {
        foreach (string name in new[] { "KhaozEngine.Gpu", "KhaozEngine.Gpu.Metal", "KhaozEngine.Native", "KhaozEngine.Windowing" })
            Assembly.Load(name);
        var player = typeof(Assert).Assembly;
        var loaded = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name!)
            .Where(name => name.StartsWith("KhaozEngine.", StringComparison.Ordinal)).Append(player.GetName().Name!);

        using var receipt = Save(player);
        var recorded = receipt.RootElement.GetProperty("assemblies").EnumerateObject().ToDictionary(entry => entry.Name, entry => entry.Value);

        Assert.Subset(recorded.Keys.ToHashSet(), loaded.ToHashSet());
        Assert.DoesNotContain("System.Private.CoreLib", recorded.Keys);
        foreach (var (name, identity) in recorded)
        {
            string file = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))), identity.GetProperty("sha256").GetString());
            if (name == player.GetName().Name) continue;
            string commit = identity.GetProperty("commit").GetString()!;
            Assert.Matches("^[0-9a-f]{40}$", commit);
            Assert.EndsWith("+" + commit, FileVersionInfo.GetVersionInfo(file).ProductVersion);
        }
    }

    static JsonDocument Save(Assembly player)
    {
        string path = Path.GetTempFileName();
        try
        {
            ReceiptFile.Save(path, new { Assemblies = AssemblyIdentity.ReadLoaded(player) });
            return JsonDocument.Parse(File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }
}
