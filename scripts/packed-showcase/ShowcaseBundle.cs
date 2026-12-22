using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace KhaozEngine.Gpu.Qualification;

public enum PlayerRefusal
{
    Arguments, Manifest, Package, RuntimeFile, ManagedLoad, NativeLoad, WrongProvider, Fallback, TestLoader,
    ForcedIcd, SoftwareAdapter, HostedProfile, Startup, MissingRoom, MissingCapture, CaptureFailed,
    MissingPresent, DisplayTransition, DeviceLoss, Validation, Close, Platform, FeatureFloor, SceneContent, WindowHost,
}

public sealed class PlayerException(PlayerRefusal reason, string subject) : InvalidOperationException(subject)
{
    public PlayerRefusal Reason { get; } = reason;
    public string Subject { get; } = subject;
}

internal sealed record ShowcaseBundle(int Schema, string Commit, string Version, uint Abi, string ManifestSha256,
    string NativePackage, string PackageSha256, string Native, Dictionary<string, string> Managed,
    Dictionary<string, string> Files)
{
    internal static readonly string Root = AppContext.BaseDirectory;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static void Require(bool condition, PlayerRefusal reason, string subject)
    {
        if (!condition) throw new PlayerException(reason, subject);
    }

    internal static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    static string Check(string relative, string digest, PlayerRefusal reason)
    {
        string path = Path.GetFullPath(relative, Root);
        Require(path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) && File.Exists(path)
            && Hash(path) == digest, reason, relative);
        return path;
    }

    internal static ShowcaseBundle Read(Dictionary<string, string> args)
    {
        string contract = Check("player.json", args["--player-sha256"], PlayerRefusal.Manifest);
        var bundle = JsonSerializer.Deserialize<ShowcaseBundle>(File.ReadAllBytes(contract), Json)!;
        Require(bundle.Schema == 1 && bundle.Commit == args["--engine-commit"]
            && bundle.ManifestSha256 == args["--manifest-sha256"], PlayerRefusal.Manifest, contract);
        var manifest = ReadJson(Check("manifest.json", bundle.ManifestSha256, PlayerRefusal.Manifest));
        Require(manifest.GetProperty("schema").GetInt32() == 2
            && manifest.GetProperty("source").GetProperty("commit").GetString() == bundle.Commit
            && manifest.GetProperty("version").GetString() == bundle.Version
            && manifest.GetProperty("abi").GetUInt32() == bundle.Abi, PlayerRefusal.Manifest, bundle.Commit);
        var inventory = ReadJson(Check("inventory.json", manifest.GetProperty("inventory_sha256").GetString()!,
            PlayerRefusal.Manifest)).GetProperty("win-x64");
        var package = manifest.GetProperty("packages").EnumerateArray()
            .Single(p => p.GetProperty("id").GetString() == "KhaozEngine.Native");
        Require(bundle.NativePackage == args["--native-package"] && bundle.PackageSha256 == args["--package-sha256"]
            && bundle.NativePackage == $"KhaozEngine.Native.{bundle.Version}.nupkg"
            && package.GetProperty("archive").GetString() == bundle.NativePackage
            && package.GetProperty("sha256").GetString() == bundle.PackageSha256, PlayerRefusal.Package, bundle.NativePackage);
        using var archive = ZipFile.OpenRead(Check(bundle.NativePackage, bundle.PackageSha256, PlayerRefusal.Package));
        using var image = archive.GetEntry("runtimes/win-x64/native/khaoz_native.dll")!.Open();
        string digest = Convert.ToHexStringLower(SHA256.HashData(image));
        Require(digest == inventory.GetProperty("library").GetProperty("sha256").GetString()
            && digest == bundle.Files[bundle.Native], PlayerRefusal.NativeLoad, bundle.Native);
        foreach (var (path, hash) in bundle.Files) Check(path, hash, PlayerRefusal.RuntimeFile);
        Require(string.Equals(Environment.ProcessPath, Path.Combine(Root, "KhaozEngine.Showcase.exe"),
            StringComparison.OrdinalIgnoreCase), PlayerRefusal.RuntimeFile, Environment.ProcessPath ?? "");
        return bundle;
    }

    static JsonElement ReadJson(string path) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));

    string? _refusedAssembly;
    internal string? RefusedAssembly => Volatile.Read(ref _refusedAssembly);

    internal void RequireValidLoads()
    {
        if (RefusedAssembly is { } identity) throw new PlayerException(PlayerRefusal.ManagedLoad, identity);
    }

    void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        try { CheckAssembly(args.LoadedAssembly); }
        catch
        {
            // The loader can swallow callback exceptions, and retaining the assembly would prevent collection.
            Interlocked.CompareExchange(ref _refusedAssembly, args.LoadedAssembly.FullName ?? args.LoadedAssembly.ToString(), null);
            throw;
        }
    }

    internal Dictionary<string, string> VerifyLoads()
    {
        var domain = AppDomain.CurrentDomain;
        domain.AssemblyLoad += OnAssemblyLoad;
        foreach (var module in domain.GetAssemblies()) Verify(module);
        var loaded = new Dictionary<string, string>();
        foreach (string file in Managed.Keys)
        {
            var module = AssemblyLoadContext.Default.LoadFromAssemblyName(new(Path.GetFileNameWithoutExtension(file)));
            Verify(module);
            loaded.Add(file, Hash(module.Location));
        }
        var image = NativeModuleIdentity.Read();
        Require(string.Equals(image.Path, Path.GetFullPath(Native, Root), StringComparison.OrdinalIgnoreCase)
            && image.Sha256 == Files[Native] && image.RuntimeIdentifier == "win-x64"
            && image.ActualAbi == Abi && image.ExpectedAbi == Abi, PlayerRefusal.NativeLoad, image.Path);
        return loaded;
    }

    internal Dictionary<string, string> VerifyRuntime()
    {
        using var process = Process.GetCurrentProcess();
        var hashes = new Dictionary<string, string>();
        foreach (string name in new[] { "coreclr.dll", "clrjit.dll" })
        {
            var module = process.Modules.Cast<ProcessModule>().SingleOrDefault(
                m => string.Equals(m.ModuleName, name, StringComparison.OrdinalIgnoreCase));
            Require(module is not null && string.Equals(module.FileName, Path.Combine(Root, name),
                StringComparison.OrdinalIgnoreCase), PlayerRefusal.RuntimeFile, name);
            string hash = Hash(module!.FileName);
            Require(hash == Files[name], PlayerRefusal.RuntimeFile, name);
            hashes.Add(name, hash);
        }
        return hashes;
    }

    internal void Verify(Assembly module)
    {
        RequireValidLoads();
        CheckAssembly(module);
    }

    void CheckAssembly(Assembly module)
    {
        string name = module.GetName().Name!;
        if (!name.StartsWith("KhaozEngine.", StringComparison.OrdinalIgnoreCase)) return;
        string file = name + ".dll";
        Require(Managed.TryGetValue(file, out string? expected)
            && AssemblyLoadContext.GetLoadContext(module) == AssemblyLoadContext.Default
            && string.Equals(module.Location, Path.Combine(Root, file), StringComparison.OrdinalIgnoreCase)
            && Hash(module.Location) == expected, PlayerRefusal.ManagedLoad, module.FullName ?? name);
    }
}
