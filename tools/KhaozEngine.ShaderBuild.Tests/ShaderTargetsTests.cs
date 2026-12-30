using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderTargetsTests : IClassFixture<ShaderTargetsTests.ShaderOwnerProject>
{
    private readonly ShaderOwnerProject _project;

    public ShaderTargetsTests(ShaderOwnerProject project) => _project = project;

    [Fact]
    public void A_project_with_a_manifest_embeds_the_bundle_and_packs_no_tool_dependency()
    {
        Assert.True(_project.FirstBuild.Exit == 0, _project.FirstBuild.Output);
        Assert.NotEmpty(Directory.GetFiles(ShaderOwnerProject.SharedStages(_project.Folder), "*.stage", SearchOption.AllDirectories));

        var context = new AssemblyLoadContext("shader-owner-fixture", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(_project.Assembly)));
            var bundle = GpuShaderBundle.FromAssembly(assembly);
            Assert.Equal(SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json")).Version, bundle.SlangVersion);
            Assert.Equal("vertexMain", bundle.Get("sprite").Vertex.EntryPoint);
            var targeted = bundle.Get(BundleBuildTests.FragmentTargetProgram, "targeted");
            Assert.Matches(@"half4\(.+\)\s*\*\s*half4\(", targeted.Fragment.Msl);
        }
        finally
        {
            context.Unload();
        }

        var packages = Path.Combine(_project.Folder, "packages");
        var pack = ShaderOwnerProject.Dotnet(_project.Folder, "pack", _project.Csproj, "-c", "Release", "--no-build", "-o", packages);
        Assert.True(pack.Exit == 0, pack.Output);
        using var package = ZipFile.OpenRead(Directory.GetFiles(packages, "*.nupkg").Single(path => !path.EndsWith(".symbols.nupkg", StringComparison.Ordinal)));
        using var nuspec = package.Entries.Single(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        var dependencies = XDocument.Load(nuspec).Descendants().Where(element => element.Name.LocalName == "dependency")
            .Select(element => (string?)element.Attribute("id"));
        Assert.DoesNotContain("KhaozEngine.ShaderBuild", dependencies);
        Assert.DoesNotContain(package.Entries, entry => entry.Name.StartsWith("KhaozEngine.ShaderBuild.", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.GetDirectoryName(_project.Assembly)!),
            path => Path.GetFileName(path).StartsWith("KhaozEngine.ShaderBuild.", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(package.Entries, entry => entry.Name == "programs.json" || entry.Name.EndsWith(".slang", StringComparison.Ordinal));
    }

    [Fact]
    public void The_bundle_rebuilds_when_shader_inputs_change()
    {
        Assert.True(_project.FirstBuild.Exit == 0, _project.FirstBuild.Output);
        Assert.True(File.Exists(_project.Bundle), _project.Bundle);
        var baseline = File.GetLastWriteTimeUtc(_project.Bundle);

        var familyManifest = Path.Combine(_project.Shaders, "a", "programs.json");
        var beforeModule = ReadImportingProgram();
        var afterModule = RebuildAfterModuleEdit(baseline);
        var rebuilt = ReadImportingProgram();
        Assert.False(beforeModule.Fragment.Spirv.Span.SequenceEqual(rebuilt.Fragment.Spirv.Span));
        Assert.NotEqual(beforeModule.Fragment.Msl, rebuilt.Fragment.Msl);
        Assert.NotEqual(beforeModule.Fragment.Hlsl, rebuilt.Fragment.Hlsl);
        var afterManifest = RebuildAfterTouch(familyManifest, afterModule);

        var unchanged = _project.Rebuild();
        Assert.True(unchanged.Exit == 0, unchanged.Output);
        Assert.Equal(afterManifest, File.GetLastWriteTimeUtc(_project.Bundle));

        var manifestBytes = File.ReadAllBytes(familyManifest);
        var manifestTime = File.GetLastWriteTimeUtc(familyManifest);
        File.Delete(familyManifest);
        try
        {
            var missing = _project.Rebuild();
            Assert.True(missing.Exit != 0, missing.Output);
            Assert.Contains(nameof(ShaderBuildFailure.ManifestInvalid), missing.Output);
        }
        finally
        {
            File.WriteAllBytes(familyManifest, manifestBytes);
            File.SetLastWriteTimeUtc(familyManifest, manifestTime);
        }
    }

    private GpuShaderProgram ReadImportingProgram()
    {
        using var stream = File.OpenRead(_project.Bundle);
        return GpuShaderBundle.Load(stream, _project.Bundle).Get("a.one");
    }

    private DateTime RebuildAfterModuleEdit(DateTime previousBuild)
    {
        var module = Path.Combine(_project.Shaders, "khaoz", "shared.slang");
        var originalBytes = File.ReadAllBytes(module);
        var originalTime = File.GetLastWriteTimeUtc(module);
        try
        {
            File.WriteAllText(module, """
                module "khaoz.shared";
                public float4 sharedColor() { return float4(0.0, 0.5, 0.0, 1.0); }
                """);
            return RebuildAfterTouch(module, previousBuild);
        }
        finally
        {
            File.WriteAllBytes(module, originalBytes);
            File.SetLastWriteTimeUtc(module, originalTime);
        }
    }

    private DateTime RebuildAfterTouch(string input, DateTime previousBuild)
    {
        var original = File.GetLastWriteTimeUtc(input);
        File.SetLastWriteTimeUtc(input, previousBuild.AddSeconds(5));
        try
        {
            var edited = _project.Rebuild();
            Assert.True(edited.Exit == 0, edited.Output);
            var rebuilt = File.GetLastWriteTimeUtc(_project.Bundle);
            Assert.True(rebuilt > previousBuild, $"The bundle did not rebuild after touching {input}.");
            return rebuilt;
        }
        finally
        {
            File.SetLastWriteTimeUtc(input, original);
        }
    }

    [Fact]
    public void A_manifest_at_the_project_root_finds_sources_only_under_the_project_folder()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, ".shader-targets-fixture", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var csproj = Path.Combine(folder, "RootManifest.csproj");
            File.WriteAllText(Path.Combine(folder, "root.slang"), "");
            File.WriteAllText(
                csproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <KhaozShaderManifest>programs.json</KhaozShaderManifest>
                  </PropertyGroup>
                </Project>
                """);

            var evaluation = ShaderOwnerProject.Dotnet(folder, "msbuild", csproj, "-getItem:KhaozShaderSource");

            Assert.True(evaluation.Exit == 0, evaluation.Output);
            var sources = JsonDocument.Parse(evaluation.Output).RootElement.GetProperty("Items").GetProperty("KhaozShaderSource")
                .EnumerateArray().Select(item => item.GetProperty("FullPath").GetString());
            Assert.Equal([Path.Combine(folder, "root.slang")], sources);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A packable library inside the repository tree, so the repository's Directory.Build files apply to it.</summary>
    public sealed class ShaderOwnerProject : IDisposable
    {
        private const string Name = "ShaderOwnerFixture";

        public ShaderOwnerProject()
        {
            Folder = Path.Combine(AppContext.BaseDirectory, ".shader-targets-fixture", Guid.NewGuid().ToString("N"));
            BundleBuildTests.CopyFamilyFixture(Shaders);
            BundleBuildTests.CopyFragmentTargetFixture(Path.Combine(Shaders, "fragmentTargets"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sprite.slang"), Path.Combine(Shaders, "sprite.slang"));
            File.WriteAllText(
                Path.Combine(Shaders, "programs.json"),
                """
                {
                  "include": ["a/programs.json", "fragmentTargets/programs.json"],
                  "programs": [ { "id": "sprite", "source": "sprite.slang", "vertex": "vertexMain", "fragment": "fragmentMain" } ]
                }
                """);
            // Three variants cover a plain program, fragment target defines and an imported module.
            BundleBuildTests.KeepFamilyPrograms(Shaders, "a.one");
            KeepVariant(Path.Combine(Shaders, "fragmentTargets", "programs.json"), "targeted");
            File.WriteAllText(Path.Combine(Folder, "Marker.cs"), $"namespace {Name};\n\npublic static class Marker\n{{\n}}\n");
            File.WriteAllText(
                Csproj,
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <AssemblyName>{Name}</AssemblyName>
                    <PackageId>{Name}</PackageId>
                    <Version>1.0.0</Version>
                    <KhaozShaderManifest>Shaders/programs.json</KhaozShaderManifest>
                  </PropertyGroup>
                </Project>
                """);
            FirstBuild = Build();
        }

        public string Folder { get; }

        public string Csproj => Path.Combine(Folder, Name + ".csproj");

        public string Shaders => Path.Combine(Folder, "Shaders");

        public string Assembly => Path.Combine(Folder, "bin", "Release", "net10.0", Name + ".dll");

        public string Bundle => Path.Combine(Folder, "obj", "Release", "net10.0", "khaoz.shaders.json");

        public (int Exit, string Output) FirstBuild { get; }

        private static void KeepVariant(string manifest, string variant)
        {
            var root = JsonNode.Parse(File.ReadAllText(manifest))!;
            var program = root["programs"]!.AsArray().Single()!;
            var kept = program["variants"]!.AsArray().Single(entry => (string)entry!["name"]! == variant)!.DeepClone();
            program["variants"] = new JsonArray(kept);
            File.WriteAllText(manifest, root.ToJsonString());
        }

        public static string SharedStages(string folder) => Path.Combine(folder, "obj", "shared-stages");

        public (int Exit, string Output) Build() => Dotnet(Folder, "build", Csproj, "-c", "Release");

        /// <summary>A build after the first one, whose project and dependencies are unchanged.</summary>
        public (int Exit, string Output) Rebuild() => Dotnet(Folder, "build", Csproj, "-c", "Release", "--no-restore");

        public static (int Exit, string Output) Dotnet(string workingDirectory, params string[] args)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            // dotnet msbuild hands every switch to MSBuild, which has no --disable-build-servers.
            if (args[0] != "msbuild")
                start.ArgumentList.Add("--disable-build-servers");
            // A drive-enumerating glob fails fast instead of walking the whole filesystem.
            start.Environment["MSBUILDFAILONDRIVEENUMERATINGWILDCARD"] = "1";
            start.Environment[SharedStageStore.Variable] = SharedStages(workingDirectory);
            // The test host inherits these from the outer dotnet test, and they would pin the nested build to its MSBuild.
            foreach (var variable in new[] { "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly" })
                start.Environment.Remove(variable);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
            {
                process.Kill(entireProcessTree: true);
                return (-1, $"dotnet {string.Join(' ', args)} did not finish within 10 minutes.");
            }
            return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
        }

        public void Dispose()
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }
}
