using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.Gpu.Qualification;

namespace KhaozEngine.Tests.Gpu;

internal static class PackedGoldenTestIdentity
{
    [ModuleInitializer]
    internal static void Record()
    {
        string? expected = Environment.GetEnvironmentVariable("KE_PACKED_GOLDEN_EXPECTED");
        if (expected is null)
            return;

        string output = Path.Combine(Environment.GetEnvironmentVariable("KE_PACKED_GOLDEN_EVIDENCE")!,
            $"identity-{Environment.ProcessId}");
        try
        {
            var contract = JsonSerializer.Deserialize<Contract>(File.ReadAllText(expected))!;
            var domain = AppDomain.CurrentDomain;
            domain.AssemblyLoad += (_, args) => CheckEngineAssembly(args.LoadedAssembly, contract, output);
            foreach (Assembly assembly in domain.GetAssemblies())
                CheckEngineAssembly(assembly, contract, output);

            var assemblies = new Dictionary<string, LoadedAssembly>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, entry) in contract.Assemblies)
            {
                var module = AssemblyLoadContext.Default.LoadFromAssemblyName(new(name));
                if (!Matches(module, entry))
                    Refuse(output, new("MANAGED_LOAD_IDENTITY", name, module.Location));
                assemblies.Add(name, new(module.Location, Digest(module.Location)));
            }
            var native = NativeModuleIdentity.Read();
            if (!SamePath(native.Path, contract.Native.Path) || native.Sha256 != contract.Native.Sha256 ||
                native.RuntimeIdentifier != contract.Native.Rid ||
                native.ActualAbi != contract.Native.Abi || native.ExpectedAbi != contract.Native.Abi)
                Refuse(output, new("NATIVE_LOAD_IDENTITY", "KhaozEngine.Native", native.Path));
            File.WriteAllText(output + ".json", JsonSerializer.Serialize(new Proof(assemblies, native)));
        }
        catch (Exception error) when (!File.Exists(output + ".refusal.json"))
        {
            File.WriteAllText(output + ".refusal.json",
                JsonSerializer.Serialize(new Failure("IDENTITY_PROBE", error.GetType().Name, error.Message)));
            throw;
        }
    }

    static void CheckEngineAssembly(Assembly assembly, Contract contract, string output)
    {
        string name = assembly.GetName().Name!;
        if (name.StartsWith("KhaozEngine.", StringComparison.OrdinalIgnoreCase) &&
            (!contract.Assemblies.TryGetValue(name, out var entry) || !Matches(assembly, entry)))
            Refuse(output, new("MANAGED_LOAD_IDENTITY", name, assembly.Location));
    }

    static bool Matches(Assembly module, ExpectedAssembly entry) =>
        AssemblyLoadContext.GetLoadContext(module) == AssemblyLoadContext.Default &&
        SamePath(module.Location, entry.Path) && Digest(module.Location) == entry.Sha256 &&
        (entry.Cache is null || Digest(entry.Cache) == entry.Sha256);

    static bool SamePath(string actual, string expected) =>
        string.Equals(actual, expected, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static string Digest(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    static void Refuse(string output, Failure failure)
    {
        File.WriteAllText(output + ".refusal.json", JsonSerializer.Serialize(failure));
        throw new InvalidOperationException($"{failure.Reason}: {failure.Name} at {failure.Path}");
    }

    sealed record Contract(Dictionary<string, ExpectedAssembly> Assemblies, ExpectedImage Native);
    sealed record ExpectedAssembly(string Path, string Sha256, string? Cache);
    sealed record ExpectedImage(string Path, string Sha256, uint Abi, string Rid);
    sealed record Proof(Dictionary<string, LoadedAssembly> Assemblies, NativeModuleIdentity Native);
    sealed record LoadedAssembly(string Path, string Sha256);
    sealed record Failure(string Reason, string Name, string Path);
}
