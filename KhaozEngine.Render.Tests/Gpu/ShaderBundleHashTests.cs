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
            ("KhaozEngine.Render2D", "sprite"),
            ("KhaozEngine.Render3D", "ao"),
            ("KhaozEngine.Render3D", "post"),
            ("KhaozEngine.Render3D", "sky"),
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

        [Fact]
        public void The_roster_names_every_engine_assembly_that_embeds_a_bundle()
        {
            string self = typeof(ShaderBundleHashTests).Assembly.GetName().Name!;
            string[] embedding = Directory.EnumerateFiles(AppContext.BaseDirectory, "KhaozEngine.*.dll")
                .Select(path => Path.GetFileNameWithoutExtension(path))
                .Where(name => name != self && EmbedsBundle(Path.Combine(AppContext.BaseDirectory, name + ".dll")))
                .Order(StringComparer.Ordinal).ToArray();

            Assert.Equal(ShippedShaderBundles.Names.Order(StringComparer.Ordinal), embedding);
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
            var programs = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assemblyName)).Programs;
            string[] expected = FamilyRoster.Where(row => row.Assembly == assemblyName).Select(row => row.Family)
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, programs.Select(FamilyOf).Distinct().Order(StringComparer.Ordinal));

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
            var programs = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assemblyName)).Programs
                .Where(program => FamilyOf(program) == family).ToArray();
            Assert.NotEmpty(programs);
            CheckTable(Path.Combine(TablesRoot(), assemblyName, family + ".sha256.txt"),
                $"SHA-256 of each {assemblyName}/{family} program, variant, stage and payload.", PayloadLines(programs));
        }

        static string FamilyOf(GpuShaderProgram program)
        {
            int separator = program.Id.IndexOf('.');
            return separator < 0 ? program.Id : program.Id[..separator];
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

        static string[] PayloadLines(IEnumerable<GpuShaderProgram> programs)
        {
            var lines = new List<string>();
            foreach (GpuShaderProgram program in programs.OrderBy(p => p.Id, StringComparer.Ordinal)
                         .ThenBy(p => p.Variant, StringComparer.Ordinal))
            {
                string key = program.Variant.Length == 0 ? program.Id : program.Id + ":" + program.Variant;
                foreach ((string stage, GpuShaderStageCode code) in new[] { ("vertex", program.Vertex), ("fragment", program.Fragment) })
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
