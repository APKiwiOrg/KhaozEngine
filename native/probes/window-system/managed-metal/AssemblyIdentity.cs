using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace KhaozEngine.Probes.MetalWindow;

sealed record AssemblyIdentity(string? Commit, string Sha256)
{
    internal static SortedDictionary<string, AssemblyIdentity> ReadLoaded(Assembly player)
    {
        var identities = new SortedDictionary<string, AssemblyIdentity>(StringComparer.Ordinal);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            string name = assembly.GetName().Name!;
            if (assembly == player || name.StartsWith("KhaozEngine.", StringComparison.Ordinal))
                identities.Add(name, Read(assembly));
        }
        return identities;
    }

    static AssemblyIdentity Read(Assembly assembly)
    {
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        using var image = File.OpenRead(assembly.Location);
        return new(version?.Split('+') is [_, var commit] ? commit : null, Convert.ToHexStringLower(SHA256.HashData(image)));
    }
}
