using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Every engine assembly's embedded shader bundle matches the hashes recorded for it, on every host.</summary>
    public sealed class ShaderBundleHashTests
    {
        const string UpdateEnvVar = "KE_UPDATE_SHADER_BUNDLE_HASHES";

        public static TheoryData<string> Bundles => new() { "KhaozEngine.Gpu", "KhaozEngine.Render2D" };

        [Theory, MemberData(nameof(Bundles))]
        public void Every_shipped_bundle_matches_its_recorded_hashes(string assemblyName)
        {
            string[] actual = Lines(ShippedAssembly(assemblyName));
            string path = TablePath(assemblyName);

            if (IsUpdating())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Header(assemblyName) + string.Join("", actual.Select(line => line + "\n")));
                return;
            }

            Assert.True(File.Exists(path), $"{path} is missing. Run scripts/update-shader-bundle-hashes.sh and commit it.");
            string[] recorded = File.ReadAllLines(path)
                .Select(line => line.Trim())
                .Where(line => line.Length != 0 && line[0] != '#')
                .ToArray();
            Assert.Equal(recorded, actual);
        }

        static Assembly ShippedAssembly(string name) => name switch
        {
            "KhaozEngine.Gpu" => typeof(GpuScaledCopy).Assembly,
            "KhaozEngine.Render2D" => typeof(SpriteBatch).Assembly,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No shipped bundle has this assembly name."),
        };

        static string[] Lines(Assembly assembly)
        {
            string resource = assembly.GetName().Name + ".khaoz.shaders.json";
            using Stream? stream = assembly.GetManifestResourceStream(resource);
            Assert.True(stream is not null, $"{assembly.GetName().Name} embeds no shader bundle '{resource}'.");
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);

            var lines = new List<string> { "bundle " + Sha256(bytes.ToArray()) };
            bytes.Position = 0;
            foreach (GpuShaderProgram program in GpuShaderBundle.Load(bytes, resource).Programs
                         .OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Variant, StringComparer.Ordinal))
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

        static string Header(string assemblyName) =>
            $"# SHA-256 of the shader bundle {assemblyName} embeds, then of each program, variant, stage and payload.\n"
            + "# Every CI host compares against this file, so a pass on each leg proves the bundles are byte-identical.\n"
            + "# Regenerate only with scripts/update-shader-bundle-hashes.sh, after the goldens pass.\n";

        static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        static bool IsUpdating() => Environment.GetEnvironmentVariable(UpdateEnvVar)?.Trim() is "1" or "true";

        static string TablePath(string assemblyName, [CallerFilePath] string thisFile = "")
            => Path.Combine(Path.GetDirectoryName(thisFile)!, "shader-bundle-hashes", assemblyName + ".sha256.txt");
    }
}
