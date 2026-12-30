using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>The fixture copies, builds and emitted output readers the bundle build classes share.</summary>
public abstract class BundleBuildCase : IDisposable
{
    internal static readonly Lazy<string> PinnedSlangc = new(() => SlangcResolver.Resolve(
        SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json")),
        Environment.GetEnvironmentVariable(SlangcResolver.OverrideVariable),
        SlangcResolver.DefaultCacheRoot()));

    protected readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-bundle-build-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    protected string CopyFixture(string name, bool crlf)
    {
        var folder = Path.Combine(_folder, name);
        return CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures"), folder, crlf, "sprite.slang", "line-endings.slang", "programs.json");
    }

    internal static string CopyFamilyFixture(string folder, bool crlf = false) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "families"), folder, crlf,
            "programs.json", "a/programs.json", "a/one.slang", "a/resourceBase1.slang", "a/resourceBase7.slang",
            "khaoz/shared.slang", "khaoz/resourceProbe.slang");

    internal static string CopyComputeFixture(string folder) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "compute"), folder, crlf: false,
            "programs.json", "storage.slang");

    internal static string KeepFamilyPrograms(string family, params string[] ids)
    {
        var manifest = Path.Combine(family, "a", "programs.json");
        var root = JsonNode.Parse(File.ReadAllText(manifest))!;
        var kept = root["programs"]!.AsArray().Where(program => ids.Contains((string)program!["id"]!))
            .Select(program => program!.DeepClone()).ToArray();
        Assert.Equal(ids.Length, kept.Length);
        root["programs"] = new JsonArray(kept);
        File.WriteAllText(manifest, root.ToJsonString());
        return family;
    }

    internal static string CopyFragmentTargetFixture(string folder) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fragmentTargets"), folder, crlf: false,
            "programs.json", "precision.slang");

    protected static string CopyFixtures(string fixture, string folder, bool crlf, params string[] files)
    {
        foreach (var file in files)
        {
            var text = File.ReadAllText(Path.Combine(fixture, file)).Replace("\r\n", "\n");
            var destination = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, crlf ? text.Replace("\n", "\r\n") : text);
        }
        return folder;
    }

    protected (int Exit, string Error, byte[] Bundle) Build(string manifestFolder) =>
        BuildFolder(manifestFolder, Path.Combine(_folder, "out", Path.GetFileName(manifestFolder), "bundle.json"));

    internal static (int Exit, string Error, byte[] Bundle) BuildFolder(string manifestFolder, string output)
    {
        var error = new StringWriter();
        var exit = Program.Run(
            [
                "--manifest", Path.Combine(manifestFolder, "programs.json"),
                "--out", output,
                "--pins", Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"),
                "--slangc", PinnedSlangc.Value,
            ],
            TextWriter.Null,
            error);
        return (exit, error.ToString(), File.Exists(output) ? File.ReadAllBytes(output) : []);
    }

    protected static byte[] BuildWithParallelism(string manifest, string degree) =>
        ShaderBundleBuilder.Build(manifest, PinnedSlangc.Value, "2026.23",
            name => name == "KHAOZ_SHADER_BUILD_JOBS" ? degree : Environment.GetEnvironmentVariable(name), TextWriter.Null);

    protected static uint ReadWord(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    protected static void AssertEmittedResourceSlots(string msl, string hlsl, GpuShaderBinding[] expected)
    {
        var slots = expected.Select(binding =>
        {
            var (metalFile, hlslFile) = binding.Kind switch
            {
                GpuResourceKind.UniformBuffer => ("buffer", "b"),
                GpuResourceKind.TextureReadOnly => ("texture", "t"),
                GpuResourceKind.Sampler => ("sampler", "s"),
                _ => throw new InvalidOperationException($"No register file for {binding.Kind}."),
            };
            return (Metal: (binding.Name, metalFile, binding.MetalIndex),
                Hlsl: (binding.Name, hlslFile, binding.HlslRegister));
        }).OrderBy(slot => slot.Metal.Name, StringComparer.Ordinal).ToArray();

        Assert.Equal(slots.Select(slot => slot.Metal), ReadEmittedResourceSlots(msl,
            @"\b(?<name>\w+?)(?:_\d+)?\s*\[\[(?<file>buffer|texture|sampler)\((?<index>\d+)\)\]\]"));
        Assert.Equal(slots.Select(slot => slot.Hlsl), ReadEmittedResourceSlots(hlsl,
            @"\b(?<name>\w+?)(?:_\d+)?\s*:\s*register\((?<file>[a-z])(?<index>\d+)\)"));
    }

    private static (string Name, string File, int Index)[] ReadEmittedResourceSlots(string source, string pattern) =>
        Regex.Matches(source, pattern)
            .Select(match => (Name: match.Groups["name"].Value, File: match.Groups["file"].Value,
                Index: int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture)))
            .OrderBy(slot => slot.Name, StringComparer.Ordinal)
            .ToArray();

    internal const string FragmentTargetProgram = "fragmentTargets.precision";

    internal static void AssertStageBytesEqual(GpuShaderStageCode expected, GpuShaderStageCode actual)
    {
        Assert.Equal(expected.EntryPoint, actual.EntryPoint);
        Assert.True(expected.Spirv.Span.SequenceEqual(actual.Spirv.Span));
        Assert.Equal(expected.Msl, actual.Msl);
        Assert.Equal(expected.Hlsl, actual.Hlsl);
    }
}
