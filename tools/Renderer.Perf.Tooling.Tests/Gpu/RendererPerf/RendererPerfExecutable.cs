using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfExecutable
{
    internal const string Render2DBundleKey = "bundle.KhaozEngine.Render2D";
    internal const string Render3DBundleKey = "bundle.KhaozEngine.Render3D";
    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    static readonly Lazy<SortedDictionary<string, string>> Sources = new(() =>
        new SortedDictionary<string, string>(ShaderBytesByName().ToDictionary(p => p.Key,
            p => RendererPerfRecipe.Hash(p.Value)), StringComparer.Ordinal));
    internal static string ShaderSha256 => RendererPerfRecipe.Digest(Sources.Value);
    internal static IReadOnlyDictionary<string, string> ShaderHashes => Sources.Value;

    internal static SortedDictionary<string, string> ShaderSourcesByName() =>
        new(ShaderBytesByName().ToDictionary(p => p.Key, p => StrictUtf8.GetString(p.Value)), StringComparer.Ordinal);

    static Dictionary<string, byte[]> ShaderBytesByName()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in typeof(ShaderSources).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(f => f.FieldType == typeof(string) && (f.IsLiteral || f.IsInitOnly)))
            result.Add(typeof(ShaderSources).FullName + "." + field.Name, (string)field.GetValue(null)!);
        RendererPerfShaderVariants.AddTo(result);
        // The frozen outdoors recipe builds these two specialized FFT kernels at 256 points.
        result.Add("ocean.row/256", OceanComputeShaders.RowPass(256));
        result.Add("ocean.column/256", OceanComputeShaders.ColumnPass(256));
        foreach (string name in new[] { "chain.comp", "stream.comp", "fma.comp", "dependent.comp", "fullscreen.vert", "fullscreen.frag", "depth-read.frag" })
            result.Add("control." + name, RendererPerfControlShaders.Source(name));
        var bytes = ShaderBundlesByName();
        foreach (var (name, source) in result)
            bytes.Add(name, Encoding.UTF8.GetBytes(source));
        return bytes;
    }

    internal static Dictionary<string, byte[]> ShaderBundlesByName() => new(StringComparer.Ordinal)
    {
        [Render2DBundleKey] = ReadShaderBundle(typeof(SpriteBatch).Assembly),
        [Render3DBundleKey] = ReadShaderBundle(typeof(Render3DShaderBundle).Assembly),
    };

    static byte[] ReadShaderBundle(Assembly assembly)
    {
        using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + ".khaoz.shaders.json")
            ?? throw new InvalidOperationException(assembly.GetName().Name + " embeds no shader bundle.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static RendererPerfPassDefinition[] Layout(RendererPerfRecipeIdentity identity)
        => RendererPerfFrozenLayout.Create(identity);

    internal static void ValidateWork(RendererPerfManifest manifest)
    {
        foreach (var expected in manifest.Recipes)
        {
            using var recipe = RendererPerfRecipe.Create(RendererPerfRecipe.IdFromVersion(expected.Version));
            var f = recipe.Facts;
            var actual = new RendererPerfRecipeIdentity(expected.SceneId, f.Id + "/" + f.Version, f.Profile,
                f.RecipeSha256, f.SettingsSha256, ShaderSha256, f.GeometrySha256, f.AssetSha256);
            RendererPerfManifest.Require(actual == expected, "Identity", "The approved recipe, settings, shader, geometry or asset bytes changed.");
        }
        foreach (var control in manifest.Controls)
            RendererPerfManifest.Require(control.WorkSha256 == RendererPerfControls.Definition(control.Id).WorkSha256,
                "Identity", "The approved control definition or arithmetic seed bytes changed.");
    }
}
