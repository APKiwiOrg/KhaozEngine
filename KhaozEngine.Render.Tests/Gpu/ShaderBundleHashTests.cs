using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Every engine assembly's embedded shader bundle matches the hashes recorded for it, on every host.</summary>
    public sealed class ShaderBundleHashTests
    {
        const string UpdateEnvVar = "KE_UPDATE_SHADER_BUNDLE_HASHES";

        public static TheoryData<string> Bundles => new(ShippedShaderBundles.Names);

        static readonly (string Assembly, string Family)[] FamilyRoster =
        [
            ("KhaozEngine.Gpu", "scaledCopy"),
            ("KhaozEngine.Render2D", "canvas"),
            ("KhaozEngine.Render2D", "sprite"),
            ("KhaozEngine.Render3D", "ao"),
            ("KhaozEngine.Render3D", "coverage"),
            ("KhaozEngine.Render3D", "decal"),
            ("KhaozEngine.Render3D", "effects"),
            ("KhaozEngine.Render3D", "foliage"),
            ("KhaozEngine.Render3D", "ground"),
            ("KhaozEngine.Render3D", "model"),
            ("KhaozEngine.Render3D", "ocean"),
            ("KhaozEngine.Render3D", "outline"),
            ("KhaozEngine.Render3D", "post"),
            ("KhaozEngine.Render3D", "shadow"),
            ("KhaozEngine.Render3D", "sky"),
            ("KhaozEngine.Render3D", "temporal"),
            ("KhaozEngine.Render3D", "water"),
        ];

        public static TheoryData<string, string> Families
        {
            get
            {
                var cases = new TheoryData<string, string>();
                foreach (var (assembly, family) in FamilyRoster)
                    cases.Add(assembly, family);
                return cases;
            }
        }

        internal static IEnumerable<(string Assembly, string Key)> RecordedGraphicsKeys()
        {
            foreach (var (assembly, family) in FamilyRoster)
            {
                var path = Path.Combine(TablesRoot(), assembly, family + ".sha256.txt");
                foreach (var line in File.ReadLines(path))
                {
                    int stage = line.IndexOf('|');
                    if (stage > 0 && line.AsSpan(stage).StartsWith("|vertex|msl ", StringComparison.Ordinal))
                        yield return (assembly, line[..stage]);
                }
            }
        }

        [Fact]
        public void The_roster_names_every_engine_assembly_that_embeds_a_bundle()
        {
            Assembly tests = typeof(ShaderBundleHashTests).Assembly;
            string self = tests.GetName().Name!;
            string[] embedding = Directory.EnumerateFiles(AppContext.BaseDirectory, "KhaozEngine.*.dll")
                .Select(path => Path.GetFileNameWithoutExtension(path))
                .Where(name => name != self && EmbedsBundle(Path.Combine(AppContext.BaseDirectory, name + ".dll")))
                .Order(StringComparer.Ordinal).ToArray();

            Assert.Equal(ShippedShaderBundles.Names.Order(StringComparer.Ordinal), embedding);

            string configuration = tests.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
            string[] packageOwners = RuntimePackageProject.Discover()
                .Where(package => package.Project.Descendants("KhaozShaderManifest").Any(element => element.Value.Length > 0)
                    || package.Assemblies(configuration).Any(EmbedsBundle))
                .Select(package => package.Name)
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(ShippedShaderBundles.Names.Order(StringComparer.Ordinal), packageOwners);
        }

        static bool EmbedsBundle(string path)
        {
            using var pe = new PEReader(File.OpenRead(path));
            if (!pe.HasMetadata) return false;
            MetadataReader metadata = pe.GetMetadataReader();
            return metadata.ManifestResources.Any(handle =>
                metadata.GetString(metadata.GetManifestResource(handle).Name).EndsWith(".khaoz.shaders.json", StringComparison.Ordinal));
        }

        [Theory, MemberData(nameof(Bundles))]
        public void Every_shipped_bundle_matches_its_recorded_digest(string assemblyName)
        {
            Assembly assembly = ShippedShaderBundles.For(assemblyName);
            using Stream? stream = assembly.GetManifestResourceStream(assemblyName + ".khaoz.shaders.json");
            Assert.NotNull(stream);
            string[] actual = ["bundle " + Convert.ToHexStringLower(SHA256.HashData(stream))];
            CheckTable(Path.Combine(TablesRoot(), assemblyName + ".sha256.txt"),
                $"SHA-256 of the exact shader bundle {assemblyName} embeds.", actual);
        }

        [Theory, MemberData(nameof(Bundles))]
        public void Every_shipped_bundle_has_exact_family_coverage(string assemblyName)
        {
            var programs = Programs(assemblyName);
            string[] expected = FamilyRoster.Where(row => row.Assembly == assemblyName).Select(row => row.Family)
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, programs.Select(program => FamilyOf(program.Id)).Distinct().Order(StringComparer.Ordinal));

            if (!IsUpdating())
            {
                string directory = Path.Combine(TablesRoot(), assemblyName);
                Assert.Equal(expected.Select(family => family + ".sha256.txt"),
                    Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.sha256.txt")
                        .Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal) : []);
            }
        }

        [Theory, MemberData(nameof(Families))]
        public void Every_shipped_family_matches_its_recorded_payloads(string assemblyName, string family)
        {
            var programs = Programs(assemblyName)
                .Where(program => FamilyOf(program.Id) == family).ToArray();
            Assert.NotEmpty(programs);
            CheckTable(Path.Combine(TablesRoot(), assemblyName, family + ".sha256.txt"),
                $"SHA-256 of each {assemblyName}/{family} program, variant, stage and payload.", PayloadLines(programs));
        }

        static IEnumerable<(string Id, string Variant, (string Stage, GpuShaderStageCode Code)[] Stages)>
            Programs(string assemblyName)
        {
            var bundle = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assemblyName));
            return bundle.Programs
                .Select(program => (program.Id, program.Variant,
                    new[] { ("vertex", program.Vertex), ("fragment", program.Fragment) }))
                .Concat(bundle.ComputePrograms.Select(program => (program.Id, program.Variant,
                    new[] { ("compute", program.Compute) })));
        }

        static string FamilyOf(string id)
        {
            int separator = id.IndexOf('.');
            return separator < 0 ? id : id[..separator];
        }

        static void CheckTable(string path, string description, string[] actual)
        {
            if (IsUpdating())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"# {description}\n"
                    + "# Every CI host compares against this file.\n"
                    + "# Regenerate only with scripts/update-shader-bundle-hashes.sh, after the goldens pass.\n"
                    + string.Join("\n", actual) + "\n");
                return;
            }

            Assert.True(File.Exists(path), $"{path} is missing. Run scripts/update-shader-bundle-hashes.sh and commit it.");
            string[] recorded = File.ReadAllLines(path)
                .Select(line => line.Trim())
                .Where(line => line.Length != 0 && line[0] != '#')
                .ToArray();
            Assert.Equal(recorded, actual);
        }

        static string[] PayloadLines(
            IEnumerable<(string Id, string Variant, (string Stage, GpuShaderStageCode Code)[] Stages)> programs)
        {
            var lines = new List<string>();
            foreach (var (id, variant, stages) in programs
                         .OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Variant, StringComparer.Ordinal))
            {
                string key = variant.Length == 0 ? id : id + ":" + variant;
                foreach (var (stage, code) in stages)
                {
                    lines.Add($"{key}|{stage}|spirv {Sha256(code.Spirv.ToArray())}");
                    lines.Add($"{key}|{stage}|msl {Sha256(Encoding.UTF8.GetBytes(code.Msl))}");
                    lines.Add($"{key}|{stage}|hlsl {Sha256(Encoding.UTF8.GetBytes(code.Hlsl))}");
                }
            }
            return lines.ToArray();
        }

        static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        static bool IsUpdating() => Environment.GetEnvironmentVariable(UpdateEnvVar)?.Trim() is "1" or "true";

        static string TablesRoot([CallerFilePath] string thisFile = "")
            => Path.Combine(Path.GetDirectoryName(thisFile)!, "shader-bundle-hashes");
    }
}
