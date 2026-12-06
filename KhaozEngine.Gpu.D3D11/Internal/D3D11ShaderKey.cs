using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>Content key for the DXBC produced from one bundled HLSL stage.</summary>
    internal static class D3D11ShaderKey
    {
        /// <summary>
        /// The engine version the key and the cache directory carry, as <c>major.minor.patch</c>. Read off this
        /// assembly, which is versioned by the shared <c>&lt;KhaozEngineVersion&gt;</c> line, so nothing has to be
        /// kept in sync by hand.
        /// </summary>
        internal static string EngineVersion { get; } =
            typeof(KhaozEngineD3D11).Assembly.GetName().Version?.ToString(3) ?? "unknown";

        /// <summary>The key for one stage of a bundled program, over that stage's own HLSL, entry point and effective flags.</summary>
        internal static string ForBundle(D3D11ShaderStage stage, uint flags, GpuShaderCompileOptions options,
            string entryPoint, string hlsl)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entryPoint);
            ArgumentNullException.ThrowIfNull(hlsl);
            var text = new StringBuilder(hlsl.Length + 256);
            text.Append(BundleSchema).Append('\n')
                .Append(EngineVersion).Append('\n')
                .Append(D3D11ShaderProfile.For(stage)).Append('\n')
                .Append(D3D11ShaderCompileFlags.For(stage, flags, options).ToString("x8", CultureInfo.InvariantCulture)).Append('\n')
                .Append(entryPoint.Length.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(entryPoint).Append('\n')
                .Append(hlsl.Length.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(hlsl);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }

        internal const string BundleSchema = "khaozengine-d3d11-bundle-dxbc-v1";
    }
}
